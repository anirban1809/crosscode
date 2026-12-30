import Foundation

public struct CommandRequest: Sendable {
    public var program: String
    public var arguments: [String]
    public var folder: String
    public var input: String
    /// Settings passed to the program, on top of the usual ones.
    public var extraEnvironment: [String: String]

    public init(
        program: String,
        arguments: [String],
        folder: String,
        input: String = "",
        extraEnvironment: [String: String] = [:]
    ) {
        self.program = program
        self.arguments = arguments
        self.folder = folder
        self.input = input
        self.extraEnvironment = extraEnvironment
    }
}

public struct CommandResult: Sendable {
    public var exitCode: Int32
    public var output: String
    public var errorOutput: String
}

public struct CrosscodeError: LocalizedError, Equatable {
    public var message: String

    public init(_ message: String) {
        self.message = message
    }

    public var errorDescription: String? { return message }
}

/// Sends more text to a program while it runs. Everyone who sends uses the same lock,
/// so that two answers never get mixed up.
final class LiveInput: @unchecked Sendable {
    private let lock = NSLock()
    private var file: FileHandle?
    /// Text that someone sent before the program had started.
    private var earlyText = ""
    private var isClosed = false

    fileprivate func open(_ newFile: FileHandle, firstText: String) {
        lock.withLock {
            if isClosed {
                try? newFile.close()
                return
            }
            file = newFile
            try? newFile.write(contentsOf: Data((firstText + earlyText).utf8))
            earlyText = ""
        }
    }

    func send(_ text: String) {
        lock.withLock {
            if file == nil && !isClosed {
                earlyText += text
                return
            }
            // Writing fails when the program has already ended, and then nobody needs the text.
            try? file?.write(contentsOf: Data(text.utf8))
        }
    }

    /// Tells the program that nothing more will come.
    func close() {
        lock.withLock {
            try? file?.close()
            file = nil
            isClosed = true
        }
    }
}

/// Collects text from a program and hands it over one full line at a time.
private final class LineCollector: @unchecked Sendable {
    private let lock = NSLock()
    private var everything = Data()
    private var unfinishedLine = Data()
    private let keepsText: Bool
    private let onLine: @Sendable (String) -> Void
    private let newline = UInt8(ascii: "\n")

    init(keepsText: Bool = true, onLine: @escaping @Sendable (String) -> Void) {
        self.keepsText = keepsText
        self.onLine = onLine
    }

    func add(_ data: Data) {
        var finishedLines: [String] = []
        lock.lock()
        if keepsText {
            everything.append(data)
        }
        unfinishedLine.append(data)
        while let position = unfinishedLine.firstIndex(of: newline) {
            let line = unfinishedLine[unfinishedLine.startIndex..<position]
            finishedLines.append(String(decoding: line, as: UTF8.self))
            unfinishedLine = Data(unfinishedLine[unfinishedLine.index(after: position)...])
        }
        lock.unlock()

        for line in finishedLines {
            onLine(line)
        }
    }

    func finish() {
        lock.lock()
        let lastLine = String(decoding: unfinishedLine, as: UTF8.self)
        unfinishedLine = Data()
        lock.unlock()
        if !lastLine.isEmpty {
            onLine(lastLine)
        }
    }

    var text: String {
        lock.lock()
        defer { lock.unlock() }
        return String(decoding: everything, as: UTF8.self)
    }
}

/// Runs other programs, such as git and the coding agents.
public enum CommandRunner {
    /// Some programs leave helpers running that keep the output open.
    /// After the program itself ends, wait only this long for more output.
    private static let secondsToWaitForLastOutput = 2.0

    public static func run(
        _ request: CommandRequest,
        onLine: @escaping @Sendable (String) -> Void = { _ in }
    ) async throws -> CommandResult {
        return try await run(request, liveInput: nil, onLine: onLine)
    }

    /// With `liveInput`, the program's input stays open until someone closes it.
    /// Without `keepsOutput`, the result has no output. A program that stays open for hours would
    /// otherwise use more and more memory.
    static func run(
        _ request: CommandRequest,
        liveInput: LiveInput?,
        keepsOutput: Bool = true,
        onLine: @escaping @Sendable (String) -> Void
    ) async throws -> CommandResult {
        let process = makeProcess(request)
        let inputPipe = makeInputPipe()
        process.standardInput = inputPipe

        return try await withTaskCancellationHandler {
            try Task.checkCancellation()
            let result = try await start(
                process, inputPipe: inputPipe, input: request.input, liveInput: liveInput,
                keepsOutput: keepsOutput, onLine: onLine)
            try Task.checkCancellation()
            return result
        } onCancel: {
            if process.isRunning {
                process.terminate()
            }
        }
    }

    static func makeProcess(_ request: CommandRequest) -> Process {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: request.program)
        process.arguments = request.arguments
        process.currentDirectoryURL = URL(fileURLWithPath: request.folder)
        var environment = ToolFinder.shared.environment
        for (name, value) in request.extraEnvironment {
            environment[name] = value
        }
        process.environment = environment
        return process
    }

    static func makeInputPipe() -> Pipe {
        let pipe = Pipe()
        // Without this setting, macOS closes the whole app when it writes to a
        // program that has already ended.
        _ = fcntl(pipe.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        return pipe
    }

    private static func start(
        _ process: Process,
        inputPipe: Pipe,
        input: String,
        liveInput: LiveInput?,
        keepsOutput: Bool,
        onLine: @escaping @Sendable (String) -> Void
    ) async throws -> CommandResult {
        let outputPipe = Pipe()
        let errorPipe = Pipe()
        process.standardOutput = outputPipe
        process.standardError = errorPipe

        let output = LineCollector(keepsText: keepsOutput, onLine: onLine)
        let errorOutput = LineCollector(keepsText: keepsOutput, onLine: { _ in })
        let readers = DispatchGroup()

        return try await withCheckedThrowingContinuation { continuation in
            process.terminationHandler = { finishedProcess in
                liveInput?.close()
                DispatchQueue.global().async {
                    _ = readers.wait(timeout: .now() + secondsToWaitForLastOutput)
                    let result = CommandResult(
                        exitCode: finishedProcess.terminationStatus,
                        output: output.text,
                        errorOutput: errorOutput.text
                    )
                    continuation.resume(returning: result)
                }
            }

            // Start reading before the program runs. A program can get stuck
            // when it writes a lot and nobody is reading.
            read(outputPipe, into: output, group: readers)
            read(errorPipe, into: errorOutput, group: readers)

            do {
                try process.run()
            } catch {
                process.terminationHandler = nil
                try? outputPipe.fileHandleForWriting.close()
                try? errorPipe.fileHandleForWriting.close()
                let program = process.executableURL?.path ?? "the program"
                continuation.resume(throwing: CrosscodeError("Could not start \(program): \(error.localizedDescription)"))
                return
            }

            // The user may have pressed Stop in the moment before the program started.
            if Task.isCancelled {
                process.terminate()
            }

            DispatchQueue.global().async {
                if let liveInput {
                    liveInput.open(inputPipe.fileHandleForWriting, firstText: input)
                    return
                }
                // Writing fails when the program has already ended. The exit code
                // tells that story better, so the write error is not reported.
                try? inputPipe.fileHandleForWriting.write(contentsOf: Data(input.utf8))
                try? inputPipe.fileHandleForWriting.close()
            }
        }
    }

    private static func read(_ pipe: Pipe, into collector: LineCollector, group: DispatchGroup) {
        group.enter()
        DispatchQueue.global().async {
            while true {
                let data = pipe.fileHandleForReading.availableData
                if data.isEmpty {
                    break
                }
                collector.add(data)
            }
            collector.finish()
            group.leave()
        }
    }

    /// Talks to a program that stays open: sends messages, and reads replies
    /// until `onLine` returns true or time runs out.
    public static func converse(
        _ request: CommandRequest,
        messages: [String],
        timeoutSeconds: Double,
        isLastLine: @escaping @Sendable (String) -> Bool
    ) async throws {
        let process = makeProcess(request)
        let inputPipe = makeInputPipe()
        process.standardInput = inputPipe

        let stopTimer = DispatchWorkItem {
            if process.isRunning {
                process.terminate()
            }
        }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeoutSeconds, execute: stopTimer)
        defer { stopTimer.cancel() }

        let outputPipe = Pipe()
        process.standardOutput = outputPipe
        process.standardError = FileHandle.nullDevice
        let collector = LineCollector { line in
            if isLastLine(line) && process.isRunning {
                process.terminate()
            }
        }

        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            let readers = DispatchGroup()
            process.terminationHandler = { _ in
                DispatchQueue.global().async {
                    _ = readers.wait(timeout: .now() + secondsToWaitForLastOutput)
                    continuation.resume()
                }
            }
            read(outputPipe, into: collector, group: readers)
            do {
                try process.run()
                for message in messages {
                    try inputPipe.fileHandleForWriting.write(contentsOf: Data((message + "\n").utf8))
                }
            } catch {
                if process.isRunning {
                    // The end of the process resumes the wait above.
                    process.terminate()
                } else {
                    process.terminationHandler = nil
                    try? outputPipe.fileHandleForWriting.close()
                    continuation.resume(throwing: error)
                }
            }
        }
    }
}

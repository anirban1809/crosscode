import Foundation

/// Runs a plugin's script in a separate process, and stops it when it no longer answers.
/// The app keeps working whatever the script does.
@MainActor
public final class PluginProcess {
    public enum Event: Sendable {
        case show(PluginBlock, busyActions: [String])
        case call(id: Int, name: String, arguments: [PluginValue])
        case problem(PluginProblem)
        /// The plugin has handled the message with this id.
        case handled(id: Int)
        /// The process has ended, and it was not the app that stopped it.
        case ended(String)
    }

    private let program: String
    private let secondsToAnswer: Double
    private let onEvent: (Event) -> Void
    private let input = LiveInput()
    private var work: Task<Void, Never>?
    private var nextID = 1
    /// The messages that the plugin has not handled yet.
    private var openRequests: Set<Int> = []

    /// `program` is the app itself, which then only runs the script.
    public init(
        program: String = Bundle.main.executablePath ?? CommandLine.arguments[0],
        secondsToAnswer: Double = 8,
        onEvent: @escaping (Event) -> Void
    ) {
        self.program = program
        self.secondsToAnswer = secondsToAnswer
        self.onEvent = onEvent
    }

    /// `request` is what the user typed after the name of the plugin.
    public func start(script: String, request: String = "") {
        let id = makeID()
        let firstRequest = PluginRequest(id: id, content: .start(script: script, request: request))
        guard let firstLine = try? PluginLine.write(firstRequest) else {
            return
        }
        let command = CommandRequest(
            program: program, arguments: [PluginHelper.argument], folder: NSTemporaryDirectory(), input: firstLine)
        let input = input
        // Keeps the messages in the order in which they came.
        let (lines, linesInput) = AsyncStream.makeStream(of: String.self)
        work = Task { [weak self] in
            let reading = Task { [weak self] in
                for await line in lines {
                    self?.receive(line)
                }
            }
            _ = try? await CommandRunner.run(command, liveInput: input, keepsOutput: false) { line in
                linesInput.yield(line)
            }
            linesInput.finish()
            await reading.value
            if !Task.isCancelled {
                self?.end("The plugin stopped unexpectedly.")
            }
        }
        watch(id)
    }

    @discardableResult
    public func act(_ name: String, argument: PluginValue) -> Int {
        return send(.act(name: name, argument: argument))
    }

    @discardableResult
    public func change(_ name: String, to value: PluginValue, action: String?) -> Int {
        return send(.change(name: name, value: value, action: action))
    }

    public func answer(call: Int, with value: PluginValue) {
        send(.answer(call: call, value: value, problem: nil))
    }

    public func answer(call: Int, problem: String) {
        send(.answer(call: call, value: .nothing, problem: problem))
    }

    public func stop() {
        work?.cancel()
        work = nil
        openRequests = []
        input.close()
    }

    @discardableResult
    private func send(_ content: PluginRequest.Content) -> Int {
        let id = makeID()
        guard work != nil, let line = try? PluginLine.write(PluginRequest(id: id, content: content)) else {
            return id
        }
        input.send(line)
        watch(id)
        return id
    }

    private func makeID() -> Int {
        let id = nextID
        nextID += 1
        return id
    }

    /// A script that never finishes, such as one with an endless loop, would use the processor forever.
    private func watch(_ id: Int) {
        openRequests.insert(id)
        Task { [weak self, secondsToAnswer] in
            try? await Task.sleep(for: .seconds(secondsToAnswer))
            if self?.openRequests.contains(id) == true {
                self?.end("The plugin stopped answering, so Crosscode closed it.")
            }
        }
    }

    private func end(_ reason: String) {
        if work == nil {
            return
        }
        stop()
        onEvent(.ended(reason))
    }

    private func receive(_ line: String) {
        // Messages can still be on their way after the plugin was stopped.
        guard work != nil, let reply = try? PluginLine.read(line, as: PluginReply.self) else {
            return
        }
        switch reply {
        case .show(let view, let busyActions):
            if let block = try? JSONDecoder().decode(PluginBlock.self, from: Data(view.utf8)) {
                onEvent(.show(block, busyActions: busyActions))
            }
        case .call(let id, let name, let arguments):
            onEvent(.call(id: id, name: name, arguments: arguments))
        case .problem(let problem):
            onEvent(.problem(problem))
        case .handled(let id):
            openRequests.remove(id)
            onEvent(.handled(id: id))
        }
    }
}

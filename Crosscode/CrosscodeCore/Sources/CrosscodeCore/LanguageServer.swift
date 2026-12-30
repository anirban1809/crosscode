import Foundation

/// Puts the messages of a language server together again. They come in as a stream of bytes.
/// In front of each message is its length:
///
///     Content-Length: 17
///     (an empty line)
///     {"jsonrpc":"2.0"}
struct MessageSplitter {
    private var received = Data()
    private static let endOfHeader = Data("\r\n\r\n".utf8)
    private static let lengthName = "content-length:"

    static func pack(_ message: Data) -> Data {
        return Data("Content-Length: \(message.count)\r\n\r\n".utf8) + message
    }

    /// Returns the messages that are complete now.
    mutating func add(_ data: Data) -> [Data] {
        received.append(data)
        var messages: [Data] = []
        while let header = received.range(of: Self.endOfHeader) {
            let headerText = String(decoding: received[received.startIndex..<header.lowerBound], as: UTF8.self)
            let length = Self.length(in: headerText)
            if received.endIndex - header.upperBound < length {
                break
            }
            let end = header.upperBound + length
            if length > 0 {
                messages.append(Data(received[header.upperBound..<end]))
            }
            received = Data(received[end...])
        }
        return messages
    }

    /// Zero when there is no length. The splitter then skips this header and goes on with the next one.
    private static func length(in header: String) -> Int {
        for line in header.components(separatedBy: "\r\n") where line.lowercased().hasPrefix(lengthName) {
            let number = line.dropFirst(lengthName.count).trimmingCharacters(in: .whitespaces)
            return max(Int(number) ?? 0, 0)
        }
        return 0
    }
}

/// Remembers the last thing a server said about its own trouble.
private final class LastErrorLine: @unchecked Sendable {
    private let lock = NSLock()
    private var line = ""
    private var hasEnded = false

    func add(_ data: Data) {
        let lines = String(decoding: data, as: UTF8.self).components(separatedBy: "\n")
        guard let lastLine = lines.last(where: { !$0.trimmingCharacters(in: .whitespaces).isEmpty }) else {
            return
        }
        lock.lock()
        line = lastLine
        lock.unlock()
    }

    func end() {
        lock.lock()
        hasEnded = true
        lock.unlock()
    }

    var text: String {
        lock.lock()
        defer { lock.unlock() }
        return line
    }

    /// True when the server can't say anything more.
    var isComplete: Bool {
        lock.lock()
        defer { lock.unlock() }
        return hasEnded
    }
}

/// Runs one language server and talks to it.
@MainActor
public final class LanguageServer {
    /// A message that was read on another thread. Nobody changes it after that.
    private struct Message: @unchecked Sendable {
        var json: JSONObject
    }

    public let kind: LanguageServerKind
    private let command: LanguageServerKind.Command
    private let program: String
    private let rootFolder: String

    /// Called with the path of a file and everything that is wrong in it.
    public var onProblems: (String, [CodeProblem]) -> Void = { _, _ in }
    /// Called with the reason when the server stops by itself.
    public var onStop: (String) -> Void = { _ in }

    /// Typing one of these can start a suggestion, such as the dot after a name.
    public private(set) var completionTriggers: Set<String> = []
    private var canAddToCompletion = false

    private var process: Process?
    private var input: FileHandle?
    /// Writes one message after the other, without holding up the window.
    private let writing = DispatchQueue(label: "Crosscode language server input")
    private let lastErrorLine = LastErrorLine()
    private var starting: Task<Void, Error>?
    private var isStopped = false

    private var lastRequestID = 0
    private var waitingRequests: [Int: CheckedContinuation<Message, Error>] = [:]
    /// The version of each open file. It goes up with every edit.
    private var openFiles: [String: Int] = [:]

    public init(kind: LanguageServerKind, command: LanguageServerKind.Command, program: String, rootFolder: String) {
        self.kind = kind
        self.command = command
        self.program = program
        self.rootFolder = rootFolder
    }

    /// Example: "gopls"
    public var name: String { return command.program }

    // MARK: Starting and stopping

    /// Starts the server the first time. Returns when it can answer questions.
    public func waitUntilReady() async throws {
        if starting == nil {
            starting = Task { try await start() }
        }
        try await starting?.value
    }

    private func start() async throws {
        let request = CommandRequest(program: program, arguments: command.arguments, folder: rootFolder)
        let process = CommandRunner.makeProcess(request)
        let inputPipe = CommandRunner.makeInputPipe()
        let outputPipe = Pipe()
        let errorPipe = Pipe()
        process.standardInput = inputPipe
        process.standardOutput = outputPipe
        process.standardError = errorPipe
        do {
            try process.run()
        } catch {
            throw CrosscodeError("Could not start \(name): \(error.localizedDescription)")
        }
        self.process = process
        input = inputPipe.fileHandleForWriting

        let messages = Self.readMessages(from: outputPipe)
        Self.readErrors(from: errorPipe, into: lastErrorLine)
        Task {
            for await message in messages {
                receive(message.json)
            }
            await waitForErrors()
            serverStopped()
        }

        let answer = try await ask("initialize", startSettings)
        readAbilities(answer.json["result"] as? JSONObject)
        tell("initialized", [:])
    }

    private var startSettings: JSONObject {
        let folder: JSONObject = ["uri": Self.address(ofPath: rootFolder), "name": FileTree.name(of: rootFolder)]
        let documentAbilities: JSONObject = [
            "synchronization": ["didSave": true],
            "publishDiagnostics": ["versionSupport": false],
            "hover": ["contentFormat": ["markdown", "plaintext"]],
            "definition": ["linkSupport": false],
            "completion": [
                "completionItem": [
                    "snippetSupport": false,
                    "resolveSupport": ["properties": ["additionalTextEdits"]]
                ]
            ]
        ]
        return [
            // The server stops by itself when Crosscode is gone.
            "processId": Int(ProcessInfo.processInfo.processIdentifier),
            "clientInfo": ["name": "Crosscode"],
            "rootUri": Self.address(ofPath: rootFolder),
            "workspaceFolders": [folder],
            "capabilities": [
                "general": ["positionEncodings": ["utf-16"]],
                "workspace": ["workspaceFolders": true],
                "textDocument": documentAbilities
            ]
        ]
    }

    private func readAbilities(_ answer: JSONObject?) {
        let abilities = answer?["capabilities"] as? JSONObject
        let completion = abilities?["completionProvider"] as? JSONObject
        completionTriggers = Set(completion?["triggerCharacters"] as? [String] ?? [])
        canAddToCompletion = completion?["resolveProvider"] as? Bool ?? false
    }

    public func stop() {
        isStopped = true
        if let process, process.isRunning {
            process.terminate()
        }
    }

    /// The errors of a server arrive separately from its messages, and can be a little later.
    /// There is a limit, because a program that the server started can keep its error output open.
    private func waitForErrors() async {
        let maxChecks = 100
        for _ in 1...maxChecks {
            if lastErrorLine.isComplete {
                return
            }
            try? await Task.sleep(for: .milliseconds(10))
        }
    }

    private func serverStopped() {
        let details = lastErrorLine.text
        let reason = details.isEmpty ? "\(name) stopped." : "\(name) stopped: \(details)"
        for request in waitingRequests.values {
            request.resume(throwing: CrosscodeError(reason))
        }
        waitingRequests = [:]
        input = nil
        if !isStopped {
            isStopped = true
            onStop(reason)
        }
    }

    // MARK: Files

    public func open(_ path: String, text: String) {
        if openFiles[path] != nil {
            change(path, text: text)
            return
        }
        let firstVersion = 1
        openFiles[path] = firstVersion
        tell("textDocument/didOpen", ["textDocument": [
            "uri": Self.address(ofPath: path),
            "languageId": kind.languageID(forPath: path),
            "version": firstVersion,
            "text": text
        ]])
    }

    /// Sends the whole text. That is less work to get right than only the change, and fast enough.
    public func change(_ path: String, text: String) {
        guard let version = openFiles[path] else {
            return
        }
        openFiles[path] = version + 1
        tell("textDocument/didChange", [
            "textDocument": ["uri": Self.address(ofPath: path), "version": version + 1],
            "contentChanges": [["text": text]]
        ])
    }

    public func saved(_ path: String) {
        if openFiles[path] != nil {
            tell("textDocument/didSave", ["textDocument": Self.document(path)])
        }
    }

    public func close(_ path: String) {
        if openFiles.removeValue(forKey: path) != nil {
            tell("textDocument/didClose", ["textDocument": Self.document(path)])
        }
    }

    /// Tells the server about files that were changed by something else than this editor.
    public func filesChanged(_ changes: [OutsideChange]) {
        var items: [JSONObject] = []
        for change in changes {
            items.append(["uri": Self.address(ofPath: change.path), "type": change.kind.rawValue])
        }
        tell("workspace/didChangeWatchedFiles", ["changes": items])
    }

    // MARK: Questions

    public func completions(in path: String, at position: TextPosition, typed: String?) async throws -> [Completion] {
        var question = Self.question(path, position)
        if let typed, completionTriggers.contains(typed) {
            let triggerCharacterKind = 2
            question["context"] = ["triggerKind": triggerCharacterKind, "triggerCharacter": typed]
        }
        let answer = try await ask("textDocument/completion", question)
        return Completion.list(answer.json["result"])
    }

    /// Many servers only look up the import that a suggestion needs once the user chooses it.
    public func otherEdits(for completion: Completion) async throws -> [TextEdit] {
        if !completion.otherEdits.isEmpty || !canAddToCompletion {
            return completion.otherEdits
        }
        let answer = try await ask("completionItem/resolve", completion.json)
        let fullCompletion = answer.json["result"] as? JSONObject
        return TextEdit.list(fullCompletion?["additionalTextEdits"])
    }

    /// An explanation of the name at this place, or an empty text.
    public func hover(in path: String, at position: TextPosition) async throws -> String {
        let answer = try await ask("textDocument/hover", Self.question(path, position))
        let result = answer.json["result"] as? JSONObject
        return HoverText.read(result?["contents"]).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    public func definition(in path: String, at position: TextPosition) async throws -> CodeLocation? {
        let answer = try await ask("textDocument/definition", Self.question(path, position))
        return CodeLocation.first(in: answer.json["result"])
    }

    private static func question(_ path: String, _ position: TextPosition) -> JSONObject {
        return ["textDocument": document(path), "position": position.json]
    }

    private static func document(_ path: String) -> JSONObject {
        return ["uri": address(ofPath: path)]
    }

    nonisolated static func address(ofPath path: String) -> String {
        return URL(fileURLWithPath: path).absoluteString
    }

    /// Nil when the address is not a file on this Mac.
    nonisolated static func path(ofAddress address: String) -> String? {
        guard let url = URL(string: address), url.isFileURL else {
            return nil
        }
        return url.path
    }

    // MARK: Messages

    /// Sends a question and waits for the answer.
    private func ask(_ method: String, _ parameters: JSONObject) async throws -> Message {
        if isStopped {
            throw CrosscodeError("\(name) is not running.")
        }
        lastRequestID += 1
        let id = lastRequestID
        return try await withTaskCancellationHandler {
            return try await withCheckedThrowingContinuation { continuation in
                waitingRequests[id] = continuation
                send(["jsonrpc": "2.0", "id": id, "method": method, "params": parameters])
            }
        } onCancel: {
            Task { @MainActor in self.cancelRequest(id) }
        }
    }

    private func cancelRequest(_ id: Int) {
        guard let request = waitingRequests.removeValue(forKey: id) else {
            return
        }
        tell("$/cancelRequest", ["id": id])
        request.resume(throwing: CancellationError())
    }

    /// Sends a message that gets no answer.
    private func tell(_ method: String, _ parameters: JSONObject) {
        send(["jsonrpc": "2.0", "method": method, "params": parameters])
    }

    private func send(_ message: JSONObject) {
        guard let input, let data = try? JSONSerialization.data(withJSONObject: message) else {
            return
        }
        writing.async {
            // Writing fails when the server has stopped. The end of its output reports that.
            try? input.write(contentsOf: MessageSplitter.pack(data))
        }
    }

    private func receive(_ message: JSONObject) {
        guard let method = message["method"] as? String else {
            receiveAnswer(message)
            return
        }
        let parameters = message["params"] as? JSONObject ?? [:]
        if let id = message["id"] {
            answer(method, parameters, id: id)
        } else if method == "textDocument/publishDiagnostics" {
            receiveProblems(parameters)
        }
    }

    private func receiveAnswer(_ message: JSONObject) {
        guard let id = message["id"] as? Int, let request = waitingRequests.removeValue(forKey: id) else {
            return
        }
        if let error = message["error"] as? JSONObject {
            request.resume(throwing: CrosscodeError(error["message"] as? String ?? "\(name) could not answer."))
        } else {
            request.resume(returning: Message(json: message))
        }
    }

    /// A server can ask things too, and some wait for the answer before they go on.
    private func answer(_ method: String, _ parameters: JSONObject, id: Any) {
        var result: Any = NSNull()
        if method == "workspace/configuration" {
            // One empty answer for each setting means: use what is normal for you.
            let settings = parameters["items"] as? [Any] ?? []
            result = settings.map { _ in NSNull() }
        } else if method == "workspace/applyEdit" {
            result = ["applied": false]
        }
        send(["jsonrpc": "2.0", "id": id, "result": result])
    }

    private func receiveProblems(_ parameters: JSONObject) {
        guard let address = parameters["uri"] as? String, let path = Self.path(ofAddress: address) else {
            return
        }
        let items = parameters["diagnostics"] as? [JSONObject] ?? []
        onProblems(path, items.compactMap { CodeProblem($0) })
    }

    // MARK: Reading

    private nonisolated static func readMessages(from pipe: Pipe) -> AsyncStream<Message> {
        let (messages, continuation) = AsyncStream.makeStream(of: Message.self)
        readInBackground(pipe) { data, splitter in
            for messageData in splitter.add(data) {
                if let json = try? JSONSerialization.jsonObject(with: messageData) as? JSONObject {
                    continuation.yield(Message(json: json))
                }
            }
        } onEnd: {
            continuation.finish()
        }
        return messages
    }

    private nonisolated static func readErrors(from pipe: Pipe, into lastErrorLine: LastErrorLine) {
        readInBackground(pipe) { data, _ in
            lastErrorLine.add(data)
        } onEnd: {
            lastErrorLine.end()
        }
    }

    /// A server runs for a long time, so it gets threads of its own.
    private nonisolated static func readInBackground(
        _ pipe: Pipe,
        onData: @escaping @Sendable (Data, inout MessageSplitter) -> Void,
        onEnd: @escaping @Sendable () -> Void
    ) {
        let thread = Thread {
            var splitter = MessageSplitter()
            while true {
                let data = pipe.fileHandleForReading.availableData
                if data.isEmpty {
                    break
                }
                onData(data, &splitter)
            }
            onEnd()
        }
        thread.start()
    }
}

/// A file that was changed outside this editor.
public struct OutsideChange: Equatable, Sendable {
    /// The numbers are the ones that language servers use.
    public enum Kind: Int, Sendable {
        case created = 1
        case changed = 2
        case deleted = 3
    }

    public var path: String
    public var kind: Kind

    public init(path: String, kind: Kind) {
        self.path = path
        self.kind = kind
    }

    /// Compares the dates of all files with those from an earlier moment.
    public static func find(from old: [String: Date], to new: [String: Date], in folder: String) -> [OutsideChange] {
        var changes: [OutsideChange] = []
        for (path, date) in new {
            let fullPath = folder + "/" + path
            if old[path] == nil {
                changes.append(OutsideChange(path: fullPath, kind: .created))
            } else if old[path] != date {
                changes.append(OutsideChange(path: fullPath, kind: .changed))
            }
        }
        for path in old.keys where new[path] == nil {
            changes.append(OutsideChange(path: folder + "/" + path, kind: .deleted))
        }
        return changes
    }
}

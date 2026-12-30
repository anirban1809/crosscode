import Foundation

/// Something that a plugin wants to do and that needs the user's permission.
public enum PluginAccess: Hashable, Sendable {
    case files
    case agent
    /// The command as the user would type it, with its blanks.
    case command(String)
}

/// Does the work that a plugin's script asks for: reads files, runs commands and asks the agent.
/// Everything is checked here, outside the process of the script.
public actor PluginServices {
    private static let secondsForCommand = 300.0
    private static let maxOutputCharacters = 1_000_000

    private let permissions: PluginPermissions
    private let folder: CodeFolder?
    private let data: PluginData
    private let agent: AgentChoice?
    private let agentVariables: [String: String]
    private let makeAgent: StepEngine.AgentMaker
    /// Asks the user about something that plugin.json allows, but the user did not agree to yet.
    private let isAccepted: @Sendable (PluginAccess) async -> Bool
    private var knownFiles: Set<String> = []

    public init(
        permissions: PluginPermissions, dataID: String, storage: Storage, folder: CodeFolder?,
        agent: AgentChoice?, agentVariables: [String: String] = [:],
        makeAgent: @escaping StepEngine.AgentMaker = { try AgentFactory.makeAgent(for: $0) },
        isAccepted: @escaping @Sendable (PluginAccess) async -> Bool
    ) {
        self.permissions = permissions
        self.folder = folder
        self.data = PluginData(id: dataID, storage: storage)
        self.agent = agent
        self.agentVariables = agentVariables
        self.makeAgent = makeAgent
        self.isAccepted = isAccepted
    }

    /// The names are the ones in PluginScriptLibrary.
    public func answer(_ name: String, arguments: [PluginValue]) async throws -> PluginValue {
        switch name {
        case "files.list":
            return .list(try await listFiles().map { .text($0) })
        case "files.read":
            return .text(try await readFile(try text(arguments, 0, "the path of a file")))
        case "run":
            let result = try await runCommand(arguments)
            if result.exitCode != 0 {
                throw CrosscodeError(describeFailure(result))
            }
            return .text(cut(result.output))
        case "tryToRun":
            let result = try await runCommand(arguments)
            return .fields([
                "worked": .yesOrNo(result.exitCode == 0),
                "output": .text(cut(result.output)),
                "problem": .text(cut(result.errorOutput))
            ])
        case "ask":
            let shape = arguments.count > 1 ? arguments[1] : .nothing
            return try await askAgent(try text(arguments, 0, "a question"), shape: shape)
        case "store.get":
            return try data.value(for: try text(arguments, 0, "a name"))
        case "store.set":
            let value = arguments.count > 1 ? arguments[1] : .nothing
            try data.set(value, for: try text(arguments, 0, "a name"))
            return .nothing
        default:
            throw CrosscodeError("Crosscode has no call with the name \"\(name)\".")
        }
    }

    private func text(_ arguments: [PluginValue], _ index: Int, _ what: String) throws -> String {
        guard index < arguments.count, let text = arguments[index].text else {
            throw CrosscodeError("This call needs \(what) as text.")
        }
        return text
    }

    private func check(_ access: PluginAccess, isInManifest: Bool, name: String) async throws {
        if !isInManifest {
            throw CrosscodeError("This plugin may not \(name). Add it to \"permissions\" in plugin.json.")
        }
        if await !isAccepted(access) {
            throw CrosscodeError("You did not allow the plugin to \(name).")
        }
    }

    // MARK: Files

    private func openFolder() throws -> CodeFolder {
        guard let folder else {
            throw CrosscodeError("This needs a project. Choose one first.")
        }
        return folder
    }

    private func listFiles() async throws -> [String] {
        try await check(.files, isInManifest: permissions.canReadFiles, name: "read files")
        let files = try await openFolder().files()
        knownFiles = Set(files)
        return files
    }

    /// Only files from the list can be read. Files that git ignores often have passwords in them.
    private func readFile(_ path: String) async throws -> String {
        try await check(.files, isInManifest: permissions.canReadFiles, name: "read files")
        if !knownFiles.contains(path) {
            // The file may be new.
            _ = try await listFiles()
        }
        guard knownFiles.contains(path) else {
            throw CrosscodeError("\(path) is not in the list of files of this project.")
        }
        return try openFolder().open(path).text
    }

    // MARK: Commands

    private func runCommand(_ arguments: [PluginValue]) async throws -> CommandResult {
        let name = try text(arguments, 0, "the name of a command")
        let command = permissions.commands?[name] ?? []
        let description = command.isEmpty ? name : PluginCommand.describe(command)
        try await check(.command(description), isInManifest: !command.isEmpty, name: "run \"\(description)\"")

        var values: [String: String] = [:]
        if arguments.count > 1, case .fields(let fields) = arguments[1] {
            for (blank, value) in fields {
                values[blank] = try commandText(of: value, for: blank)
            }
        }
        let words = try PluginCommand.fill(command, with: values)
        guard let program = ToolFinder.shared.path(of: words[0]) else {
            throw CrosscodeError("\(words[0]) is not installed on this Mac.")
        }
        let request = CommandRequest(
            program: program, arguments: Array(words.dropFirst()), folder: try openFolder().folder)
        return try await PluginServices.runWithLimit(request)
    }

    private func commandText(of value: PluginValue, for blank: String) throws -> String {
        switch value {
        case .text(let text):
            return text
        case .number(let number) where number == number.rounded() && abs(number) < Double(Int32.max):
            // Without this, 12 would become "12.0".
            return String(Int(number))
        case .number(let number):
            return String(number)
        default:
            throw CrosscodeError("The value for \"\(blank)\" has to be a text or a number.")
        }
    }

    private static func runWithLimit(_ request: CommandRequest) async throws -> CommandResult {
        return try await withThrowingTaskGroup(of: CommandResult.self) { group in
            group.addTask { try await CommandRunner.run(request) }
            group.addTask {
                try await Task.sleep(for: .seconds(secondsForCommand))
                throw CrosscodeError("The command took more than \(Int(secondsForCommand / 60)) minutes.")
            }
            defer { group.cancelAll() }
            guard let result = try await group.next() else {
                throw CrosscodeError("The command did not run.")
            }
            return result
        }
    }

    private func describeFailure(_ result: CommandResult) -> String {
        let maxCharacters = 600
        var output = result.errorOutput.trimmingCharacters(in: .whitespacesAndNewlines)
        if output.isEmpty {
            output = result.output.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if output.isEmpty {
            return "The command failed with exit code \(result.exitCode)."
        }
        return "The command failed: " + output.suffix(maxCharacters)
    }

    private func cut(_ output: String) -> String {
        return String(output.prefix(PluginServices.maxOutputCharacters))
    }

    // MARK: Agent

    private func askAgent(_ question: String, shape: PluginValue) async throws -> PluginValue {
        try await check(.agent, isInManifest: permissions.canAskAgent, name: "ask your agent")
        guard let agent else {
            throw CrosscodeError("Set up an agent first.")
        }
        let wantsText = shape == .nothing
        let textShape = PluginValue.fields([PluginAnswerShape.textAnswerName: .text("string")])
        let turn = AgentTurn(
            prompt: question,
            answerSchema: try PluginAnswerShape.schema(for: wantsText ? textShape : shape),
            canEditFiles: false,
            // The plugin puts what the agent needs in its question.
            folder: NSTemporaryDirectory(),
            modelID: agent.modelID,
            sessionID: nil,
            extraEnvironment: agentVariables,
            isQuickQuestion: true
        )
        let reply = try await makeAgent(agent.harness).run(turn, onActivity: { _ in })
        let answer = try JSONDecoder().decode(PluginValue.self, from: reply.answer)
        if wantsText, case .fields(let fields) = answer {
            return fields[PluginAnswerShape.textAnswerName] ?? .text("")
        }
        return answer
    }
}

/// Describes to an agent what its answer has to look like.
enum PluginAnswerShape {
    static let textAnswerName = "answer"

    /// Turns the short form that plugins use into JSON Schema, a standard way to describe JSON data.
    /// Example of the short form: { title: "string", files: ["string"], isSafe: "boolean" }
    static func schema(for shape: PluginValue) throws -> String {
        guard case .fields = shape else {
            throw CrosscodeError("The shape of an answer has to be an object, such as { notes: \"string\" }.")
        }
        return try describe(shape).json()
    }

    private static func describe(_ shape: PluginValue) throws -> PluginValue {
        switch shape {
        case .text(let kind):
            if !["string", "number", "boolean"].contains(kind) {
                throw CrosscodeError("\"\(kind)\" is not a kind of answer. Use \"string\", \"number\" or \"boolean\".")
            }
            return .fields(["type": .text(kind)])
        case .list(let shapes):
            guard shapes.count == 1 else {
                throw CrosscodeError("A list in the shape of an answer needs one example, such as [\"string\"].")
            }
            return .fields(["type": .text("array"), "items": try describe(shapes[0])])
        case .fields(let shapes):
            return .fields([
                "type": .text("object"),
                "properties": .fields(try shapes.mapValues { try describe($0) }),
                "required": .list(shapes.keys.sorted().map { .text($0) }),
                "additionalProperties": .yesOrNo(false)
            ])
        default:
            throw CrosscodeError("The shape of an answer can only have texts, lists and objects in it.")
        }
    }
}

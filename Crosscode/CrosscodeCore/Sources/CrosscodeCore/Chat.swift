import Foundation

/// One entry in a conversation.
public struct ChatItem: Codable, Identifiable, Equatable, Sendable {
    public enum Content: Codable, Equatable, Sendable {
        case user(String)
        /// Pictures that go with the user's next message.
        case images([AttachedImage])
        /// The lines that the user's next message is about.
        case code(CodeSelection)
        /// The path of the file that was open when the user sent their next message.
        case openFile(String)
        /// The part of the conversation that the user's next message is about.
        case quote(QuotedText)
        case agent(String)
        case tools([ToolUse])
        /// The parts of a long task. The agent keeps this up to date while it works.
        case checklist(Checklist)
        case plan(UUID)
        case changes([ChangedFile])
        case check(CheckResult)
        /// A plugin that the user opened between the messages. The agent does not see it.
        case plugin(PluginUse)
        /// Something Crosscode did, such as saving a commit.
        case notice(String)
        case problem(String)
        /// The agent stopped because the user has to sign in to it first.
        case signInNeeded(HarnessKind, String)
    }

    public var id: UUID
    public var content: Content

    public init(_ content: Content) {
        self.id = UUID()
        self.content = content
    }

    /// True when this entry says that the work stopped before it was done.
    public var isProblem: Bool {
        switch content {
        case .problem, .signInNeeded: return true
        default: return false
        }
    }

    var isPlugin: Bool {
        if case .plugin = content {
            return true
        }
        return false
    }

    /// True for a message of the user, and for what it is about, such as pictures or lines of code.
    public var isFromUser: Bool {
        switch content {
        case .user, .images, .code, .openFile, .quote: return true
        default: return false
        }
    }

    /// True when this entry is not a part of what the agent answers. Notices are about what the user did.
    var endsAnswer: Bool {
        if case .notice = content {
            return true
        }
        return isFromUser || isPlugin
    }

    /// Edits after this entry belong to another list of changes.
    var endsEdits: Bool {
        switch content {
        case .user, .changes: return true
        default: return false
        }
    }

    static let switchNoticeStart = "Switched to "
    static let switchNoticeEnd = ". It gets a copy of this conversation."

    /// True when this entry says that another agent took over.
    var isSwitchNotice: Bool {
        guard case .notice(let text) = content else {
            return false
        }
        return text.hasPrefix(ChatItem.switchNoticeStart) && text.hasSuffix(ChatItem.switchNoticeEnd)
    }
}

/// One thing the agent did, such as reading a file or running a command.
public struct ToolUse: Codable, Identifiable, Equatable, Sendable {
    public enum Kind: String, Codable, Sendable {
        case read
        case edit
        case command
        case search
        case other
    }

    public enum Status: String, Codable, Sendable {
        case running
        case done
        case failed
    }

    public var id: String
    public var kind: Kind
    public var title: String
    /// The command or its output, shown when the user opens the entry.
    public var details: String
    public var status: Status

    public init(id: String, kind: Kind, title: String, details: String = "", status: Status = .running) {
        self.id = id
        self.kind = kind
        self.title = title
        self.details = details
        self.status = status
    }
}

public struct ChangedFile: Codable, Equatable, Sendable {
    public var path: String
    public var addedCount: Int
    public var removedCount: Int

    public init(path: String, addedCount: Int, removedCount: Int) {
        self.path = path
        self.addedCount = addedCount
        self.removedCount = removedCount
    }

    public init(_ file: FileDiff) {
        self.init(path: file.path, addedCount: file.addedCount, removedCount: file.removedCount)
    }
}

/// One message to an agent in a conversation.
public struct ChatTurn: Sendable {
    public var message: String
    public var canEditFiles: Bool
    public var folder: String
    public var modelID: String?
    /// Nil means that the agent uses its own setting.
    public var effort: EffortLevel?
    public var sessionID: String?
    public var extraEnvironment: [String: String]
    /// Pictures that go with the message.
    public var imagePaths: [String]
    public var permissions: TurnPermissions
    /// True when the user can see a checklist, so that the agent should keep one for a long task.
    public var shouldKeepChecklist: Bool

    public init(
        message: String,
        canEditFiles: Bool,
        folder: String,
        modelID: String?,
        effort: EffortLevel? = nil,
        sessionID: String?,
        extraEnvironment: [String: String] = [:],
        imagePaths: [String] = [],
        permissions: TurnPermissions = TurnPermissions(),
        shouldKeepChecklist: Bool = false
    ) {
        self.message = message
        self.canEditFiles = canEditFiles
        self.folder = folder
        self.modelID = modelID
        self.effort = effort
        self.sessionID = sessionID
        self.extraEnvironment = extraEnvironment
        self.imagePaths = imagePaths
        self.permissions = permissions
        self.shouldKeepChecklist = shouldKeepChecklist
    }

    /// The mode from the user, limited to what this agent can do and this turn allows.
    func permissionMode(for harness: HarnessKind) -> PermissionMode {
        return permissions.mode.adjusted(for: harness, in: canEditFiles ? .edit : .ask)
    }
}

/// What an agent reports while it answers.
public enum ChatEvent: Equatable, Sendable {
    /// A few more characters of the message being written.
    case textAdded(String)
    /// A complete message. It replaces the characters that came before it.
    case textFinished(String)
    case toolStarted(ToolUse)
    /// The new title is for agents that only say what they did when it is done. Nil keeps the title as it is.
    case toolFinished(id: String, output: String, failed: Bool, newTitle: String? = nil)
    /// The agent made a checklist or changed it. This is always the whole list.
    case checklistChanged(Checklist)
}

extension ChatEvent {
    /// A short description for places that don't show the whole conversation. Nil for events that say nothing new.
    var activity: String? {
        switch self {
        case .textFinished(let text): return shorten(text)
        case .toolStarted(let tool): return tool.title
        case .checklistChanged(let checklist): return checklist.currentItem?.title
        case .textAdded, .toolFinished: return nil
        }
    }
}

public struct ChatReply: Sendable {
    public var sessionID: String?
    public var limits: [UsageLimit]
    /// Nil when the agent did not report it.
    public var contextUsage: ContextUsage?
}

public protocol ChatAgent: Sendable {
    func chat(_ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void) async throws -> ChatReply
}

extension Array where Element == ChatItem {
    /// Where the last entry is that is not a plugin. The user can open a plugin while the agent is still
    /// writing. The agent then goes on in its own entry, above the plugin.
    private var latestMessageIndex: Int? {
        return lastIndex { !$0.isPlugin }
    }

    /// The last entry that is not a plugin. Nil when there is none.
    public var latestMessage: ChatItem? {
        return latestMessageIndex.map { self[$0] }
    }

    /// Adds what the agent reported to the end of the conversation.
    public mutating func apply(_ event: ChatEvent, isMessageOpen: inout Bool) {
        switch event {
        case .textAdded(let newText):
            if isMessageOpen, let last = latestMessageIndex, case .agent(let text) = self[last].content {
                self[last].content = .agent(text + newText)
            } else {
                append(ChatItem(.agent(newText)))
                isMessageOpen = true
            }

        case .textFinished(let text):
            let message = ChecklistText(text)
            var openIndex: Int?
            if isMessageOpen, let last = latestMessageIndex, case .agent = self[last].content {
                openIndex = last
            }
            isMessageOpen = false

            if message.otherText.isEmpty && message.checklist != nil {
                // The checklist has its own entry, so nothing is left of the message.
                if let openIndex {
                    remove(at: openIndex)
                }
            } else if let openIndex {
                self[openIndex].content = .agent(message.otherText)
            } else {
                append(ChatItem(.agent(message.otherText)))
            }
            if let checklist = message.checklist {
                apply(.checklistChanged(checklist), isMessageOpen: &isMessageOpen)
            }

        case .toolStarted(let tool):
            isMessageOpen = false
            if let last = latestMessageIndex, case .tools(let tools) = self[last].content {
                self[last].content = .tools(tools + [tool])
            } else {
                append(ChatItem(.tools([tool])))
            }

        case .toolFinished(let id, let output, let failed, let newTitle):
            finishTool(id: id, output: output, failed: failed, newTitle: newTitle)

        case .checklistChanged(let checklist):
            if let index = latestChecklistIndex {
                self[index].content = .checklist(checklist)
            } else {
                isMessageOpen = false
                append(ChatItem(.checklist(checklist)))
            }
        }
    }

    /// The entries where the user starts to speak. What a message is about comes before the message itself,
    /// so this can also be a picture or a quote.
    public var startsOfTurns: Set<UUID> {
        var starts: Set<UUID> = []
        var isInUserMessage = false
        for item in self {
            if item.isFromUser && !isInUserMessage {
                starts.insert(item.id)
            }
            // Two messages in a row are two turns.
            if case .user = item.content {
                isInUserMessage = false
            } else {
                isInUserMessage = item.isFromUser
            }
        }
        return starts
    }

    /// The last reply of each answer, by the last entry of that answer. That can be the reply itself, or
    /// something that comes after it, such as the list of changes.
    public var repliesByEndOfAnswer: [UUID: UUID] {
        var replies: [UUID: UUID] = [:]
        var latestReply: UUID?
        for (index, item) in enumerated() {
            if item.endsAnswer {
                latestReply = nil
                continue
            }
            if case .agent = item.content {
                latestReply = item.id
            }
            let isLastOfAnswer = index == count - 1 || self[index + 1].endsAnswer
            if isLastOfAnswer, let latestReply {
                replies[item.id] = latestReply
            }
        }
        return replies
    }

    /// How much each file changed, by the id of the tool that edited it. `itemID` is the entry with the tools.
    /// The numbers come from the next list of changes, which counts all edits of a file together,
    /// so only the last edit of each file gets them.
    public func changedFiles(byToolsNear itemID: UUID) -> [String: ChangedFile] {
        guard let index = firstIndex(where: { $0.id == itemID }) else {
            return [:]
        }
        var files: [ChangedFile] = []
        var end = index
        while end < endIndex, !self[end].endsEdits {
            end += 1
        }
        if end < endIndex, case .changes(let changedFiles) = self[end].content {
            files = changedFiles
        }
        if files.isEmpty {
            return [:]
        }
        let start = self[..<index].lastIndex { $0.endsEdits } ?? startIndex

        var result: [String: ChangedFile] = [:]
        var foundPaths: Set<String> = []
        for item in self[start..<end].reversed() {
            guard case .tools(let tools) = item.content else {
                continue
            }
            for tool in tools.reversed() where tool.kind == .edit && tool.status == .done {
                let words = tool.title.split { $0.isWhitespace || $0 == "," || $0 == ":" }.map(String.init)
                let editedFiles = files.filter { words.contains(FileTree.name(of: $0.path)) }
                // With more than one, it is not clear which file the numbers are for.
                if editedFiles.count == 1, foundPaths.insert(editedFiles[0].path).inserted {
                    result[tool.id] = editedFiles[0]
                }
            }
        }
        return result
    }

    /// Where the checklist for the user's latest message is. Nil when there is none.
    /// A list for an earlier message stays as it was, because it shows what was done for that one.
    private var latestChecklistIndex: Int? {
        for index in indices.reversed() {
            switch self[index].content {
            case .checklist: return index
            case .user: return nil
            default: continue
            }
        }
        return nil
    }

    /// The checklist for the user's latest message. Nil when there is none.
    public var latestChecklist: Checklist? {
        guard let index = latestChecklistIndex, case .checklist(let checklist) = self[index].content else {
            return nil
        }
        return checklist
    }

    private mutating func finishTool(id: String, output: String, failed: Bool, newTitle: String?) {
        for itemIndex in indices.reversed() {
            guard case .tools(var tools) = self[itemIndex].content,
                  let toolIndex = tools.firstIndex(where: { $0.id == id }) else {
                continue
            }
            tools[toolIndex].status = failed ? .failed : .done
            if let newTitle {
                tools[toolIndex].title = newTitle
            }
            if !output.isEmpty {
                let command = tools[toolIndex].details
                tools[toolIndex].details = command.isEmpty ? output : command + "\n\n" + output
            }
            self[itemIndex].content = .tools(tools)
            return
        }
    }

    /// Says that the user has to sign in first. Returns the id of the new entry.
    public mutating func addSignInNeeded(_ error: SignInNeededError) -> UUID {
        // Claude Code also sends the same text as a normal message. Showing it once is enough.
        if let last = latestMessageIndex, case .agent(let text) = self[last].content, error.message.hasSuffix(text) {
            remove(at: last)
        }
        let item = ChatItem(.signInNeeded(error.harness, error.message))
        append(item)
        return item.id
    }

    /// Says that another agent takes over. Only the latest of several switches in a row is kept.
    public mutating func addSwitch(to harness: HarnessKind) {
        append(ChatItem(.notice(ChatItem.switchNoticeStart + harness.name + ChatItem.switchNoticeEnd)))
        removeRepeatedSwitches()
    }

    /// Removes each switch that was directly followed by another one, since nothing was said in between.
    public mutating func removeRepeatedSwitches() {
        var keptItems: [ChatItem] = []
        for item in self {
            if item.isSwitchNotice, let lastItem = keptItems.last, lastItem.isSwitchNotice {
                keptItems.removeLast()
            }
            keptItems.append(item)
        }
        self = keptItems
    }

    /// Nothing is running any more, for example because the user pressed Stop.
    public mutating func closeOpenWork() {
        for itemIndex in indices {
            if case .checklist(var checklist) = self[itemIndex].content {
                checklist.stopCurrentWork()
                self[itemIndex].content = .checklist(checklist)
            }
            guard case .tools(var tools) = self[itemIndex].content else {
                continue
            }
            for toolIndex in tools.indices where tools[toolIndex].status == .running {
                tools[toolIndex].status = .failed
            }
            self[itemIndex].content = .tools(tools)
        }
    }

    /// The file that the conversation mentioned last. Nil when it did not mention any.
    public var latestFilePath: String? {
        for item in reversed() {
            switch item.content {
            case .code(let selection): return selection.path
            case .openFile(let path): return path
            default: continue
            }
        }
        return nil
    }

    /// The messages so far as plain text, for an agent that was not there.
    public func transcript(maxCharacters: Int) -> String {
        var lines: [String] = []
        for item in self {
            switch item.content {
            case .user(let text): lines.append("User: \(text)")
            case .images(let images):
                let names = images.map { $0.name }.joined(separator: ", ")
                lines.append("The user added pictures that you can't see: \(names)")
            case .code(let selection): lines.append(selection.explanationForAgent)
            case .openFile(let path): lines.append("The user had \(path) open.")
            case .quote(let quote): lines.append(quote.explanationForAgent)
            case .agent(let text): lines.append("Agent: \(text)")
            case .checklist(let checklist): lines.append(checklist.explanationForAgent)
            default: continue
            }
        }
        return String(lines.joined(separator: "\n\n").suffix(maxCharacters))
    }
}

// MARK: Claude Code

extension ClaudeCodeAgent: ChatAgent {
    private static let maxOutputCharacters = 4_000

    static func chatArguments(for turn: ChatTurn) -> [String] {
        var arguments = [
            "--print", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--permission-mode", turn.permissionMode(for: .claudeCode).rawValue
        ]
        let canAsk = turn.permissions.askUser != nil
        arguments += ClaudePermissions.arguments(canAsk: canAsk)
        arguments += ["--disallowedTools", blockedTools]
        if !turn.canEditFiles {
            arguments.append("Edit,Write,NotebookEdit")
        }
        arguments += inputArguments(imagePaths: turn.imagePaths, canAsk: canAsk)
        if let modelID = turn.modelID {
            arguments += ["--model", modelID]
        }
        if let effort = turn.effort {
            arguments += ["--effort", effort.id]
        }
        if let sessionID = turn.sessionID {
            arguments += ["--resume", sessionID]
        }
        if turn.shouldKeepChecklist {
            arguments += ["--append-system-prompt", Checklist.request(toolName: checklistTool)]
        }
        return arguments
    }

    private static let checklistTool = "TodoWrite"

    /// Claude Code leaves out its checklist when another app starts it. The first setting brings it back.
    /// The second one chooses the tool that sends the whole list each time, instead of single changes.
    /// The third one has the tool ready from the start. Otherwise the agent has to search for it first.
    static func chatEnvironment(for turn: ChatTurn) -> [String: String] {
        var environment = turn.extraEnvironment
        if turn.shouldKeepChecklist {
            environment["CLAUDE_CODE_ENABLE_TODO_TOOLS"] = "1"
            environment["CLAUDE_CODE_ENABLE_TASKS"] = "0"
            environment["CLAUDE_CODE_UPFRONT_TOOLS"] = checklistTool
        }
        return environment
    }

    public func chat(
        _ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> ChatReply {
        guard let program = ToolFinder.shared.path(of: HarnessKind.claudeCode.commandName) else {
            throw CrosscodeError("Claude Code is not installed. Install it from the model menu.")
        }
        let request = CommandRequest(
            program: program, arguments: ClaudeCodeAgent.chatArguments(for: turn), folder: turn.folder,
            input: try ClaudeCodeAgent.makeInput(
                turn.message, imagePaths: turn.imagePaths, canAsk: turn.permissions.askUser != nil),
            extraEnvironment: ClaudeCodeAgent.chatEnvironment(for: turn))
        let builder = ReplyBuilder()
        let result = try await ClaudeCodeAgent.start(
            request, permissions: turn.permissions, canApprovePlans: true
        ) { line in
            ClaudeCodeAgent.readChat(line, into: builder, onEvent: onEvent)
        }
        return try builder.makeChatReply(agentName: HarnessKind.claudeCode.name, result: result)
    }

    static func readChat(_ line: String, into builder: ReplyBuilder, onEvent: (ChatEvent) -> Void) {
        guard let event = readJSONObject(line) else {
            return
        }
        // The session id, usage and errors are the same as in the other kind of turn.
        read(line, into: builder, onActivity: { _ in })

        // Helpers that Claude Code starts have their own messages. Only show the main one.
        if event["parent_tool_use_id"] is String {
            return
        }

        let message = event["message"] as? [String: Any]
        let parts = message?["content"] as? [[String: Any]] ?? []
        switch event["type"] as? String {
        case "stream_event":
            let innerEvent = event["event"] as? [String: Any]
            let delta = innerEvent?["delta"] as? [String: Any]
            if let text = delta?["text"] as? String, !text.isEmpty {
                onEvent(.textAdded(text))
            }

        case "assistant":
            for part in parts {
                if let text = part["text"] as? String, !text.isEmpty {
                    onEvent(.textFinished(text))
                } else if let plan = readPlan(part) {
                    // The user has to read the plan before they can agree to it.
                    onEvent(.textFinished(plan))
                } else if part["name"] as? String == checklistTool {
                    if let checklist = readChecklist(part) {
                        onEvent(.checklistChanged(checklist))
                    }
                } else if let tool = readTool(part) {
                    onEvent(.toolStarted(tool))
                }
            }

        case "user":
            for part in parts {
                guard let id = part["tool_use_id"] as? String else {
                    continue
                }
                let output = part["content"] as? String ?? ""
                let failed = part["is_error"] as? Bool ?? false
                onEvent(.toolFinished(id: id, output: String(output.prefix(maxOutputCharacters)), failed: failed))
            }

        default:
            break
        }
    }

    private static func readPlan(_ part: [String: Any]) -> String? {
        let input = part["input"] as? [String: Any]
        guard part["name"] as? String == ClaudePermissions.planTool, let plan = input?["plan"] as? String else {
            return nil
        }
        return plan.isEmpty ? nil : plan
    }

    private static func readChecklist(_ part: [String: Any]) -> Checklist? {
        let input = part["input"] as? [String: Any]
        return Checklist.read(input?["todos"] as? [[String: Any]] ?? [])
    }

    private static func readTool(_ part: [String: Any]) -> ToolUse? {
        guard part["type"] as? String == "tool_use",
              let id = part["id"] as? String, let name = part["name"] as? String else {
            return nil
        }
        let input = part["input"] as? [String: Any] ?? [:]
        let filePath = input["file_path"] as? String ?? ""
        let fileName = URL(fileURLWithPath: filePath).lastPathComponent
        let pattern = input["pattern"] as? String ?? ""

        switch name {
        case "Read":
            return ToolUse(id: id, kind: .read, title: "Read \(fileName)")
        case "Edit":
            let title = EditSummary.describe(
                fileName: fileName,
                oldText: input["old_string"] as? String ?? "",
                newText: input["new_string"] as? String ?? "")
            return ToolUse(id: id, kind: .edit, title: title)
        case "Write":
            let content = input["content"] as? String ?? ""
            let title = EditSummary.describe(fileName: fileName, oldText: "", newText: content)
            return ToolUse(id: id, kind: .edit, title: title)
        case "NotebookEdit":
            return ToolUse(id: id, kind: .edit, title: describeNotebookEdit(input))
        case "Bash":
            let command = input["command"] as? String ?? ""
            let description = input["description"] as? String ?? CommandSummary.describe(command)
            return ToolUse(id: id, kind: .command, title: shorten(description), details: command)
        case "Grep", "Glob":
            return ToolUse(id: id, kind: .search, title: "Searched for \(shorten(pattern, to: 60))")
        default:
            let description = input["description"] as? String ?? "Used \(name)"
            return ToolUse(id: id, kind: .other, title: shorten(description))
        }
    }

    private static func describeNotebookEdit(_ input: [String: Any]) -> String {
        let path = input["notebook_path"] as? String ?? ""
        let fileName = (path as NSString).lastPathComponent
        switch input["edit_mode"] as? String {
        case "insert": return "Added a cell to \(fileName)"
        case "delete": return "Removed a cell from \(fileName)"
        default: return "Changed a cell in \(fileName)"
        }
    }
}

// MARK: Codex

extension CodexAgent: ChatAgent {
    private static let maxOutputCharacters = 4_000
    /// For agents that have no plan mode of their own.
    static let requestToPlan = "Only write a plan for this. You can't change files until the user agrees."

    static func chatArguments(for turn: ChatTurn) -> [String] {
        let sandbox = sandboxName(for: turn.permissionMode(for: .codex))
        var arguments = ["exec"]
        if turn.sessionID != nil {
            arguments.append("resume")
        }
        // Codex refuses folders without git, unless told that the user chose one.
        arguments.append("--skip-git-repo-check")
        arguments += imageArguments(turn.imagePaths)
        arguments += ["--json", "--config", "sandbox_mode=\"\(sandbox)\""]
        if let modelID = turn.modelID {
            arguments += ["--model", modelID]
        }
        arguments += effortArguments(turn.effort)
        if let sessionID = turn.sessionID {
            arguments.append(sessionID)
        }
        // "-" means: read the message from standard input.
        arguments.append("-")
        return arguments
    }

    public func chat(
        _ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> ChatReply {
        guard let program = ToolFinder.shared.path(of: HarnessKind.codex.commandName) else {
            throw CrosscodeError("Codex is not installed. Install it from the model menu.")
        }
        let request = CommandRequest(
            program: program, arguments: CodexAgent.chatArguments(for: turn), folder: turn.folder,
            input: CodexAgent.makeMessage(for: turn), extraEnvironment: turn.extraEnvironment)
        let builder = ReplyBuilder()
        let result = try await CommandRunner.run(request) { line in
            CodexAgent.readChat(line, into: builder, onEvent: onEvent)
        }
        builder.readCodexUsage(extraEnvironment: turn.extraEnvironment)
        return try builder.makeChatReply(agentName: HarnessKind.codex.name, result: result)
    }

    /// Codex has no plan mode of its own here, so the message has to say it.
    static func makeMessage(for turn: ChatTurn) -> String {
        if turn.permissionMode(for: .codex) != .plan {
            return turn.messageWithChecklistRequest
        }
        return requestToPlan + "\n\n" + turn.messageWithChecklistRequest
    }

    static func readChat(_ line: String, into builder: ReplyBuilder, onEvent: (ChatEvent) -> Void) {
        guard let event = readJSONObject(line), let type = event["type"] as? String else {
            return
        }
        read(line, into: builder, onActivity: { _ in })

        guard let item = event["item"] as? [String: Any], let id = item["id"] as? String else {
            return
        }
        let itemType = item["type"] as? String
        if itemType == "todo_list" {
            // The last report only says that the turn is over, and the list in it is the same.
            let checklist = Checklist.readCodex(item["items"] as? [[String: Any]] ?? [])
            if let checklist, type != "item.completed" {
                onEvent(.checklistChanged(checklist))
            }
        } else if type == "item.started", let tool = readTool(item, id: id) {
            if let path = pathOfOnlyEdit(item) {
                builder.textBeforeEdit[id] = readSmallFile(path)
            }
            onEvent(.toolStarted(tool))
        } else if type == "item.completed" && itemType == "agent_message" {
            onEvent(.textFinished(item["text"] as? String ?? ""))
        } else if type == "item.completed" {
            let output = item["aggregated_output"] as? String ?? ""
            let failed = item["status"] as? String == "failed"
            let newTitle = failed ? nil : describeFinishedEdit(item, id: id, builder: builder)
            onEvent(.toolFinished(
                id: id, output: String(output.prefix(maxOutputCharacters)), failed: failed, newTitle: newTitle))
        }
    }

    // MARK: Edits

    /// Codex only names the files that it edits. To say what it did, Crosscode compares the file
    /// before and after. Nil when that shows nothing, such as when the edit was there before the first look.
    private static func describeFinishedEdit(
        _ item: [String: Any], id: String, builder: ReplyBuilder
    ) -> String? {
        guard let oldText = builder.textBeforeEdit.removeValue(forKey: id), !oldText.isEmpty,
              let path = pathOfOnlyEdit(item), let newText = readSmallFile(path), newText != oldText else {
            return nil
        }
        let fileName = (path as NSString).lastPathComponent
        return EditSummary.describe(fileName: fileName, oldText: oldText, newText: newText)
    }

    /// The full path of the file, when this is an edit of one file that was already there. Otherwise nil.
    private static func pathOfOnlyEdit(_ item: [String: Any]) -> String? {
        let changes = item["changes"] as? [[String: Any]] ?? []
        guard item["type"] as? String == "file_change", changes.count == 1,
              changes[0]["kind"] as? String == "update",
              let path = changes[0]["path"] as? String, path.hasPrefix("/") else {
            return nil
        }
        return path
    }

    /// Nil for a file that is not text, or so large that reading it would hold up the conversation.
    private static func readSmallFile(_ path: String) -> String? {
        let maxBytes = 1_000_000
        let attributes = try? FileManager.default.attributesOfItem(atPath: path)
        guard let size = attributes?[.size] as? Int, size <= maxBytes else {
            return nil
        }
        return try? String(contentsOfFile: path, encoding: .utf8)
    }

    /// Such as "Created a.go" or "Edited b.go and c.go".
    private static func describeFileChanges(_ changes: [[String: Any]]) -> String {
        var names: [String] = []
        var kinds: Set<String> = []
        for change in changes {
            if let path = change["path"] as? String {
                names.append((path as NSString).lastPathComponent)
                kinds.insert(change["kind"] as? String ?? "update")
            }
        }
        var action = "Edited"
        if kinds == ["add"] {
            action = "Created"
        } else if kinds == ["delete"] {
            action = "Deleted"
        }
        return "\(action) \(EditSummary.join(names))"
    }

    private static func readTool(_ item: [String: Any], id: String) -> ToolUse? {
        switch item["type"] as? String {
        case "command_execution":
            let command = withoutShell(item["command"] as? String ?? "")
            return ToolUse(id: id, kind: .command, title: CommandSummary.describe(command), details: command)
        case "file_change":
            let changes = item["changes"] as? [[String: Any]] ?? []
            return ToolUse(id: id, kind: .edit, title: describeFileChanges(changes))
        case "web_search":
            return ToolUse(id: id, kind: .search, title: "Searched the web")
        default:
            return nil
        }
    }

    /// Codex wraps each command: /bin/zsh -lc "go test" becomes go test.
    private static func withoutShell(_ command: String) -> String {
        let marker = " -lc "
        guard let range = command.range(of: marker) else {
            return command
        }
        let inner = String(command[range.upperBound...])
        guard let first = inner.first, first == "\"" || first == "'", inner.last == first, inner.count > 1 else {
            return inner
        }
        return String(inner.dropFirst().dropLast())
    }
}

extension ReplyBuilder {
    func makeChatReply(agentName: String, result: CommandResult) throws -> ChatReply {
        try checkForProblem(agentName: agentName, result: result)
        return ChatReply(sessionID: sessionID, limits: limits, contextUsage: contextUsage)
    }
}

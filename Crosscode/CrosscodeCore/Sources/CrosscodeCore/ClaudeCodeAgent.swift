import Foundation

/// Runs the user's own `claude` program, signed in the way they already are.
public struct ClaudeCodeAgent: Agent {
    public init() {}

    static func arguments(for turn: AgentTurn) -> [String] {
        var permissionMode = "plan"
        if turn.canEditFiles {
            permissionMode = turn.permissions.mode.adjusted(for: .claudeCode, in: .steps).rawValue
        } else if turn.isQuickQuestion {
            // Plan mode would ask for a plan. Without tools, nothing can be changed anyway.
            permissionMode = "default"
        }

        var arguments = [
            "--print",
            "--output-format", "stream-json",
            "--verbose",
            "--permission-mode", permissionMode,
            "--json-schema", turn.answerSchema
        ]
        let canAsk = turn.permissions.askUser != nil
        arguments += ClaudePermissions.arguments(canAsk: canAsk)
        arguments += ["--disallowedTools", blockedTools]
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
        if turn.isQuickQuestion {
            // No tools, none of the user's own additions, and no saved conversation.
            arguments += ["--tools", "", "--safe-mode", "--no-session-persistence"]
        }
        return arguments
    }

    /// Tools that Crosscode never offers.
    /// The first one shows a list of choices, which Crosscode has no place for. Without it,
    /// the agent asks its question in a normal message.
    /// The second one lets the agent switch to plan mode by itself. After a plan it may edit
    /// files freely, so only the user can choose that mode.
    static let blockedTools = "AskUserQuestion,EnterPlanMode"

    /// How Claude Code marks a message that says the user is not signed in.
    private static let signInErrorName = "authentication_failed"

    /// Plain text has no place for pictures or for answers to permission questions,
    /// so a message with those is sent as JSON.
    static func inputArguments(imagePaths: [String], canAsk: Bool) -> [String] {
        return imagePaths.isEmpty && !canAsk ? [] : ["--input-format", "stream-json"]
    }

    static func makeInput(_ prompt: String, imagePaths: [String], canAsk: Bool = false) throws -> String {
        if imagePaths.isEmpty && !canAsk {
            return prompt
        }
        var parts: [[String: Any]] = []
        for path in imagePaths {
            let file = URL(fileURLWithPath: path)
            guard let fileType = ImageFileType(rawValue: file.pathExtension) else {
                throw CrosscodeError("Claude Code can't read the picture \(file.lastPathComponent).")
            }
            let source = [
                "type": "base64",
                "media_type": fileType.mediaType,
                "data": try Data(contentsOf: file).base64EncodedString()
            ]
            parts.append(["type": "image", "source": source])
        }
        parts.append(["type": "text", "text": prompt])

        let message: [String: Any] = ["role": "user", "content": parts]
        let line = try JSONSerialization.data(withJSONObject: ["type": "user", "message": message])
        return String(decoding: line, as: UTF8.self) + "\n"
    }

    /// Runs Claude Code, and lets it ask for permission when someone can answer.
    static func start(
        _ request: CommandRequest, permissions: TurnPermissions, canApprovePlans: Bool,
        onLine: @escaping @Sendable (String) -> Void
    ) async throws -> CommandResult {
        guard let askUser = permissions.askUser else {
            return try await CommandRunner.run(request, onLine: onLine)
        }
        let input = LiveInput()
        let questions = ClaudePermissions(input: input, canApprovePlans: canApprovePlans, askUser: askUser)
        return try await CommandRunner.run(request, liveInput: input) { line in
            onLine(line)
            questions.read(line)
        }
    }

    public func run(
        _ turn: AgentTurn,
        onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> AgentReply {
        guard let program = ToolFinder.shared.path(of: HarnessKind.claudeCode.commandName) else {
            throw CrosscodeError("Claude Code is not installed. Install it, then try again.")
        }
        let request = CommandRequest(
            program: program,
            arguments: ClaudeCodeAgent.arguments(for: turn),
            folder: turn.folder,
            input: try ClaudeCodeAgent.makeInput(
                turn.prompt, imagePaths: turn.imagePaths, canAsk: turn.permissions.askUser != nil),
            extraEnvironment: turn.extraEnvironment
        )
        let builder = ReplyBuilder()
        let result = try await ClaudeCodeAgent.start(
            request, permissions: turn.permissions, canApprovePlans: false
        ) { line in
            ClaudeCodeAgent.read(line, into: builder, onActivity: onActivity)
        }
        return try builder.makeReply(agentName: HarnessKind.claudeCode.name, result: result)
    }

    static func read(_ line: String, into builder: ReplyBuilder, onActivity: (String) -> Void) {
        guard let event = readJSONObject(line), let type = event["type"] as? String else {
            return
        }

        switch type {
        case "assistant":
            let message = event["message"] as? [String: Any]
            let parts = message?["content"] as? [[String: Any]] ?? []
            if event["error"] as? String == signInErrorName {
                builder.harnessToSignIn = .claudeCode
            }
            for part in parts {
                if let activity = describe(part) {
                    onActivity(activity)
                }
            }

        case "rate_limit_event":
            builder.limits = UsageLimit.readClaudeCode(event)

        case "control_response":
            if let contextUsage = ContextUsage.readClaudeCode(event) {
                builder.contextUsage = contextUsage
            }

        case "result":
            builder.sessionID = event["session_id"] as? String
            let isError = event["is_error"] as? Bool ?? false
            if isError {
                let problem = event["result"] as? String ?? "it did not say why"
                builder.problem = problem
                if problem.contains(HarnessKind.claudeCode.loginCommand) {
                    // Not every message about an expired sign-in is certain to have the error name.
                    builder.harnessToSignIn = .claudeCode
                }
                return
            }
            if let answer = event["structured_output"] {
                builder.answer = try? JSONSerialization.data(withJSONObject: answer)
            }

        default:
            // Other event types carry details that Crosscode does not show.
            break
        }
    }

    private static func describe(_ part: [String: Any]) -> String? {
        let type = part["type"] as? String
        if type == "text", let text = part["text"] as? String, !text.isEmpty {
            return shorten(text)
        }
        guard type == "tool_use", let tool = part["name"] as? String else {
            return nil
        }

        let input = part["input"] as? [String: Any] ?? [:]
        if tool == "StructuredOutput" {
            return "Writing the explanation"
        }
        if let filePath = input["file_path"] as? String {
            return "\(tool) \(URL(fileURLWithPath: filePath).lastPathComponent)"
        }
        if let description = input["description"] as? String {
            return shorten(description)
        }
        return "Using \(tool)"
    }
}

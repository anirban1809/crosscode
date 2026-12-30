import Foundation

/// Runs the user's own `agy` program, signed in the way they already are.
///
/// The program can be used in two ways, and Crosscode needs both. As a server it can ask for
/// permission, but it can't promise an answer in a fixed form. When it runs a single message
/// it is the other way around. Both can continue the same conversation.
public struct AntigravityAgent: Agent, ChatAgent {
    public init() {}

    private static let requestForAnswer = """
        Give your final answer to my last request now, in the required form. \
        Base it on what you have done so far. Do not use any tools.
        """

    // MARK: Conversations

    public func chat(
        _ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> ChatReply {
        let builder = ReplyBuilder()
        let result = try await AntigravityAgent.converse(turn, into: builder, onEvent: onEvent)
        return try builder.makeChatReply(agentName: HarnessKind.antigravity.name, result: result)
    }

    private static func converse(
        _ turn: ChatTurn, into builder: ReplyBuilder, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> CommandResult {
        let mode = turn.permissionMode(for: .antigravity)
        return try await ACPConversation.run(
            turn, mode: mode, rules: AntigravityRules(), program: try findProgram(),
            arguments: serverArguments(for: mode), into: builder, onEvent: onEvent)
    }

    static func serverArguments(for mode: PermissionMode) -> [String] {
        // "acp" stands for Agent Client Protocol, a common way for apps to talk to coding agents.
        if mode == .bypassPermissions {
            return ["acp", "--dangerously-skip-permissions"]
        }
        return ["acp"]
    }

    // MARK: Answers in a fixed form

    public func run(
        _ turn: AgentTurn, onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> AgentReply {
        if turn.isQuickQuestion {
            return try await askForAnswer(turn, prompt: turn.prompt, sessionID: nil, contextUsage: nil)
        }

        let builder = ReplyBuilder()
        let result = try await AntigravityAgent.converse(AntigravityAgent.makeChatTurn(turn), into: builder) { event in
            if let activity = event.activity {
                onActivity(activity)
            }
        }
        let work = try builder.makeChatReply(agentName: HarnessKind.antigravity.name, result: result)

        onActivity("Writing the answer")
        return try await askForAnswer(
            turn, prompt: AntigravityAgent.requestForAnswer, sessionID: work.sessionID,
            contextUsage: work.contextUsage)
    }

    static func makeChatTurn(_ turn: AgentTurn) -> ChatTurn {
        var permissions = turn.permissions
        if turn.canEditFiles {
            permissions.mode = permissions.mode.adjusted(for: .antigravity, in: .steps)
        } else {
            // Its plan mode would write a document, and Crosscode wants the plan as the answer.
            permissions.mode = .manual
        }
        return ChatTurn(
            message: turn.prompt, canEditFiles: turn.canEditFiles, folder: turn.folder, modelID: turn.modelID,
            effort: turn.effort, sessionID: turn.sessionID, extraEnvironment: turn.extraEnvironment,
            imagePaths: turn.imagePaths, permissions: permissions)
    }

    private func askForAnswer(
        _ turn: AgentTurn, prompt: String, sessionID: String?, contextUsage: ContextUsage?
    ) async throws -> AgentReply {
        let request = CommandRequest(
            program: try AntigravityAgent.findProgram(),
            arguments: AntigravityAgent.answerArguments(for: turn, sessionID: sessionID),
            folder: turn.folder,
            input: prompt,
            extraEnvironment: turn.extraEnvironment
        )
        let builder = ReplyBuilder()
        builder.contextUsage = contextUsage
        let result = try await CommandRunner.run(request) { line in
            AntigravityAgent.readAnswer(line, into: builder)
        }
        return try builder.makeReply(agentName: HarnessKind.antigravity.name, result: result)
    }

    /// In this form, the program refuses everything that needs permission.
    static func answerArguments(for turn: AgentTurn, sessionID: String?) -> [String] {
        var arguments = [
            "--output-format", "stream-json", "--json-schema", turn.answerSchema,
            // A message that starts with "/" is still a message.
            "--disable-slash-commands"
        ]
        if let modelID = turn.modelID {
            arguments += ["--model", modelID]
        }
        if turn.isQuickQuestion {
            arguments += ["--effort", "low"]
        } else if let effort = turn.effort {
            arguments += ["--effort", effort.id]
        }
        if let sessionID {
            arguments += ["--conversation", sessionID]
        }
        return arguments
    }

    /// What the program says when nobody is signed in: "authentication failed or timed out".
    private static let signInErrorText = "authentication failed"

    static func readAnswer(_ line: String, into builder: ReplyBuilder) {
        guard let event = readJSONObject(line), event["event"] as? String == "result",
              let result = event["result"] as? [String: Any] else {
            return
        }
        builder.sessionID = result["conversation_id"] as? String
        if result["status"] as? String != "SUCCESS" {
            let problem = result["error"] as? String ?? "it did not say why"
            builder.problem = problem
            if problem.contains(signInErrorText) {
                builder.harnessToSignIn = .antigravity
            }
            return
        }
        if let answer = result["structured_output"] {
            builder.answer = try? JSONSerialization.data(withJSONObject: answer)
        }
    }

    private static func findProgram() throws -> String {
        guard let program = ToolFinder.shared.path(of: HarnessKind.antigravity.commandName) else {
            throw CrosscodeError("Antigravity is not installed. Install it from the model menu.")
        }
        return program
    }
}

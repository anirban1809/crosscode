import Foundation

/// How to start an agent that speaks ACP and nothing else, besides what is special about it.
protocol ACPProgram: ACPRules {
    var harness: HarnessKind { get }

    /// `mode` is the one that really counts for this agent, not always the one that the user chose.
    func arguments(for turn: ChatTurn, mode: PermissionMode) -> [String]

    /// Settings that the program reads when it starts. These replace the ones in the session's environment.
    func environment(for mode: PermissionMode) -> [String: String]
}

extension ACPProgram {
    var agentName: String { return harness.name }

    func environment(for mode: PermissionMode) -> [String: String] {
        return [:]
    }
}

/// Runs an agent that speaks ACP, signed in the way the user already is.
///
/// ACP has no way to promise an answer in a fixed form. For those answers, this describes the form in a
/// message, checks what comes back, and asks again when it does not fit.
struct ACPAgent: Agent, ChatAgent {
    private static let maxTriesForAnswer = 3
    private static let requestForAnswer = """
        Give your final answer to my last request now. Base it on what you have done so far. Do not use any tools.
        """
    private static let requestForOtherForm = "I could not read that answer. Give the same answer again in the required form."

    let program: ACPProgram

    // MARK: Conversations

    func chat(
        _ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> ChatReply {
        let harness = program.harness
        guard let path = ToolFinder.shared.path(of: harness.commandName) else {
            throw CrosscodeError("\(harness.name) is not installed. Install it from the model menu.")
        }
        let mode = turn.permissionMode(for: harness)
        var turn = turn
        for (name, value) in program.environment(for: mode) {
            turn.extraEnvironment[name] = value
        }
        let builder = ReplyBuilder()
        let result = try await ACPConversation.run(
            turn, mode: mode, rules: program, program: path, arguments: program.arguments(for: turn, mode: mode),
            into: builder, onEvent: onEvent)
        return try builder.makeChatReply(agentName: harness.name, result: result)
    }

    // MARK: Answers in a fixed form

    func run(
        _ turn: AgentTurn, onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> AgentReply {
        if turn.isQuickQuestion {
            return try await askForAnswer(turn, request: turn.prompt, sessionID: nil)
        }
        let work = try await chat(makeWorkTurn(turn)) { event in
            if let activity = event.activity {
                onActivity(activity)
            }
        }
        onActivity("Writing the answer")
        return try await askForAnswer(turn, request: Self.requestForAnswer, sessionID: work.sessionID)
    }

    func makeWorkTurn(_ turn: AgentTurn) -> ChatTurn {
        var permissions = turn.permissions
        if turn.canEditFiles {
            permissions.mode = permissions.mode.adjusted(for: program.harness, in: .steps)
        } else {
            // A plan mode would write a document, and Crosscode wants the plan as the answer.
            permissions.mode = .manual
        }
        return ChatTurn(
            message: turn.prompt, canEditFiles: turn.canEditFiles, folder: turn.folder, modelID: turn.modelID,
            effort: turn.effort, sessionID: turn.sessionID, extraEnvironment: turn.extraEnvironment,
            imagePaths: turn.imagePaths, permissions: permissions)
    }

    /// The work is done by now, so the agent gets no permission for anything here.
    private func askForAnswer(_ turn: AgentTurn, request: String, sessionID: String?) async throws -> AgentReply {
        var answerTurn = ChatTurn(
            message: Self.describeForm(request: request, schema: turn.answerSchema), canEditFiles: false,
            folder: turn.folder, modelID: turn.modelID, effort: turn.effort, sessionID: sessionID,
            extraEnvironment: turn.extraEnvironment, permissions: TurnPermissions(mode: .dontAsk))
        if turn.isQuickQuestion {
            answerTurn.effort = EffortLevel("low")
        }

        for _ in 1...Self.maxTriesForAnswer {
            let messages = FinishedMessages()
            let reply = try await chat(answerTurn) { event in
                if case .textFinished(let text) = event {
                    messages.add(text)
                }
            }
            if let answer = Self.findAnswer(in: messages.all, schema: turn.answerSchema) {
                return AgentReply(answer: answer, sessionID: reply.sessionID, contextUsage: reply.contextUsage)
            }
            answerTurn.sessionID = reply.sessionID
            answerTurn.message = Self.describeForm(request: Self.requestForOtherForm, schema: turn.answerSchema)
        }
        throw CrosscodeError("\(program.harness.name) answered in a form Crosscode could not read. Try again.")
    }

    static func describeForm(request: String, schema: String) -> String {
        return """
            \(request)

            Reply with one JSON object and nothing else: no other text before or after it. \
            It has to follow this JSON Schema:
            \(schema)
            """
    }

    /// Agents sometimes write a sentence around the object, or put it in a code block.
    /// The last message comes first, because earlier ones can be about something else.
    static func findAnswer(in messages: [String], schema: String) -> Data? {
        let requiredNames = readJSONObject(schema)?["required"] as? [String] ?? []
        for message in messages.reversed() {
            guard let start = message.firstIndex(of: "{"), let end = message.lastIndex(of: "}"), start < end else {
                continue
            }
            let text = String(message[start...end])
            guard let object = readJSONObject(text) else {
                continue
            }
            if requiredNames.allSatisfy({ object[$0] != nil }) {
                return Data(text.utf8)
            }
        }
        return nil
    }
}

/// Keeps the messages of an agent. They arrive on a background thread, so a lock protects them.
private final class FinishedMessages: @unchecked Sendable {
    private let lock = NSLock()
    private var messages: [String] = []

    func add(_ message: String) {
        lock.withLock { messages.append(message) }
    }

    var all: [String] { return lock.withLock { messages } }
}

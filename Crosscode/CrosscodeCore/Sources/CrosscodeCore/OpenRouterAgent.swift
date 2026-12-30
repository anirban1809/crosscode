import Foundation

/// Runs Claude Code with a model from OpenRouter.
/// OpenRouter understands the same messages as Anthropic, so the `claude` program
/// only has to know another address. The user's own Claude sign-in is not used or changed.
public struct OpenRouterAgent: Agent, ChatAgent {
    /// Claude Code would otherwise keep trying for minutes with a key that no longer works.
    private static let maxRetries = 3
    /// Claude Code asks for answers of this length when it does not know the model.
    private static let usualAnswerTokens = 32_000

    private let address: URL
    private let readKey: @Sendable () throws -> String?

    public init() {
        self.init(address: OpenRouterModels.address, readKey: { try OpenRouterKey.shared.read() })
    }

    init(address: URL, readKey: @escaping @Sendable () throws -> String?) {
        self.address = address
        self.readKey = readKey
    }

    public func run(
        _ turn: AgentTurn, onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> AgentReply {
        var routedTurn = turn
        let variables = try makeVariables(modelID: turn.modelID)
        routedTurn.extraEnvironment.merge(variables) { _, openRouterValue in openRouterValue }
        do {
            return try await ClaudeCodeAgent().run(routedTurn, onActivity: onActivity)
        } catch let error as SignInNeededError {
            throw Self.explain(error)
        }
    }

    public func chat(
        _ turn: ChatTurn, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> ChatReply {
        var routedTurn = turn
        let variables = try makeVariables(modelID: turn.modelID)
        routedTurn.extraEnvironment.merge(variables) { _, openRouterValue in openRouterValue }
        do {
            return try await ClaudeCodeAgent().chat(routedTurn, onEvent: onEvent)
        } catch let error as SignInNeededError {
            throw Self.explain(error)
        }
    }

    /// Claude Code thinks that its own sign-in is the problem, but it is the key.
    private static func explain(_ error: SignInNeededError) -> SignInNeededError {
        return SignInNeededError(.openRouter, "OpenRouter did not accept your API key. " + error.message)
    }

    private func makeVariables(modelID: String?) throws -> [String: String] {
        guard let key = try readKey() else {
            throw SignInNeededError(.openRouter, "OpenRouter needs an API key. You can add it in Settings.")
        }
        return Self.variables(key: key, address: address, modelID: modelID)
    }

    /// The settings for the `claude` program. OpenRouter's guide names the first three:
    /// https://openrouter.ai/docs/guides/coding-agents/claude-code-integration
    static func variables(
        key: String, address: URL, modelID: String?, limits: OpenRouterModelLimits = .shared
    ) -> [String: String] {
        var variables = [
            "ANTHROPIC_BASE_URL": address.absoluteString,
            "ANTHROPIC_AUTH_TOKEN": key,
            // Has to be empty, or Claude Code could use a key for Anthropic instead.
            "ANTHROPIC_API_KEY": "",
            "CLAUDE_CODE_MAX_RETRIES": String(maxRetries)
        ]
        guard let modelID else {
            return variables
        }
        // Claude Code uses other models for small jobs and for its helpers.
        // The user chose this model, so nothing else should see the conversation or cost money.
        let namesOfOtherModels = [
            "ANTHROPIC_DEFAULT_OPUS_MODEL", "ANTHROPIC_DEFAULT_SONNET_MODEL", "ANTHROPIC_DEFAULT_HAIKU_MODEL",
            "ANTHROPIC_DEFAULT_FABLE_MODEL", "CLAUDE_CODE_SUBAGENT_MODEL"
        ]
        for name in namesOfOtherModels {
            variables[name] = modelID
        }

        // Claude Code can't know these, and would let a conversation get too long for the model.
        let model = limits.model(withID: modelID)
        if let contextTokens = model?.contextTokens {
            variables["CLAUDE_CODE_MAX_CONTEXT_TOKENS"] = String(contextTokens)
            // An answer has to fit next to the conversation.
            let quarterOfContext = contextTokens / 4
            var answerTokens = min(usualAnswerTokens, quarterOfContext)
            if let maxAnswerTokens = model?.maxAnswerTokens {
                answerTokens = min(answerTokens, maxAnswerTokens)
            }
            variables["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = String(answerTokens)
        }
        return variables
    }
}

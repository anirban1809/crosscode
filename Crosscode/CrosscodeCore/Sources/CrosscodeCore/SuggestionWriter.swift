import Foundation

/// Asks a small, fast model what the user may want to do after an answer.
public struct SuggestionWriter: Sendable {
    public static let maxSuggestions = 3
    /// The end of a long conversation is enough to know what comes next.
    private static let maxCharactersToRead = 6_000
    /// A longer suggestion takes more time to read than to type.
    private static let maxSuggestionCharacters = 120

    private let makeAgent: StepEngine.AgentMaker

    public init(makeAgent: @escaping StepEngine.AgentMaker = { try AgentFactory.makeAgent(for: $0) }) {
        self.makeAgent = makeAgent
    }

    /// The list is empty when the model has nothing useful to suggest.
    public func writeSuggestions(
        after items: [ChatItem], agent choice: AgentChoice, variables: [String: String]
    ) async throws -> (suggestions: [String], limits: [UsageLimit]) {
        let conversation = Self.describe(items)
        let turn = AgentTurn(
            prompt: Prompts.suggestions(conversation: conversation, maxCount: Self.maxSuggestions),
            answerSchema: Prompts.suggestionsSchema,
            canEditFiles: false,
            // The model needs no files, so keep it away from the project.
            folder: NSTemporaryDirectory(),
            modelID: choice.modelID,
            sessionID: nil,
            extraEnvironment: variables,
            isQuickQuestion: true
        )
        let reply = try await makeAgent(choice.harness).run(turn, onActivity: { _ in })
        let answer = try JSONDecoder().decode(Prompts.SuggestionsAnswer.self, from: reply.answer)
        return (Self.clean(answer.suggestions), reply.limits)
    }

    /// The messages, and whether the project's check failed after the last one.
    private static func describe(_ items: [ChatItem]) -> String {
        var conversation = items.transcript(maxCharacters: maxCharactersToRead)
        if case .check(let check) = items.latestMessage?.content, !check.passed {
            conversation += "\n\nAfter this, the command \"\(check.command)\" failed."
        }
        return conversation
    }

    /// Small models sometimes add quotes, repeat themselves or write too many, even when told not to.
    static func clean(_ answers: [String]) -> [String] {
        let extraCharacters = CharacterSet(charactersIn: "\"“”.").union(.whitespacesAndNewlines)
        var suggestions: [String] = []
        for answer in answers {
            let suggestion = answer.trimmingCharacters(in: extraCharacters)
            let isUsable = !suggestion.isEmpty && suggestion.count <= maxSuggestionCharacters
            if isUsable && !suggestions.contains(suggestion) {
                suggestions.append(suggestion)
            }
        }
        return Array(suggestions.prefix(maxSuggestions))
    }
}

import Foundation

/// Asks a small, fast model to name a new session.
public struct TitleWriter: Sendable {
    /// The start of a long message is enough to know what it is about.
    private static let maxCharactersToRead = 2_000
    /// Longer titles do not fit in the sidebar.
    private static let maxTitleCharacters = 60

    private let makeAgent: StepEngine.AgentMaker

    public init(makeAgent: @escaping StepEngine.AgentMaker = { try AgentFactory.makeAgent(for: $0) }) {
        self.makeAgent = makeAgent
    }

    /// `context` says which file or code the message is about. It is empty when there is none.
    public func writeTitle(
        for message: String, context: String, agent choice: AgentChoice, variables: [String: String]
    ) async throws -> (title: String, limits: [UsageLimit]) {
        let prompt = Prompts.title(
            message: String(message.prefix(Self.maxCharactersToRead)),
            context: String(context.prefix(Self.maxCharactersToRead)))
        let turn = AgentTurn(
            prompt: prompt,
            answerSchema: Prompts.titleSchema,
            canEditFiles: false,
            // The model needs no files, so keep it away from the project.
            folder: NSTemporaryDirectory(),
            modelID: choice.modelID,
            sessionID: nil,
            extraEnvironment: variables,
            isQuickQuestion: true
        )
        let reply = try await makeAgent(choice.harness).run(turn, onActivity: { _ in })
        let answer = try JSONDecoder().decode(Prompts.TitleAnswer.self, from: reply.answer)
        let title = Self.clean(answer.title)
        if title.isEmpty {
            throw CrosscodeError("The model returned an empty title.")
        }
        return (title, reply.limits)
    }

    /// Small models sometimes add quotes, a full stop or a second line, even when told not to.
    /// Example: "\"Fix the login page.\"" becomes "Fix the login page".
    static func clean(_ answer: String) -> String {
        let trimmedAnswer = answer.trimmingCharacters(in: .whitespacesAndNewlines)
        let firstLine = trimmedAnswer.components(separatedBy: .newlines)[0]
        let extraCharacters = CharacterSet(charactersIn: "\"“”.").union(.whitespaces)
        let title = firstLine.trimmingCharacters(in: extraCharacters)
        return cutAtWord(title, maxCharacters: maxTitleCharacters)
    }

    /// Cuts long text at a space, so that no word is cut in half.
    public static func cutAtWord(_ text: String, maxCharacters: Int) -> String {
        if text.count <= maxCharacters {
            return text
        }
        let start = String(text.prefix(maxCharacters))
        guard let lastSpace = start.lastIndex(of: " ") else {
            return start
        }
        return String(start[..<lastSpace])
    }
}

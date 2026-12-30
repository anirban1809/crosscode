import Foundation

/// Asks an agent to write a skill, or to change one, from what the user says in their own words.
/// The agent only answers with text. Nothing is saved.
public struct SkillWriter: Sendable {
    private let makeAgent: StepEngine.AgentMaker

    public init(makeAgent: @escaping StepEngine.AgentMaker = { try AgentFactory.makeAgent(for: $0) }) {
        self.makeAgent = makeAgent
    }

    /// `projectFolder` is nil for a skill that is for all projects. For the skill of one project,
    /// the agent can read the files in it, so that it uses the right commands and paths.
    public func write(
        _ request: String, current: SkillText, projectFolder: String?, agent choice: AgentChoice,
        variables: [String: String], onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> (text: SkillText, limits: [UsageLimit]) {
        let turn = AgentTurn(
            prompt: Prompts.skill(request: request, current: current, isForOneProject: projectFolder != nil),
            answerSchema: Prompts.skillSchema,
            canEditFiles: false,
            folder: projectFolder ?? NSTemporaryDirectory(),
            modelID: choice.modelID,
            effort: choice.effort,
            sessionID: nil,
            extraEnvironment: variables,
            isQuickQuestion: projectFolder == nil
        )
        let reply = try await makeAgent(choice.harness).run(turn, onActivity: onActivity)
        let answer = try JSONDecoder().decode(Prompts.SkillAnswer.self, from: reply.answer)
        return (try SkillWriter.fill(current, with: answer), reply.limits)
    }

    /// Keeps the other settings that the file already has.
    static func fill(_ current: SkillText, with answer: Prompts.SkillAnswer) throws -> SkillText {
        // Some models repeat the fields at the top of the instructions.
        let instructions = SkillFile.instructions(in: answer.instructions)
        let name = SkillText.cleanName(answer.name)
        let descriptionLines = answer.description.components(separatedBy: .newlines)
        let details = descriptionLines.joined(separator: " ").trimmingCharacters(in: .whitespaces)
        if instructions.isEmpty || name.isEmpty || details.isEmpty {
            throw CrosscodeError("The agent's answer was not complete. Try again, or say more about the skill.")
        }

        var text = current
        // The user may write the name in another way, such as "Release_Notes". That is still the same name.
        if name != SkillText.cleanName(current.name) {
            text.name = String(name.prefix(SkillText.maxNameLength))
        }
        text.details = TitleWriter.cutAtWord(details, maxCharacters: SkillText.maxDetailsLength)
        text.instructions = instructions + "\n"
        return text
    }
}

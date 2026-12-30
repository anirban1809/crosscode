import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct SkillWriterTests {
    private let haiku = AgentChoice(harness: .claudeCode, modelID: "haiku")
    private let goodAnswer = #"{"name":"Release Notes","description":"Writes notes.\nUse it often.","instructions":"Read the commits."}"#

    @Test func writesANewSkillWithoutTheProject() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: goodAnswer)])
        let (text, _) = try await SkillWriter(makeAgent: { _ in agent }).write(
            "help me with releases", current: SkillText(), projectFolder: nil, agent: haiku,
            variables: ["KEY": "value"], onActivity: { _ in })

        #expect(text.name == "release-notes")
        #expect(text.details == "Writes notes. Use it often.")
        #expect(text.instructions == "Read the commits.\n")
        let turn = try #require(agent.turns.first)
        #expect(turn.folder == NSTemporaryDirectory())
        #expect(turn.isQuickQuestion)
        #expect(turn.extraEnvironment == ["KEY": "value"])
        #expect(turn.prompt.contains("help me with releases"))
        #expect(!turn.prompt.contains("the skill so far"))
    }

    @Test func readsTheProjectButCannotChangeIt() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: goodAnswer)])
        _ = try await SkillWriter(makeAgent: { _ in agent }).write(
            "x", current: SkillText(), projectFolder: "/project", agent: haiku, variables: [:], onActivity: { _ in })
        let turn = try #require(agent.turns.first)
        #expect(turn.folder == "/project")
        #expect(!turn.isQuickQuestion)
        #expect(!turn.canEditFiles)
    }

    @Test func changesASkillAndKeepsItsSettings() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: goodAnswer)])
        let current = SkillText("---\nname: notes\ndescription: Old\nallowed-tools: Read\n---\n\nOld steps\n")
        let (text, _) = try await SkillWriter(makeAgent: { _ in agent }).write(
            "shorter", current: current, projectFolder: nil, agent: haiku, variables: [:], onActivity: { _ in })
        #expect(text.wholeFile.contains("allowed-tools: Read"))
        #expect(!text.wholeFile.contains("Old"))
        #expect(try #require(agent.turns.first).prompt.contains("Old steps"))
    }

    @Test func removesFieldsFromTheInstructions() throws {
        let answer = Prompts.SkillAnswer(name: "a", description: "b", instructions: "---\nname: a\n---\n\nDo it")
        #expect(try SkillWriter.fill(SkillText(), with: answer).instructions == "Do it\n")
    }

    @Test func keepsANameThatOnlyLooksDifferent() throws {
        let answer = Prompts.SkillAnswer(name: "my-notes", description: "b", instructions: "c")
        #expect(try SkillWriter.fill(SkillText("---\nname: My_Notes\n---\nx"), with: answer).name == "My_Notes")
    }

    @Test func refusesIncompleteAnswers() {
        for (name, description, instructions) in [("?", "b", "c"), ("a", " ", "c"), ("a", "b", "\n")] {
            let answer = Prompts.SkillAnswer(name: name, description: description, instructions: instructions)
            #expect(throws: CrosscodeError.self) { try SkillWriter.fill(SkillText(), with: answer) }
        }
    }
}

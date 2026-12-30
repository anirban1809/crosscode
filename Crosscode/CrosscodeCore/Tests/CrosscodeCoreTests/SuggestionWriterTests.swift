import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct SuggestionWriterTests {
    private let haiku = AgentChoice(harness: .claudeCode, modelID: "haiku")

    @Test func asksTheSmallModelAboutTheConversation() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"suggestions":["Add a test for the retry"]}"#)])
        let writer = SuggestionWriter(makeAgent: { _ in agent })
        let items = [ChatItem(.user("Why does it retry?")), ChatItem(.agent("Because carriers time out."))]
        let (suggestions, _) = try await writer.writeSuggestions(
            after: items, agent: haiku, variables: ["KEY": "value"])

        #expect(suggestions == ["Add a test for the retry"])
        let turn = try #require(agent.turns.first)
        #expect(turn.modelID == "haiku")
        #expect(turn.isQuickQuestion)
        #expect(!turn.canEditFiles)
        #expect(turn.folder == NSTemporaryDirectory())
        #expect(turn.extraEnvironment == ["KEY": "value"])
        #expect(turn.prompt.contains("Because carriers time out."))
    }

    @Test func mentionsACheckThatFailed() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"suggestions":[]}"#)])
        let writer = SuggestionWriter(makeAgent: { _ in agent })
        let check = CheckResult(command: "go test ./...", passed: false, output: "FAIL", seconds: 1)
        let items = [ChatItem(.agent("I changed the client.")), ChatItem(.check(check))]
        let (suggestions, _) = try await writer.writeSuggestions(after: items, agent: haiku, variables: [:])

        #expect(suggestions.isEmpty)
        let turn = try #require(agent.turns.first)
        #expect(turn.prompt.contains("\"go test ./...\" failed"))
    }

    @Test func sendsOnlyTheEndOfALongConversation() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"suggestions":[]}"#)])
        let writer = SuggestionWriter(makeAgent: { _ in agent })
        let items = [ChatItem(.agent(String(repeating: "x", count: 100_000) + " The end."))]
        _ = try await writer.writeSuggestions(after: items, agent: haiku, variables: [:])
        let turn = try #require(agent.turns.first)
        #expect(turn.prompt.count < 8_000)
        #expect(turn.prompt.contains("The end."))
    }

    @Test func cleansSuggestions() {
        let tooLong = String(repeating: "word ", count: 50)
        let answers = ["\"Add a test.\"", " ", "Add a test", tooLong, "Two", "Three", "Four"]
        #expect(SuggestionWriter.clean(answers) == ["Add a test", "Two", "Three"])
    }
}

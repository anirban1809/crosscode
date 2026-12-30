import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct TitleWriterTests {
    private let haiku = AgentChoice(harness: .claudeCode, modelID: "haiku")

    @Test func asksTheSmallModelWithoutTheProject() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"title":"Fix Safari login loop"}"#)])
        let writer = TitleWriter(makeAgent: { _ in agent })
        let (title, _) = try await writer.writeTitle(
            for: "why does login loop?", context: "The user has login.ts open.", agent: haiku, variables: ["KEY": "value"])

        #expect(title == "Fix Safari login loop")
        let turn = try #require(agent.turns.first)
        #expect(turn.modelID == "haiku")
        #expect(turn.isQuickQuestion)
        #expect(!turn.canEditFiles)
        #expect(turn.folder == NSTemporaryDirectory())
        #expect(turn.extraEnvironment == ["KEY": "value"])
        #expect(turn.prompt.contains("why does login loop?"))
        #expect(turn.prompt.contains("login.ts"))
    }

    @Test func sendsOnlyTheStartOfALongMessage() async throws {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"title":"Read the log"}"#)])
        let writer = TitleWriter(makeAgent: { _ in agent })
        let longMessage = "Read this log. " + String(repeating: "x", count: 100_000)
        _ = try await writer.writeTitle(for: longMessage, context: "", agent: haiku, variables: [:])
        let turn = try #require(agent.turns.first)
        #expect(turn.prompt.count < 4_000)
        #expect(!turn.prompt.contains("<context>"))
    }

    @Test func refusesAnEmptyTitle() async {
        let agent = ScriptedAgent(replies: [.init(answer: #"{"title":" \"\" "}"#)])
        let writer = TitleWriter(makeAgent: { _ in agent })
        await #expect(throws: CrosscodeError.self) {
            _ = try await writer.writeTitle(for: "Hi", context: "", agent: haiku, variables: [:])
        }
    }

    @Test func cleansTitles() {
        #expect(TitleWriter.clean("\"Fix the login page.\"\n") == "Fix the login page")
        #expect(TitleWriter.clean("Fix login\nHere is why") == "Fix login")
        #expect(TitleWriter.cutAtWord("one two three", maxCharacters: 9) == "one two")
        #expect(TitleWriter.cutAtWord("one two", maxCharacters: 9) == "one two")
    }

    @Test func picksTheNewestSmallModel() {
        let oldHaiku = makeModel("claude-haiku-4-5", isOlder: true)
        let opus = makeModel("opus", isOlder: false)
        let newHaiku = makeModel("haiku", isOlder: false)
        let luna = makeModel("gpt-5.6-luna", isOlder: false)

        #expect(HarnessInfo(kind: .claudeCode, status: .ready, models: [oldHaiku, opus, newHaiku]).smallModel == newHaiku)
        #expect(HarnessInfo(kind: .claudeCode, status: .ready, models: [oldHaiku, opus]).smallModel == oldHaiku)
        #expect(HarnessInfo(kind: .claudeCode, status: .ready, models: [opus]).smallModel == nil)
        #expect(HarnessInfo(kind: .codex, status: .ready, models: [luna]).smallModel == luna)
    }

    @Test func quickQuestionsUseNoToolsAndAreNotSaved() {
        var turn = AgentTurn(
            prompt: "", answerSchema: "{}", canEditFiles: false, folder: "/tmp", modelID: "small", sessionID: nil)
        #expect(!ClaudeCodeAgent.arguments(for: turn).contains("--no-session-persistence"))
        #expect(!CodexAgent.arguments(for: turn, schemaFile: "/tmp/s.json").contains("--ephemeral"))

        turn.isQuickQuestion = true
        let claudeArguments = ClaudeCodeAgent.arguments(for: turn)
        #expect(claudeArguments.contains("--no-session-persistence"))
        #expect(claudeArguments.contains("--tools"))
        let codexArguments = CodexAgent.arguments(for: turn, schemaFile: "/tmp/s.json")
        #expect(codexArguments.contains("--ephemeral"))
        // Codex reads the message from standard input only when "-" comes last.
        #expect(codexArguments.last == "-")
    }

    private func makeModel(_ id: String, isOlder: Bool) -> AgentModel {
        return AgentModel(id: id, name: id, shortName: id, details: "", isDefault: false, isOlder: isOlder)
    }
}

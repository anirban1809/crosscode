import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct EffortTests {
    private func makeModel(_ id: String, efforts: [String]) -> AgentModel {
        return AgentModel(
            id: id, name: id, shortName: id, details: "", isDefault: false, isOlder: false,
            effortLevels: efforts.map { EffortLevel($0) })
    }

    @Test func readsTheLevelsOfEachModel() {
        let claude = #"{"response":{"response":{"models":[{"value":"opus","displayName":"Opus","supportedEffortLevels":["low","xhigh"]},{"value":"old","displayName":"Old"}]}}}"#
        let claudeModels = HarnessChecker.readClaudeModels(claude)
        #expect(claudeModels[0].effortLevels.map(\.label) == ["Low", "Extra high"])
        #expect(claudeModels[1].effortLevels.isEmpty)

        let codex = #"{"id":2,"result":{"data":[{"id":"m","supportedReasoningEfforts":[{"reasoningEffort":"low","description":"d"},{"reasoningEffort":"max","description":"d"}]}]}}"#
        #expect(HarnessChecker.readCodexModels(codex)[0].effortLevels.map(\.id) == ["low", "max"])
    }

    @Test func tellsBothAgents() {
        let effort = EffortLevel("high")
        let chat = ChatTurn(message: "x", canEditFiles: true, folder: "/tmp", modelID: nil, effort: effort, sessionID: nil)
        let task = AgentTurn(
            prompt: "x", answerSchema: "{}", canEditFiles: true, folder: "/tmp", modelID: nil, effort: effort, sessionID: nil)
        for arguments in [ClaudeCodeAgent.chatArguments(for: chat), ClaudeCodeAgent.arguments(for: task)] {
            let position = arguments.firstIndex(of: "--effort")
            #expect(position != nil && arguments[position! + 1] == "high")
        }
        for arguments in [CodexAgent.chatArguments(for: chat), CodexAgent.arguments(for: task, schemaFile: "/s")] {
            #expect(arguments.contains("model_reasoning_effort=\"high\""))
        }
    }

    @Test func leavesTheAgentsOwnSettingAlone() {
        let chat = ChatTurn(message: "x", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: nil)
        #expect(!ClaudeCodeAgent.chatArguments(for: chat).contains("--effort"))
        #expect(!CodexAgent.chatArguments(for: chat).joined().contains("model_reasoning_effort"))
    }

    @Test func keepsTheEffortOnlyWhenTheNewModelHasIt() {
        let choice = AgentChoice(harness: .claudeCode, modelID: "a", effort: EffortLevel("max"))
        #expect(choice.switched(to: makeModel("b", efforts: ["low", "max"]), of: .codex).effort == EffortLevel("max"))
        #expect(choice.switched(to: makeModel("c", efforts: ["low"]), of: .codex).effort == nil)
    }

    /// Sessions from before this setting existed must still open.
    @Test func readsAnOlderChoice() throws {
        let saved = Data(#"{"harness":"codex","modelID":"m"}"#.utf8)
        #expect(try JSONDecoder().decode(AgentChoice.self, from: saved) == AgentChoice(harness: .codex, modelID: "m"))
    }
}

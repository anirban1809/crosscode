import Foundation
import Testing
@testable import CrosscodeCore

/// An agent that differs from Antigravity in every way that `ACPConversation` has to handle.
/// The lines are shortened copies of what GitHub Copilot 1.0.49 printed.
@Suite struct ACPTests {
    private struct Rules: ACPRules {
        let agentName = "Test agent"
        let harnessToSignIn: HarnessKind? = nil
        let hasModesForFewerQuestions = false
        let commandField = "command"
        let summaryField = "description"

        func modeID(for mode: PermissionMode) -> String? {
            return mode == .plan ? "plan" : "agent"
        }
    }

    private static let modelSetting = #"{"id":"llm","category":"model"}"#
    private static let modeSetting = #"{"id":"behavior","category":"mode"}"#

    private static func makeProgram(
        abilities: String = #"{"loadSession":true,"sessionCapabilities":{"list":{}}}"#,
        settings: [String] = [modelSetting, modeSetting], linesBeforeSession: [String] = []
    ) -> ACPScript {
        return ACPScript(
            abilities: abilities,
            session: #"{"sessionId":"s1","configOptions":[\#(settings.joined(separator: ","))]}"#,
            linesBeforeSession: linesBeforeSession)
    }

    private func talk(
        to program: ACPScript = makeProgram(), mode: PermissionMode = .manual, folder: String = "/tmp",
        modelID: String? = "small", effort: EffortLevel? = nil, sessionID: String? = nil, imagePaths: [String] = [],
        prompts: [[String]] = [[]], askUser: PermissionHandler? = nil
    ) async throws -> ACPScript.Outcome {
        let turn = ChatTurn(
            message: "Do it", canEditFiles: true, folder: folder, modelID: modelID, effort: effort,
            sessionID: sessionID, imagePaths: imagePaths, permissions: TurnPermissions(mode: mode, askUser: askUser))
        return try await program.talk(turn, mode: mode, rules: Rules(), prompts: prompts)
    }

    private func makeFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    private func startEdit(of path: String) -> String {
        return ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"t1","title":"Creating a file","kind":"edit","status":"pending","rawInput":{"path":"\#(path)"},"locations":[{"path":"\#(path)"}],"content":[{"type":"diff","path":"\#(path)","oldText":"","newText":"hi"}]"#)
    }

    private func question(_ toolCall: String) -> String {
        return #"{"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{\#(toolCall)},"options":[{"optionId":"yes","kind":"allow_once"},{"optionId":"no","kind":"reject_once"}]}}"#
    }

    private let runCommand = #""toolCallId":"t2","title":"List the files","kind":"execute","status":"pending","rawInput":{"command":"ls"}"#

    // MARK: Settings

    @Test func usesTheSettingsThatTheAgentOffers() async throws {
        let outcome = try await talk(effort: EffortLevel("high"))
        let settings = outcome.parameters(of: "session/set_config_option")
        // There is no request for the effort, because this agent has no setting for it.
        #expect(settings.map { $0["configId"] as? String } == ["llm", "behavior"])
        #expect(settings.map { $0["value"] as? String } == ["small", "agent"])
        #expect(!outcome.methods.contains("session/set_mode"))
        #expect(outcome.builder.problem == nil)
    }

    @Test func doesNotUseAnotherModelOrMode() async throws {
        let withoutModels = try await talk(to: Self.makeProgram(settings: [Self.modeSetting]))
        #expect(withoutModels.builder.problem == "it does not let Crosscode choose the model")
        #expect(!withoutModels.methods.contains("session/prompt"))

        let withoutModes = try await talk(to: Self.makeProgram(settings: [Self.modelSetting]))
        #expect(withoutModes.builder.problem == "it does not offer the mode \"Manual\"")
        #expect(!withoutModes.methods.contains("session/prompt"))
    }

    @Test func doesNotSendPicturesThatTheAgentCanNotRead() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let picture = folder.appendingPathComponent("a.png")
        try Data("x".utf8).write(to: picture)
        let outcome = try await talk(imagePaths: [picture.path])
        #expect(outcome.builder.problem == "it can't read pictures")
        #expect(outcome.methods == ["initialize"])
    }

    // MARK: Earlier conversations

    @Test func leavesOutTheMessagesThatTheAgentRepeats() async throws {
        let repeated = [ACPScript.text("Old answer."), startEdit(of: "/tmp/old.txt")]
        let outcome = try await talk(
            to: Self.makeProgram(linesBeforeSession: repeated), sessionID: "s1", prompts: [[ACPScript.text("New.")]])
        #expect(outcome.methods[1] == "session/load")
        #expect(outcome.events == [.textAdded("New."), .textFinished("New.")])
        #expect(outcome.builder.sessionID == "s1")
    }

    @Test func keepsTheIDWhenTheAnswerDoesNotRepeatIt() async throws {
        var program = Self.makeProgram()
        program.session = #"{"configOptions":[\#(Self.modelSetting),\#(Self.modeSetting)]}"#
        let outcome = try await talk(to: program, sessionID: "s1")
        #expect(outcome.parameters(of: "session/prompt").first?["sessionId"] as? String == "s1")
        #expect(outcome.builder.sessionID == "s1")
    }

    @Test func saysWhenItCanNotContinue() async throws {
        let outcome = try await talk(to: Self.makeProgram(abilities: "{}"), sessionID: "s1")
        #expect(outcome.builder.problem == "it can't continue an earlier conversation")
    }

    // MARK: Messages and tools

    @Test func separatesMessagesThatHaveNoID() async throws {
        let outcome = try await talk(prompts: [[
            startEdit(of: "/tmp/a.txt"), ACPScript.text("Info: "), ACPScript.text("a.txt"),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"t1","status":"completed""#),
            ACPScript.text("Done.")
        ]])
        #expect(outcome.events == [
            .toolStarted(ToolUse(id: "t1", kind: .edit, title: "Wrote a.txt, 1 line")),
            .textAdded("Info: "), .textAdded("a.txt"), .textFinished("Info: a.txt"),
            .toolFinished(id: "t1", output: "", failed: false),
            .textAdded("Done."), .textFinished("Done.")
        ])
    }

    @Test func waitsForTheDetailsOfATool() async throws {
        let outcome = try await talk(prompts: [[
            ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"t2","title":"bash","kind":"execute","status":"pending","rawInput":{}"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"t2","status":"in_progress","rawInput":{"command":"ls","description":"List files"}"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"t2","status":"failed""#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"t2","status":"failed""#)
        ]])
        #expect(outcome.events == [
            .toolStarted(ToolUse(id: "t2", kind: .command, title: "List files", details: "ls")),
            .toolFinished(id: "t2", output: "", failed: true)
        ])
    }

    // MARK: Permissions

    @Test func addsWhatTheQuestionLeavesOut() async throws {
        // The question does not say what the new text is, or even that this is an edit.
        let lines = [startEdit(of: "/tmp/a.txt"), question(#""toolCallId":"t1","title":"Create file""#)]
        let outcome = try await talk(prompts: [lines]) { request in
            #expect(request == PermissionRequest(
                id: request.id, kind: .edit, title: "Write a.txt?", note: "/tmp/a.txt", details: "hi"))
            return .allow
        }
        #expect(outcome.decisions == ["yes"])

        let planning = try await talk(mode: .plan, prompts: [lines]) { request in
            #expect(request.kind == .plan)
            return .deny
        }
        #expect(planning.decisions == ["no"])
    }

    @Test func answersWhatTheModeHasDecided() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let edit = startEdit(of: folder.path + "/a.txt")
        let editQuestion = question(#""toolCallId":"t1","title":"Create file""#)

        // Accepts the edit without a question, but still asks about the command.
        let accepted = try await talk(
            mode: .acceptEdits, folder: folder.path, prompts: [[edit, editQuestion, question(runCommand)], []]
        ) { request in
            #expect(request.kind == .command)
            return .deny
        }
        #expect(accepted.decisions == ["yes", "no"])

        let bypassed = try await talk(mode: .bypassPermissions, prompts: [[question(runCommand)]]) { _ in
            Issue.record("The user should not see this.")
            return .deny
        }
        #expect(bypassed.decisions == ["yes"])
    }

    @Test func onlyAcceptsOrdinaryEditsInsideTheFolder() throws {
        let folder = try makeFolder()
        let otherFolder = try makeFolder()
        defer {
            try? FileManager.default.removeItem(at: folder)
            try? FileManager.default.removeItem(at: otherFolder)
        }
        let files = FileManager.default
        try files.createSymbolicLink(at: folder.appendingPathComponent("link"), withDestinationURL: otherFolder)
        try files.createSymbolicLink(
            at: folder.appendingPathComponent("broken"), withDestinationURL: otherFolder.appendingPathComponent("new.txt"))

        func isAccepted(_ path: String, kind: String = "edit", changedPath: String? = nil) -> Bool {
            let toolCall = ACPToolCall(id: "t1", fields: [
                "kind": kind, "locations": [["path": path]],
                "content": [["type": "diff", "path": changedPath ?? path, "newText": "x"]]
            ])
            return toolCall.isEdit(inside: folder.path)
        }
        #expect(isAccepted(folder.path + "/a.txt"))
        #expect(isAccepted(folder.path + "/new/folder/a.txt"))

        #expect(!isAccepted(folder.path + "/a.txt", kind: "delete"))
        #expect(!isAccepted(folder.path + "/a.txt", changedPath: otherFolder.path + "/a.txt"))
        #expect(!isAccepted(otherFolder.path + "/a.txt"))
        #expect(!isAccepted(folder.path + "-other/a.txt"))
        #expect(!isAccepted(folder.path + "/../a.txt"))
        #expect(!isAccepted("a.txt"))
        #expect(!isAccepted(folder.path + "/link/a.txt"))
        #expect(!isAccepted(folder.path + "/broken"))
        #expect(!isAccepted(folder.path + "/.git/hooks/pre-commit"))
        #expect(!ACPToolCall(id: "t1", fields: ["kind": "edit"]).isEdit(inside: folder.path))
    }
}

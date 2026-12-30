import Foundation
import Testing
@testable import CrosscodeCore

/// The lines from the program are shortened copies of what the real one printed.
@Suite struct AntigravityTests {
    // MARK: Models and usage

    @Test func makesOneModelOfAllEffortLevels() {
        let output = """
            Fetching available models...
            gemini-helium-high\tGemini Helium (High)
            gemini-helium-xhigh\tGemini Helium (XHigh)
            gemini-helium-low\tGemini Helium (Low)
            gemini-4-hydrogen-medium\tGemini Hydrogen (Medium)
            custom\tMy model
            """
        let models = HarnessChecker.readAntigravityModels(output)
        #expect(models.map(\.id) == ["gemini-helium", "gemini-4-hydrogen", "custom"])
        #expect(models.map(\.name) == ["Gemini Helium", "Gemini Hydrogen", "My model"])
        #expect(models[0].effortLevels.map(\.id) == ["low", "high", "xhigh"])
        #expect(models[2].effortLevels.isEmpty)
        #expect(models.map(\.isDefault) == [true, false, false])
        #expect(HarnessChecker.readAntigravityModels("Error: Please sign in to view available models.").isEmpty)

        let info = HarnessInfo(kind: .antigravity, status: .ready, models: models)
        #expect(info.smallModel?.id == "gemini-helium")
    }

    @Test func readsHowMuchIsUsed() {
        let line = #"{"command":{"name":"usage","data":{"groups":[{"buckets":[{"window":"weekly","remaining_fraction":0.75,"reset_time":"2027-01-06T09:14:10Z"}]},{"buckets":[{"window":"weekly","remaining_fraction":1},{"window":"unknown","remaining_fraction":0}]}]}}}"#
        let limits = UsageLimit.readAntigravity(line)
        #expect(limits.map(\.name) == ["Weekly"])
        #expect(limits.map(\.usedPercent) == [25])
        #expect(limits[0].resetsAt == Date(timeIntervalSince1970: 1_799_226_850))
        #expect(UsageLimit.readAntigravity("").isEmpty)
    }

    // MARK: Answers in a fixed form

    @Test func asksForAnAnswerInTheSameConversation() {
        var turn = AgentTurn(
            prompt: "x", answerSchema: "{}", canEditFiles: true, folder: "/tmp", modelID: "gemini-helium",
            effort: EffortLevel("high"), sessionID: nil)
        let arguments = AntigravityAgent.answerArguments(for: turn, sessionID: "s1")
        #expect(arguments.suffix(6) == ["--model", "gemini-helium", "--effort", "high", "--conversation", "s1"])

        turn.isQuickQuestion = true
        #expect(AntigravityAgent.answerArguments(for: turn, sessionID: nil).suffix(2) == ["--effort", "low"])
    }

    @Test func readsTheAnswer() throws {
        let builder = ReplyBuilder()
        AntigravityAgent.readAnswer(#"{"event":"step_update","step_update":{"text_delta":"hi"}}"#, into: builder)
        AntigravityAgent.readAnswer(
            #"{"event":"result","result":{"conversation_id":"s1","status":"SUCCESS","response":"hi","structured_output":{"summary":"done"}}}"#,
            into: builder)
        let done = CommandResult(exitCode: 0, output: "", errorOutput: "")
        let reply = try builder.makeReply(agentName: "Antigravity", result: done)
        #expect(reply.sessionID == "s1")
        #expect(String(decoding: reply.answer, as: UTF8.self) == #"{"summary":"done"}"#)

        AntigravityAgent.readAnswer(
            #"{"event":"result","result":{"conversation_id":"","status":"ERROR","error":"invalid model"}}"#, into: builder)
        #expect(builder.problem == "invalid model")
    }

    @Test func planningAStepNeverEditsFiles() {
        let turn = AgentTurn(
            prompt: "x", answerSchema: "{}", canEditFiles: false, folder: "/tmp", modelID: nil, sessionID: nil,
            permissions: TurnPermissions(mode: .bypassPermissions))
        let chatTurn = AntigravityAgent.makeChatTurn(turn)
        #expect(chatTurn.permissionMode(for: .antigravity) == .manual)
        #expect(!chatTurn.canEditFiles)
    }

    // MARK: Conversations

    /// What the real program answered, without the parts that Crosscode does not read.
    private static let program = ACPScript(
        abilities: #"{"loadSession":true,"promptCapabilities":{"image":true},"sessionCapabilities":{"resume":{},"load":{}}}"#,
        session: #"{"sessionId":"s1","modes":{"currentModeId":"default"},"configOptions":[{"id":"model","category":"model"},{"id":"thought_level","category":"thought_level"},{"id":"mode","category":"mode"}]}"#)

    private func talk(
        mode: PermissionMode = .manual, canEditFiles: Bool = true, sessionID: String? = nil,
        prompts: [[String]], askUser: PermissionHandler? = nil
    ) async throws -> ACPScript.Outcome {
        let turn = ChatTurn(
            message: "Do it", canEditFiles: canEditFiles, folder: "/tmp", modelID: "gemini-helium",
            effort: EffortLevel("low"), sessionID: sessionID, permissions: TurnPermissions(mode: mode, askUser: askUser))
        return try await Self.program.talk(
            turn, mode: turn.permissionMode(for: .antigravity), rules: AntigravityRules(), prompts: prompts)
    }

    private func update(_ details: String) -> String { return ACPScript.update(details) }
    private func text(_ text: String, message: String) -> String { return ACPScript.text(text, message: message) }

    private let writeFile = #""toolCallId":"t1","kind":"edit","title":"File a.txt","locations":[{"path":"/x/a.txt"}],"rawInput":{"Path":"/x/a.txt"},"content":[{"type":"diff","path":"/x/a.txt","oldText":"one","newText":"two"}]"#
    private let runCommand = #""toolCallId":"t2","kind":"execute","title":"ls","rawInput":{"CommandLine":"ls","toolSummary":"List files"}"#

    private func question(_ toolCall: String) -> String {
        return #"{"id":"7","method":"session/request_permission","params":{"sessionId":"s1","toolCall":{\#(toolCall)},"options":[{"optionId":"always","kind":"allow_always"},{"optionId":"allow","kind":"allow_once"},{"optionId":"deny","kind":"reject_once"}]}}"#
    }

    @Test func showsMessagesAndTools() async throws {
        let outcome = try await talk(prompts: [[
            text("I will ", message: "m1"), text("look.", message: "m1"),
            update(#""sessionUpdate":"tool_call",\#(runCommand)"#),
            update(#""sessionUpdate":"tool_call_update","toolCallId":"t2","status":"in_progress""#),
            update(#""sessionUpdate":"tool_call_update","toolCallId":"t2","status":"completed","content":[{"type":"content","content":{"type":"text","text":"a.txt"}}]"#),
            #"{"method":"session/update","params":{"sessionId":"helper","update":{"sessionUpdate":"agent_message_chunk","messageId":"h","content":{"text":"hidden"}}}}"#,
            text("  Done.", message: "m2"),
            update(#""sessionUpdate":"usage_update","used":120,"size":1000"#)
        ]])
        #expect(outcome.events == [
            .textAdded("I will "), .textAdded("look."), .textFinished("I will look."),
            .toolStarted(ToolUse(id: "t2", kind: .command, title: "List files", details: "ls")),
            .toolFinished(id: "t2", output: "a.txt", failed: false),
            .textAdded("Done."), .textFinished("Done.")
        ])
        #expect(outcome.isFinished)
        #expect(outcome.builder.sessionID == "s1")
        #expect(outcome.builder.contextUsage == ContextUsage(usedTokens: 120, maxTokens: 1_000))
        #expect(outcome.methods == [
            "initialize", "session/new", "session/set_config_option", "session/set_config_option",
            "session/set_mode", "session/prompt"
        ])
        // The model must come before the effort.
        #expect(outcome.parameters(of: "session/set_config_option").map { $0["value"] as? String } == ["gemini-helium", "low"])
    }

    @Test func continuesAnEarlierConversation() async throws {
        let outcome = try await talk(sessionID: "s1", prompts: [[]])
        #expect(outcome.methods[1] == "session/resume")
        #expect(outcome.parameters(of: "session/resume").first?["sessionId"] as? String == "s1")
    }

    @Test(arguments: [
        (PermissionMode.plan, "plan"), (.manual, "default"), (.acceptEdits, "accept-edits"), (.auto, "auto"),
        (.dontAsk, "default"), (.bypassPermissions, "default")
    ])
    func usesTheMatchingMode(mode: PermissionMode, name: String) async throws {
        let outcome = try await talk(mode: mode, prompts: [[]])
        #expect(outcome.parameters(of: "session/set_mode").map { $0["modeId"] as? String } == [name])
        #expect(AntigravityAgent.serverArguments(for: mode).contains("--dangerously-skip-permissions") == (mode == .bypassPermissions))
    }

    @Test func sendsTheUsersAnswer() async throws {
        let allowed = try await talk(prompts: [[question(runCommand)]]) { request in
            // The program uses the same ids in every conversation, so "7" would not be enough.
            #expect(request.id != "7")
            #expect(request == PermissionRequest(
                id: request.id, kind: .command, title: "Run this command?", note: "List files", details: "ls"))
            return .allow
        }
        // Not "always", because the user only agreed to this one.
        #expect(allowed.decisions == ["allow"])
        #expect(allowed.parameters(of: "session/prompt").count == 1)

        // The program stops after a refusal, so Crosscode asks it to go on.
        let denied = try await talk(prompts: [[question(writeFile)], [text("Fine.", message: "m1")]]) { request in
            #expect(request == PermissionRequest(
                id: request.id, kind: .edit, title: "Edit a.txt?", note: "/x/a.txt", details: "- one\n+ two"))
            return .deny
        }
        #expect(denied.decisions == ["deny"])
        #expect(denied.parameters(of: "session/prompt").count == 2)
        #expect(denied.events.last == .textFinished("Fine."))
    }

    @Test func doesNotContinueForever() async throws {
        let refused = [question(runCommand)]
        let outcome = try await talk(prompts: [refused, refused, refused, refused])
        #expect(outcome.decisions == ["deny", "deny", "deny", "deny"])
        #expect(outcome.isFinished)
    }

    @Test(arguments: [(PermissionMode.manual, false), (.dontAsk, true)])
    func refusesEditsWithoutAsking(mode: PermissionMode, canEditFiles: Bool) async throws {
        let outcome = try await talk(mode: mode, canEditFiles: canEditFiles, prompts: [[question(writeFile)], []]) { _ in
            Issue.record("The user should not see this.")
            return .allow
        }
        #expect(outcome.decisions == ["deny"])
    }

    @Test(arguments: [PermissionAnswer.allow, .deny])
    func asksBeforeItStartsWithAPlan(answer: PermissionAnswer) async throws {
        let plan = update(#""sessionUpdate":"tool_call","toolCallId":"p","kind":"edit","title":"plan.md","rawInput":{"Content":"Do it.","ArtifactMetadata":{"RequestFeedback":false,"UserFacing":true}}"#)
        let prompts = answer == .allow ? [[plan], [text("Done.", message: "m1")]] : [[plan]]
        let outcome = try await talk(mode: .plan, prompts: prompts) { request in
            #expect(request.kind == .plan)
            return answer
        }
        #expect(outcome.events.first == .textFinished("Do it."))
        let modes = outcome.parameters(of: "session/set_mode").map { $0["modeId"] as? String }
        #expect(modes == (answer == .allow ? ["plan", "accept-edits"] : ["plan"]))
        #expect(outcome.isFinished)
    }

    /// Sometimes the agent starts with the work without waiting for an answer to its plan.
    @Test func asksWhenTheAgentStartsTooEarly() async throws {
        let prompts = [[text("I will edit a.txt.", message: "m1"), question(writeFile)], [text("Done.", message: "m2")]]
        let outcome = try await talk(mode: .plan, prompts: prompts) { request in
            #expect(request.kind == .plan)
            return .allow
        }
        #expect(outcome.decisions == ["deny"])
        #expect(outcome.parameters(of: "session/set_mode").last?["modeId"] as? String == "accept-edits")
        #expect(outcome.events.last == .textFinished("Done."))
    }

    @Test func explainsWhyItStopped() throws {
        let builder = ReplyBuilder()
        let turn = ChatTurn(message: "x", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: "gone")
        let conversation = try ACPConversation(
            turn: turn, mode: .manual, rules: AntigravityRules(), builder: builder, onEvent: { _ in })
        #expect(conversation.firstLine.contains("initialize"))
        conversation.read(#"{"id":1,"error":{"code":-32603,"message":"Failed to read session gone"}}"#)
        #expect(builder.problem == "Failed to read session gone")
        #expect(conversation.isFinished)
    }

    @Test func showsQuestionsItDoesNotKnow() {
        let toolCall = ACPToolCall(
            id: "t1", fields: ["kind": "fetch", "title": "Open page", "rawInput": ["Url": "https://example.com"]])
        let request = ACPConversation.makeQuestion(about: toolCall, id: "1", rules: AntigravityRules())
        #expect(request.title == "Open page?")
        #expect(request.details.contains("https://example.com"))
    }
}

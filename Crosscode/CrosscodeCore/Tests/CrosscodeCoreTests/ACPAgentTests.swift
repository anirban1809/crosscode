import Foundation
import Testing
@testable import CrosscodeCore

/// Tests for OpenCode, Grok Build, Muse Code and Kiro. The lines from the programs are shortened copies of what
/// OpenCode 2.7.0, Grok Build 1.0.122, Muse Code 1.5.5 and Kiro 3.14.0 printed.
@Suite struct ACPAgentTests {
    private static let canResume = #"{"loadSession":true,"sessionCapabilities":{"resume":{}}}"#

    private func makeTurn(
        _ mode: PermissionMode, canEditFiles: Bool = true, folder: String = "/tmp", modelID: String? = nil,
        effort: EffortLevel? = nil, askUser: PermissionHandler? = nil
    ) -> ChatTurn {
        return ChatTurn(
            message: "Do it", canEditFiles: canEditFiles, folder: folder, modelID: modelID, effort: effort,
            sessionID: nil, permissions: TurnPermissions(mode: mode, askUser: askUser))
    }

    private func makeFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    /// What Crosscode asked the user. The questions arrive on a background thread, so a lock protects them.
    private final class AskedQuestions: @unchecked Sendable {
        private let lock = NSLock()
        private var questions: [PermissionRequest] = []
        func add(_ question: PermissionRequest) { lock.withLock { questions.append(question) } }
        var all: [PermissionRequest] { return lock.withLock { questions } }
    }

    private func messages(in outcome: ACPScript.Outcome) -> [String] {
        return outcome.parameters(of: "session/prompt").map { parameters in
            let parts = parameters["prompt"] as? [[String: Any]] ?? []
            return parts.compactMap { $0["text"] as? String }.joined()
        }
    }

    // MARK: Answers in a fixed form

    private let schema = #"{"type":"object","properties":{"title":{"type":"string"}},"required":["title"]}"#

    @Test(arguments: [
        #"{"title":"Fix it"}"#,
        "Here it is:\n```json\n{\"title\":\"Fix it\"}\n```\nDone.",
        #" {"title":"Fix it","more":{"a":1}} "#
    ])
    func findsTheAnswer(message: String) throws {
        let data = try #require(ACPAgent.findAnswer(in: [#"{"title":"Old"}"#, message], schema: schema))
        #expect(readJSONObject(String(decoding: data, as: UTF8.self))?["title"] as? String == "Fix it")
    }

    @Test(arguments: ["", "Fix it", #"{"name":"Fix it"}"#, #"{"title":"#, "} {"])
    func doesNotGuessAnAnswer(message: String) {
        #expect(ACPAgent.findAnswer(in: [message], schema: schema) == nil)
    }

    @Test func plansStepsWithoutChangingFiles() {
        let turn = AgentTurn(
            prompt: "x", answerSchema: schema, canEditFiles: false, folder: "/tmp", modelID: nil, sessionID: nil,
            permissions: TurnPermissions(mode: .bypassPermissions))
        let workTurn = ACPAgent(program: MuseRules()).makeWorkTurn(turn)
        #expect(!workTurn.canEditFiles)
        #expect(workTurn.permissions.mode == .manual)
        #expect(MuseRules().arguments(for: workTurn, mode: .manual).contains("--disable-write"))
    }

    // MARK: OpenCode

    private struct OpenCodeSettings: Decodable {
        struct Rule: Decodable, Equatable {
            var action: String
            var resource: String
            var effect: String
        }
        struct Agent: Decodable {
            var permissions: [Rule]
        }
        var permissions: [Rule]
        var agents: [String: Agent]

        /// The last rule that fits counts.
        func effect(of action: String, on resource: String = "x", agent: String) -> String? {
            let rules = agents[agent]?.permissions ?? []
            let fittingRules = rules.filter { rule in
                let fitsAction = rule.action == "*" || rule.action == action
                let fitsResource = rule.resource == "*" || rule.resource == resource
                return fitsAction && fitsResource
            }
            return fittingRules.last?.effect
        }
    }

    private func readOpenCodeSettings(for mode: PermissionMode) throws -> OpenCodeSettings {
        let text = try #require(OpenCodeRules().environment(for: mode)["OPENCODE_CONFIG_CONTENT"])
        return try JSONDecoder().decode(OpenCodeSettings.self, from: Data(text.utf8))
    }

    /// OpenCode allows everything by default, and a project can have rules for single agents.
    @Test(arguments: PermissionMode.allCases)
    func openCodeHasToAsk(mode: PermissionMode) throws {
        let settings = try readOpenCodeSettings(for: mode)
        #expect(settings.permissions.first == .init(action: "*", resource: "*", effect: "ask"))
        for agent in ["build", "plan", "general", "explore"] {
            #expect(settings.effect(of: "shell", agent: agent) == "ask")
            #expect(settings.effect(of: "a tool of the future", agent: agent) == "ask")
            #expect(settings.effect(of: "read", agent: agent) == "allow")
            #expect(settings.effect(of: "read", on: "*.env", agent: agent) == "ask")
            #expect(settings.effect(of: "question", agent: agent) == "deny")
            #expect(settings.effect(of: "edit", agent: agent) == (mode == .plan ? "deny" : "ask"))
        }
    }

    @Test func readsOpenCodeModels() {
        let models = HarnessChecker.readOpenCodeModels("opencode/big-pickle\nopenrouter/meta/llama\nNo models here\n")
        #expect(models.map(\.id) == ["opencode/big-pickle", "openrouter/meta/llama"])
        #expect(models.map(\.name) == ["big-pickle", "meta/llama"])
        #expect(models.map(\.isDefault) == [true, false])
        // Another model could cost money.
        let info = HarnessInfo(kind: .openCode, status: .ready, models: models)
        let choice = AgentChoice(harness: .openCode, modelID: "openrouter/meta/llama")
        #expect(info.smallModel(for: choice)?.id == "openrouter/meta/llama")
    }

    private func openCodeQuestion(about file: String) -> [String] {
        let start = #""sessionUpdate":"tool_call","toolCallId":"c1","name":"write","title":"write","kind":"edit","status":"pending","locations":[],"rawInput":{}"#
        let question = #"{"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c1","title":"\#(file)","kind":"edit","status":"pending","locations":[{"path":"\#(file)"}],"rawInput":{"path":"\#(file)","content":"hi"},"content":[{"type":"diff","path":"\#(file)","oldText":null,"newText":"hi"}]},"options":[{"optionId":"once","kind":"allow_once"},{"optionId":"always","kind":"allow_always"},{"optionId":"reject","kind":"reject_once"}]}}"#
        return [ACPScript.update(start), question]
    }

    private static let openCodeSession = #"{"sessionId":"s1","modes":{"currentModeId":"build"},"configOptions":[{"id":"model","category":"model"},{"id":"effort","category":"thought_level","options":[{"value":"low"},{"value":"default"}]},{"id":"mode","category":"mode"}]}"#

    @Test func openCodeEditsFreelyInItsFolder() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        let prompt = openCodeQuestion(about: folder.path + "/b.txt") + openCodeQuestion(about: "/etc/hosts")
        let outcome = try await program.talk(
            makeTurn(.acceptEdits, folder: folder.path, modelID: "opencode/big-pickle"), mode: .acceptEdits,
            rules: OpenCodeRules(), prompts: [prompt, []])
        // Nobody can answer the second question, so it is refused.
        #expect(outcome.decisions == ["once", "reject"])
        #expect(outcome.parameters(of: "session/set_mode").first?["modeId"] as? String == "build")
        #expect(outcome.isFinished)
    }

    /// OpenCode and Grok end their turn when something is refused. That is not a failure.
    @Test func goesOnAfterARefusal() async throws {
        var program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        program.stopReasons = ["cancelled"]
        let outcome = try await program.talk(
            makeTurn(.manual) , mode: .manual, rules: OpenCodeRules(),
            prompts: [openCodeQuestion(about: "/tmp/b.txt"), [ACPScript.text("I left it out.")]])
        #expect(outcome.decisions == ["reject"])
        #expect(outcome.isFinished)
        #expect(messages(in: outcome).count == 2)
        #expect(outcome.events.last == .textFinished("I left it out."))
    }

    @Test func reportsATurnThatStoppedForAnotherReason() async throws {
        var program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        program.stopReasons = ["cancelled"]
        let outcome = try await program.talk(
            makeTurn(.manual), mode: .manual, rules: OpenCodeRules(), prompts: [[]])
        #expect(outcome.builder.problem?.contains("cancelled") == true)
    }

    /// Small jobs ask for little effort, but not every model has that level.
    @Test(arguments: [("low", true), ("high", false)])
    func leavesOutAnEffortThatTheModelDoesNotHave(effort: String, isSent: Bool) async throws {
        let program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        let outcome = try await program.talk(
            makeTurn(.manual, effort: EffortLevel(effort)), mode: .manual, rules: OpenCodeRules(), prompts: [[]])
        #expect(outcome.methods.contains("session/set_config_option") == isSent)
    }

    // MARK: Grok Build

    @Test func readsGrokModels() {
        let line = #"{"id":1,"result":{"_meta":{"modelState":{"currentModelId":"grok-4.6","availableModels":[{"modelId":"grok-4.5","name":"Grok 4.5"},{"modelId":"grok-4.6","name":"Grok 4.6","description":"Latest","_meta":{"reasoningEfforts":[{"id":"xhigh"},{"id":"high"},{"id":"low"}]}}]}}}}"#
        let models = HarnessChecker.readGrokModels(line)
        #expect(models.map(\.name) == ["Grok 4.5", "Grok 4.6"])
        #expect(models.map(\.isDefault) == [false, true])
        #expect(models[1].effortLevels.map(\.id) == ["low", "high", "xhigh"])
        #expect(HarnessChecker.readGrokModels("{}").isEmpty)
    }

    @Test(arguments: PermissionMode.allCases)
    func grokNeverUsesTheModeInItsOwnSettings(mode: PermissionMode) {
        let arguments = GrokRules().arguments(for: makeTurn(mode), mode: mode)
        let expected: [PermissionMode: String] = [.plan: "plan", .auto: "auto"]
        #expect(Array(arguments.prefix(3)) == ["--permission-mode", expected[mode] ?? "default", "agent"])
        #expect(!arguments.contains("--always-approve"))
    }

    @Test func grokUsesTheSavedSignIn() async throws {
        var program = ACPScript(abilities: Self.canResume, session: #"{"sessionId":"s1"}"#)
        program.signInMethods = ["grok.com", "xai.api_key", "cached_token"]
        let outcome = try await program.talk(makeTurn(.manual), mode: .manual, rules: GrokRules(), prompts: [[]])
        #expect(outcome.parameters(of: "authenticate").first?["methodId"] as? String == "cached_token")
        #expect(Array(outcome.methods.prefix(3)) == ["initialize", "authenticate", "session/new"])

        // This one would open a page in the browser in the middle of a message.
        program.signInMethods = ["grok.com"]
        let signedOut = try await program.talk(makeTurn(.manual), mode: .manual, rules: GrokRules(), prompts: [[]])
        #expect(!signedOut.methods.contains("authenticate"))
    }

    private let grokPlan = [
        ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","title":"exit_plan_mode","rawInput":{}"#),
        ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","kind":"other","title":"Plan: Exit","rawInput":{"variant":"ExitPlanMode"}"#),
        #"{"id":0,"method":"_x.ai/exit_plan_mode","params":{"sessionId":"s1","toolCallId":"c1","planContent":"1. Add it."}}"#,
        ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","status":"failed""#)
    ]

    @Test func grokStartsAfterTheUserAgreesToThePlan() async throws {
        var program = ACPScript(abilities: Self.canResume, session: #"{"sessionId":"s1"}"#)
        program.stopReasons = ["cancelled"]
        let turn = makeTurn(.plan) { request in
            #expect(request.kind == .plan)
            return .allow
        }
        let outcome = try await program.talk(
            turn, mode: .plan, rules: GrokRules(), prompts: [grokPlan, [ACPScript.text("Added.")]])
        #expect(outcome.events.filter { $0 != .textAdded("Added.") } == [.textFinished("1. Add it."), .textFinished("Added.")])
        #expect(outcome.parameters(of: "session/set_mode").map { $0["modeId"] as? String } == ["plan", "default"])
        #expect(outcome.isFinished)
    }

    @Test func grokStopsWhenTheUserRejectsThePlan() async throws {
        var program = ACPScript(abilities: Self.canResume, session: #"{"sessionId":"s1"}"#)
        program.stopReasons = ["cancelled"]
        let outcome = try await program.talk(
            makeTurn(.plan) { _ in .deny }, mode: .plan, rules: GrokRules(), prompts: [grokPlan])
        #expect(messages(in: outcome).count == 1)
        #expect(outcome.isFinished)
    }

    /// Grok first says only the name of the tool, and what kind it is in the next line.
    @Test func showsGrokToolsOnceTheirKindIsKnown() async throws {
        let program = ACPScript(abilities: Self.canResume, session: #"{"sessionId":"s1"}"#)
        let outcome = try await program.talk(makeTurn(.manual), mode: .manual, rules: GrokRules(), prompts: [[
            ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","title":"write","rawInput":{"file_path":"/tmp/b.txt"}"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","kind":"edit","title":"Write","locations":[{"path":"/tmp/b.txt"}]"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","status":"completed""#)
        ]])
        #expect(outcome.events.first == .toolStarted(ToolUse(id: "c1", kind: .edit, title: "Edited b.txt")))
        #expect(outcome.events.count == 2)
    }

    /// Some agents only send the changed text when they are done.
    @Test func saysWhatAnEditDidOnceThatIsKnown() async throws {
        let program = ACPScript(abilities: Self.canResume, session: #"{"sessionId":"s1"}"#)
        let outcome = try await program.talk(makeTurn(.manual), mode: .manual, rules: GrokRules(), prompts: [[
            ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","kind":"edit","title":"Edit","locations":[{"path":"/tmp/b.js"}]"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","status":"completed","content":[{"type":"diff","path":"/tmp/b.js","oldText":"const limit = 20\n","newText":"const limit = 50\n"}]"#)
        ]])
        #expect(outcome.events == [
            .toolStarted(ToolUse(id: "c1", kind: .edit, title: "Edited b.js")),
            .toolFinished(id: "c1", output: "", failed: false, newTitle: "Changed b.js: const limit = 50")
        ])
    }

    @Test func showsTheCommandOfOpenCode() async throws {
        let program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        let outcome = try await program.talk(makeTurn(.manual), mode: .manual, rules: OpenCodeRules(), prompts: [[
            ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","title":"shell","kind":"execute","status":"pending","rawInput":{"cwd":"/tmp"}"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","status":"in_progress","kind":"execute","title":"ls","rawInput":{"command":"ls","cwd":"/tmp"}"#)
        ]])
        #expect(outcome.events == [.toolStarted(ToolUse(id: "c1", kind: .command, title: "Listed the files", details: "ls"))])
    }

    // MARK: Muse Code

    @Test func leavesTheCommandOutOfTheOutput() {
        let command = ["type": "content", "content": ["type": "text", "text": "```\nls\n```"]] as [String: Any]
        let output = ["type": "content", "content": ["type": "text", "text": "```\na.txt\n```"]] as [String: Any]
        let toolCall = ACPToolCall(id: "c1", fields: ["rawInput": ["command": "ls"], "content": [command, output]])
        #expect(toolCall.output == "```\na.txt\n```")
    }

    @Test func readsMuseModels() {
        let models = HarnessChecker.readMuseModels("muse-spark-1.3\nmuse-ember\n\nerror: missing meta credentials\n")
        #expect(models.map(\.id) == ["muse-spark-1.3", "muse-ember"])
        #expect(models.map(\.isDefault) == [true, false])
    }

    /// Muse Code edits files without asking in all of its modes, so only this option keeps it from editing.
    @Test(arguments: PermissionMode.allCases)
    func museOnlyWritesWhenTheModeAllowsIt(mode: PermissionMode) {
        let asking = makeTurn(mode, canEditFiles: false)
        let askingMode = asking.permissionMode(for: .museCode)
        #expect(MuseRules().arguments(for: asking, mode: askingMode).contains("--disable-write"))

        let editing = makeTurn(mode)
        let editingMode = editing.permissionMode(for: .museCode)
        let arguments = MuseRules().arguments(for: editing, mode: editingMode)
        let mayWrite = [.acceptEdits, .auto, .bypassPermissions].contains(mode)
        #expect(arguments.contains("--disable-write") == !mayWrite)
        #expect(arguments.contains("--disable-sandbox") == (mode == .bypassPermissions))
    }

    @Test(arguments: PermissionMode.allCases)
    func theUserAnswersTheQuestionsOfMuse(mode: PermissionMode) {
        let isReviewerOff = MuseRules().environment(for: mode)["MUSE_DISABLE_APPROVAL_JUDGE"] == "1"
        #expect(isReviewerOff == (mode != .auto))
    }

    @Test func museIsToldToPlan() async throws {
        let program = ACPScript(
            abilities: Self.canResume, session: #"{"sessionId":"s1","modes":{"currentModeId":"onRequest"}}"#)
        let outcome = try await program.talk(makeTurn(.plan), mode: .plan, rules: MuseRules(), prompts: [[]])
        #expect(messages(in: outcome).first?.hasPrefix("Only write a plan") == true)
        #expect(outcome.parameters(of: "session/set_mode").first?["modeId"] as? String == "promptUnmatched")
    }

    // MARK: Kiro

    private static let kiroSession = #"{"sessionId":"s1","modes":{"currentModeId":"vibe"},"configOptions":[{"id":"mode","category":"mode"},{"id":"model","category":"model","options":[{"value":"auto","_meta":{}}]},{"id":"autopilot","currentValue":"on"}]}"#

    private func kiroSettings(in outcome: ACPScript.Outcome) -> [String] {
        return outcome.parameters(of: "session/set_config_option").compactMap { $0["value"] as? String }
    }

    /// Kiro first says what it will do, and then asks with only the name of the tool.
    private func kiroQuestion(about tool: String, input: String, file: String, id: Int = 0) -> [String] {
        let start = #""sessionUpdate":"tool_call","toolCallId":"c\#(id)","title":"\#(tool)","kind":"edit","status":"in_progress","rawInput":{"path":"\#(file)",\#(input)},"locations":[{"path":"\#(file)"}]"#
        let emptyChange = #""sessionUpdate":"tool_call_update","toolCallId":"c\#(id)","status":"pending","content":[{"type":"diff","path":"","newText":"","oldText":""}]"#
        let question = #"{"id":\#(id),"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c\#(id)","status":"pending","title":"\#(tool)"},"options":[{"optionId":"accept","kind":"allow_once"},{"optionId":"always-accept","kind":"allow_always"},{"optionId":"reject","kind":"reject_once"},{"optionId":"always-reject","kind":"reject_always"}],"_meta":{"kiro":{"askKind":"tool_call_approval"}}}}"#
        return [ACPScript.update(start), ACPScript.update(emptyChange), question]
    }

    @Test func readsKiroModels() {
        let output = #"{"models":[{"model_name":"auto","description":"Chosen by task","model_id":"auto","rate_multiplier":1.0},{"model_name":"claude-opus-4.8","model_id":"claude-opus-4.8","rate_multiplier":2.2,"additional_fields":{"properties":{"output_config":{"properties":{"effort":{"enum":["max","low"]}}}}}}],"default_model":"auto"}"#
        let models = HarnessChecker.readKiroModels(output)
        #expect(models.map(\.id) == ["auto", "claude-opus-4.8"])
        #expect(models.map(\.isDefault) == [true, false])
        #expect(models[0].details == "Chosen by task \u{00B7} 1x credits")
        #expect(models[1].details == "2.2x credits")
        #expect(models[0].effortLevels.isEmpty)
        #expect(models[1].effortLevels.map(\.id) == ["low", "max"])
        #expect(HarnessChecker.readKiroModels("Not logged in.").isEmpty)
    }

    @Test func kiroEditsFreelyInItsFolder() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let program = ACPScript(abilities: #"{"loadSession":true}"#, session: Self.kiroSession)
        let input = #""text":"hi""#
        let prompt = kiroQuestion(about: "Write File", input: input, file: folder.path + "/b.txt")
            + kiroQuestion(about: "Write File", input: input, file: "/etc/hosts", id: 1)
        let outcome = try await program.talk(
            makeTurn(.acceptEdits, folder: folder.path), mode: .acceptEdits, rules: KiroRules(), prompts: [prompt, []])
        // Nobody can answer the second question, so it is refused.
        #expect(outcome.decisions == ["accept", "reject"])
        #expect(outcome.parameters(of: "session/set_mode").first?["modeId"] as? String == "vibe")
        #expect(kiroSettings(in: outcome) == ["on"])
        #expect(outcome.isFinished)
    }

    @Test func showsWhatKiroWantsToChange() async throws {
        let asked = AskedQuestions()
        let turn = makeTurn(.manual) { request in
            asked.add(request)
            return .deny
        }
        let program = ACPScript(abilities: "{}", session: Self.kiroSession)
        let prompt = kiroQuestion(about: "Write File", input: #""text":"hi""#, file: "/tmp/b.txt")
            + kiroQuestion(about: "Replace in File", input: #""oldStr":"a","newStr":"b""#, file: "/tmp/c.txt", id: 1)
            + kiroQuestion(about: "Replace in File", input: #""oldStr":"a","newStr":"b","replace_all":true"#, file: "/tmp/d.txt", id: 2)
        let outcome = try await program.talk(turn, mode: .manual, rules: KiroRules(), prompts: [prompt, []])
        #expect(asked.all.map(\.title) == ["Write b.txt?", "Edit c.txt?", "Replace in File?"])
        #expect(asked.all.map(\.details).prefix(2) == ["hi", "- a\n+ b"])
        #expect(asked.all.last?.details.contains("replace_all") == true)
        #expect(outcome.decisions == ["reject", "reject", "reject"])
    }

    /// A rule that the user saved in Kiro can allow all edits. Kiro then only asks about the result.
    @Test(arguments: [false, true])
    func kiroNeverEditsWhenItMayOnlyRead(isPlanning: Bool) async throws {
        var program = ACPScript(abilities: "{}", session: Self.kiroSession)
        program.stopReasons = ["cancelled"]
        let mode: PermissionMode = isPlanning ? .plan : .manual
        let turn = makeTurn(mode, canEditFiles: isPlanning) { request in
            // The only thing to ask is whether to start after planning.
            #expect(request.kind == .plan)
            return .deny
        }
        let question = #"{"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"turn_approval_1","status":"pending","title":"Review changes"},"options":[{"optionId":"accept","kind":"allow_once"},{"optionId":"reject","kind":"reject_once"}],"_meta":{"kiro":{"type":"turn_approval"}}}}"#
        // After planning, the user refuses to start. Otherwise, Crosscode asks Kiro to go on without the change.
        let prompts = isPlanning ? [[question]] : [[question], []]
        let outcome = try await program.talk(turn, mode: mode, rules: KiroRules(), prompts: prompts)
        #expect(outcome.decisions == ["reject"])
        #expect(kiroSettings(in: outcome) == ["off"])
    }

    private static let kiroPlan = ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","title":"Switch to Execution","kind":"other","status":"in_progress","rawInput":{"plan":"1. Add it."}"#)

    /// Kiro does not wait for the user after its plan, so Crosscode has to stop it.
    @Test func kiroWaitsUntilTheUserAgreesToThePlan() async throws {
        var program = ACPScript(abilities: "{}", session: Self.kiroSession)
        program.stopReasons = ["cancelled"]
        program.lineThatWaits = Self.kiroPlan
        let turn = makeTurn(.plan) { request in
            #expect(request.kind == .plan)
            return .allow
        }
        let outcome = try await program.talk(
            turn, mode: .plan, rules: KiroRules(), prompts: [[Self.kiroPlan], [ACPScript.text("Added.")]])
        #expect(outcome.events == [.textFinished("1. Add it."), .textAdded("Added."), .textFinished("Added.")])
        #expect(outcome.parameters(of: "session/cancel").count == 1)
        #expect(outcome.parameters(of: "session/set_mode").map { $0["modeId"] as? String } == ["plan", "vibe"])
        #expect(kiroSettings(in: outcome) == ["off", "on"])
        #expect(outcome.isFinished)
    }

    /// Kiro asks this when it is stuck. "Allow" and "Deny" are no answers to it.
    @Test func doesNotShowQuestionsThatNobodyCanRefuse() async throws {
        let question = #"{"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c1","title":"What would you like me to do?","status":"pending"},"options":[{"optionId":"cancel","kind":"allow_once"},{"optionId":"keep-iterating","kind":"allow_once"}]}}"#
        let asked = AskedQuestions()
        let turn = makeTurn(.manual) { request in
            asked.add(request)
            return .allow
        }
        let program = ACPScript(abilities: "{}", session: Self.kiroSession)
        let outcome = try await program.talk(turn, mode: .manual, rules: KiroRules(), prompts: [[question], []])
        #expect(asked.all.isEmpty)
        #expect(outcome.decisions.isEmpty)
        #expect(outcome.isFinished)
    }

    /// Without a sign-in, Kiro says that it can't continue conversations. That is not the real problem.
    @Test func kiroAsksToSignInFirst() async throws {
        var program = ACPScript(abilities: #"{"loadSession":false}"#, session: "{}")
        program.signInMethods = ["kiro-login"]
        var turn = makeTurn(.manual)
        turn.sessionID = "s1"
        let outcome = try await program.talk(turn, mode: .manual, rules: KiroRules(), prompts: [])
        #expect(outcome.builder.harnessToSignIn == .kiro)
        #expect(outcome.builder.problem == "nobody is signed in")
        #expect(outcome.methods == ["initialize"])
    }

    /// Kiro can open a conversation before its models are loaded. The settings then arrive just before or after that.
    @Test(arguments: [false, true])
    func waitsForTheModelsOfKiro(arriveFirst: Bool) async throws {
        // A conversation that goes on starts with only the model that it used before.
        let session = #"{"sessionId":"s1","modes":{},"configOptions":[{"id":"model","category":"model","options":[{"value":"old"}]}]}"#
        let models = ACPScript.update(#""sessionUpdate":"config_option_update","configOptions":[{"id":"model","category":"model","options":[{"value":"m1","_meta":{}}]},{"id":"effortLevel","category":"thought_level","options":[{"value":"high"}]}]"#)
        var program = ACPScript(abilities: "{}", session: session)
        if arriveFirst {
            program.linesBeforeSession = [models]
        } else {
            program.linesAfterSession = [models]
        }
        var turn = makeTurn(.manual)
        turn.modelID = "m1"
        turn.effort = EffortLevel("high")
        let outcome = try await program.talk(turn, mode: .manual, rules: KiroRules(), prompts: [[ACPScript.text("Hi.")]])
        #expect(kiroSettings(in: outcome) == ["m1", "high"])
        #expect(outcome.isFinished)
    }

    @Test func saysThatKiroCouldNotLoadItsModels() async throws {
        var turn = makeTurn(.manual)
        turn.modelID = "m1"
        var rules = KiroRules()
        rules.secondsToWaitForModels = 0.1
        let program = ACPScript(abilities: "{}", session: #"{"sessionId":"s1","modes":{},"configOptions":[]}"#)
        let outcome = try await program.talk(turn, mode: .manual, rules: rules, prompts: [])
        #expect(outcome.builder.problem?.contains("could not load its models") == true)
        #expect(outcome.methods == ["initialize", "session/new"])
    }

    @Test func explainsHowToUseAnotherKiroAccount() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let program = folder.appendingPathComponent("kiro-cli")
        try "#!/bin/sh\necho 'error: Already logged in, please logout with kiro-cli logout first'\nexit 1\n"
            .write(to: program, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: program.path)
        let error = await #expect(throws: CrosscodeError.self) {
            try await AgentLogin(.kiro).run(program: program.path, variables: [:], onEvent: { _ in })
        }
        #expect(error?.message.contains("kiro-cli logout") == true)
        #expect(error?.message.contains("sign in here again") == true)
    }

    // MARK: Modes, sign-in and skills

    @Test func saysWhichModesDoNotWork() {
        #expect(!PermissionMode.manual.isAvailable(for: .museCode, in: .edit))
        #expect(PermissionMode.manual.isAvailable(for: .museCode, in: .ask))
        #expect(PermissionMode.manual.adjusted(for: .museCode, in: .edit) == .dontAsk)
        #expect(PermissionMode.manual.adjusted(for: .museCode, in: .steps) == .acceptEdits)
        #expect(PermissionMode.auto.adjusted(for: .openCode, in: .edit) == .acceptEdits)
        #expect(PermissionMode.auto.adjusted(for: .kiro, in: .edit) == .acceptEdits)
        for mode in PermissionMode.allCases {
            #expect(mode.isAvailable(for: .grokBuild, in: .edit))
            #expect(mode.isAvailable(for: .kiro, in: .edit) == (mode != .auto))
        }
    }

    @Test func showsTheCodeToCompare() throws {
        let grokPage = try #require(URL(string: "https://accounts.x.ai/oauth2/device?user_code=ABCD-1234"))
        let musePage = try #require(URL(string: "https://auth.meta.com/oauth/device/?code=EFGH-5678"))
        #expect(AgentLogin.read("  \(grokPage.absoluteString)") == .page(grokPage))
        #expect(HarnessKind.grokBuild.codeToCompare(on: grokPage) == "ABCD-1234")
        #expect(HarnessKind.museCode.codeToCompare(on: musePage) == "EFGH-5678")
        // The page of Claude Code has something else with this name.
        #expect(HarnessKind.claudeCode.codeToCompare(on: musePage) == nil)
    }

    /// Without arguments, these programs would start a conversation that never ends.
    @Test(arguments: [HarnessKind.openCode, .grokBuild])
    func doesNotStartAProgramToSeeIfSomeoneIsSignedIn(harness: HarnessKind) async {
        #expect(await AgentLogin.isSignedOut(harness, program: "/usr/bin/false") == false)
    }

    @Test(arguments: [(HarnessKind.openCode, ".opencode"), (.grokBuild, ".grok"), (.museCode, ".agents"), (.kiro, ".kiro")])
    func findsSkillsInTheFoldersOfTheAgent(harness: HarnessKind, settingsFolder: String) throws {
        let home = try makeFolder()
        defer { try? FileManager.default.removeItem(at: home) }
        let project = home.appendingPathComponent("project")
        // Kiro does not read the skills of Claude Code.
        let sharedFolder = harness == .kiro ? ".agents" : ".claude"
        for (folder, details) in [(project.appendingPathComponent(settingsFolder), "Near"), (home.appendingPathComponent(sharedFolder), "Far")] {
            let skillFolder = folder.appendingPathComponent("skills/notes")
            try FileManager.default.createDirectory(at: skillFolder, withIntermediateDirectories: true)
            try "---\nname: notes\ndescription: \(details)\n---\nWrite notes."
                .write(to: skillFolder.appendingPathComponent("SKILL.md"), atomically: true, encoding: .utf8)
        }
        let skills = SkillFinder.readSkillFolders(of: harness, projectFolder: project.path, homeFolder: home.path)
        #expect(skills.map(\.details) == ["Near"])
        #expect(skills.first?.harness == harness)

        // Muse Code ignores the skills of projects that it does not trust yet, and Kiro does not start skills
        // for other programs. Both get the instructions.
        let needsInstructions = harness == .museCode || harness == .kiro
        let message = try SkillUse.prepare("/notes today", for: harness, from: skills)
        #expect(message.contains("Write notes.") == needsInstructions)
        #expect((message == "/notes today") == !needsInstructions)
    }
}

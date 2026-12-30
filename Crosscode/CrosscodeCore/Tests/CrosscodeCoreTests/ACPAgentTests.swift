import Foundation
import Testing
@testable import CrosscodeCore

/// Tests for OpenCode, Grok Build and Muse Code. The lines from the programs are shortened copies of what
/// OpenCode 2.7.0, Grok Build 1.0.122 and Muse Code 1.5.5 printed.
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

    @Test func showsTheCommandOfOpenCode() async throws {
        let program = ACPScript(abilities: Self.canResume, session: Self.openCodeSession)
        let outcome = try await program.talk(makeTurn(.manual), mode: .manual, rules: OpenCodeRules(), prompts: [[
            ACPScript.update(#""sessionUpdate":"tool_call","toolCallId":"c1","title":"shell","kind":"execute","status":"pending","rawInput":{"cwd":"/tmp"}"#),
            ACPScript.update(#""sessionUpdate":"tool_call_update","toolCallId":"c1","status":"in_progress","kind":"execute","title":"ls","rawInput":{"command":"ls","cwd":"/tmp"}"#)
        ]])
        #expect(outcome.events == [.toolStarted(ToolUse(id: "c1", kind: .command, title: "ls", details: "ls"))])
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

    // MARK: Modes, sign-in and skills

    @Test func saysWhichModesDoNotWork() {
        #expect(!PermissionMode.manual.isAvailable(for: .museCode, in: .edit))
        #expect(PermissionMode.manual.isAvailable(for: .museCode, in: .ask))
        #expect(PermissionMode.manual.adjusted(for: .museCode, in: .edit) == .dontAsk)
        #expect(PermissionMode.manual.adjusted(for: .museCode, in: .steps) == .acceptEdits)
        #expect(PermissionMode.auto.adjusted(for: .openCode, in: .edit) == .acceptEdits)
        for mode in PermissionMode.allCases {
            #expect(mode.isAvailable(for: .grokBuild, in: .edit))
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

    @Test(arguments: [(HarnessKind.openCode, ".opencode"), (.grokBuild, ".grok"), (.museCode, ".agents")])
    func findsSkillsInTheFoldersOfTheAgent(harness: HarnessKind, settingsFolder: String) throws {
        let home = try makeFolder()
        defer { try? FileManager.default.removeItem(at: home) }
        let project = home.appendingPathComponent("project")
        for (folder, details) in [(project.appendingPathComponent(settingsFolder), "Near"), (home.appendingPathComponent(".claude"), "Far")] {
            let skillFolder = folder.appendingPathComponent("skills/notes")
            try FileManager.default.createDirectory(at: skillFolder, withIntermediateDirectories: true)
            try "---\nname: notes\ndescription: \(details)\n---\nWrite notes."
                .write(to: skillFolder.appendingPathComponent("SKILL.md"), atomically: true, encoding: .utf8)
        }
        let skills = SkillFinder.readSkillFolders(of: harness, projectFolder: project.path, homeFolder: home.path)
        #expect(skills.map(\.details) == ["Near"])
        #expect(skills.first?.harness == harness)

        // Muse Code ignores the skills of projects that it does not trust yet, so it gets the instructions.
        let message = try SkillUse.prepare("/notes today", for: harness, from: skills)
        #expect(message.contains("Write notes.") == (harness == .museCode))
        #expect((message == "/notes today") == (harness != .museCode))
    }
}

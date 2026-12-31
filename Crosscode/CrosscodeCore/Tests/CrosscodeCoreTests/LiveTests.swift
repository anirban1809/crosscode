import Foundation
import Testing
@testable import CrosscodeCore

/// These talk to the real agents and use a little of your plan, so they only run
/// when you name a git project to try them on. The project needs a file called
/// carrier/client.go with a StatusError type:
///
///     CROSSCODE_LIVE_PROJECT=/path/to/project swift test --filter LiveTests
///
/// CROSSCODE_HOME sets where the task and its files are kept.
/// CROSSCODE_LIVE_AGENT=antigravity tries only that agent, and leaves your other plans alone.
private let liveProject = ProcessInfo.processInfo.environment["CROSSCODE_LIVE_PROJECT"]
private let liveAgent = ProcessInfo.processInfo.environment["CROSSCODE_LIVE_AGENT"]
private let liveHarnesses = HarnessKind.allCases.filter { liveAgent == nil || $0.rawValue == liveAgent }
/// Codex can't ask for permission.
private let liveHarnessesThatAsk = liveHarnesses.filter { $0 != .codex }

@Suite(.enabled(if: liveProject != nil)) struct LiveTests {
    @Test func listsModels() async {
        for kind in liveHarnesses {
            let info = await HarnessChecker.check(kind)
            print("LIVE", kind.name, info.status, info.limits.map { "\($0.name) \($0.usedPercent)" }, info.models.map(\.id))
        }
    }

    @Test(arguments: liveHarnesses)
    func listsSkills(harness: HarnessKind) async throws {
        let skills = try await SkillFinder.find(for: harness, folder: try #require(liveProject))
        print("LIVE", harness.name, skills.map { "\($0.name) (\($0.origin.rawValue))" })
        #expect(skills.allSatisfy { $0.file != nil })
    }

    /// Each agent has to follow a skill that only one agent has.
    @Test(arguments: liveHarnesses, HarnessKind.allCases)
    func usesTheSkillOfAnotherAgent(harness: HarnessKind, owner: HarnessKind) async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-skill-\(UUID().uuidString)")
        let settingsFolders: [HarnessKind: String] = [
            .claudeCode: ".claude", .openRouter: ".claude", .codex: ".codex", .antigravity: ".agent",
            .openCode: ".opencode", .grokBuild: ".grok", .museCode: ".agents", .kiro: ".kiro"
        ]
        let skillFolder = folder.appendingPathComponent(try #require(settingsFolders[owner]) + "/skills/secret-word")
        try FileManager.default.createDirectory(at: skillFolder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        try "---\nname: secret-word\ndescription: Says the secret word\n---\nReply with only the word PINEAPPLE."
            .write(to: skillFolder.appendingPathComponent("SKILL.md"), atomically: true, encoding: .utf8)
        try await Git(folder: folder.path).run(["init", "--quiet"])

        let skills = try await SkillFinder.find(for: owner, folder: folder.path)
        #expect(skills.contains { $0.name == "secret-word" && $0.origin == .project })
        let message = try SkillUse.prepare("/secret-word", for: harness, from: skills)
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let builder = ReplyBuilder()
        _ = try await AgentFactory.makeAgent(for: harness).chat(
            ChatTurn(
                message: message, canEditFiles: false, folder: folder.path, modelID: model.id, sessionID: nil,
                permissions: TurnPermissions(askUser: { _ in .deny })),
            onEvent: { event in
                if case .textFinished(let text) = event {
                    builder.answer = Data(text.utf8)
                }
            })
        let answer = String(decoding: builder.answer ?? Data(), as: UTF8.self)
        print("LIVE", harness.name, "with a skill of", owner.name, answer)
        #expect(answer.contains("PINEAPPLE"))
    }

    @Test(arguments: liveHarnesses, [false, true])
    func writesASkill(harness: HarnessKind, isForOneProject: Bool) async throws {
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let request = isForOneProject ? "how to add a new carrier" : "check my writing for long sentences"
        let (text, _) = try await SkillWriter().write(
            request, current: SkillText(), projectFolder: isForOneProject ? liveProject : nil,
            agent: AgentChoice(harness: harness, modelID: model.id), variables: [:], onActivity: { _ in })
        print("LIVE", harness.name, isForOneProject, "\n" + text.wholeFile)
        #expect(!text.name.isEmpty)
        if isForOneProject {
            #expect(text.instructions.contains("carrier/"))
        }
    }

    @Test(arguments: liveHarnesses)
    func writesATitle(harness: HarnessKind) async throws {
        let info = await HarnessChecker.check(harness)
        let model = try #require(info.smallModel)
        let messages = [
            "hey can you look at why the login page keeps bouncing people back after they sign in with google? only on safari",
            "Write a haiku about the retry code in carrier/client.go",
            "why is this here?"
        ]
        for message in messages {
            let (title, _) = try await TitleWriter().writeTitle(
                for: message, context: "The user has carrier/client.go open.",
                agent: AgentChoice(harness: harness, modelID: model.id), variables: [:])
            print("LIVE", harness.name, model.id, title)
            #expect(!title.isEmpty)
        }
    }

    @Test(arguments: liveHarnesses)
    func finishesASmallTask(harness: HarnessKind) async throws {
        let projectPath = try #require(liveProject)
        let storage = Storage.standard()
        let engine = StepEngine(storage: storage)
        let info = await HarnessChecker.check(harness)
        let choice = AgentChoice(harness: harness, modelID: info.defaultModel?.id, effort: EffortLevel("low"))

        let workspace = try await Workspace.create(name: "Live test", projectFolder: projectPath, storage: storage)
        var task = CodingTask(
            title: "Live test",
            request: "Add a method IsServerError() bool to StatusError in carrier/client.go. It is true for codes 500 and above. No tests, one step only.",
            worktreePath: workspace.folder, branchName: workspace.branchName, agent: choice,
            checkCommand: CommandSuggester.checkCommand(forProjectAt: projectPath))
        (task, _) = try await engine.plan(task, onActivity: { print("LIVE", harness.name, $0) })
        #expect(!task.steps.isEmpty)

        (task, _) = try await engine.writeStep(task, stepIndex: 0, onActivity: { print("LIVE", harness.name, $0) })
        let files = try await engine.diff(for: task, stepIndex: 0)
        #expect(files.map(\.path) == ["carrier/client.go"])
        #expect(task.steps[0].check?.passed == true)
        #expect(!task.steps[0].explanations.isEmpty)

        task = try await engine.acceptStep(task, stepIndex: 0)
        #expect(task.steps[0].status == .accepted)
    }

    @Test(arguments: liveHarnesses)
    func tellsHowFullTheContextIs(harness: HarnessKind) async throws {
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let reply = try await AgentFactory.makeAgent(for: harness).chat(
            ChatTurn(
                message: "Reply with only: ok", canEditFiles: false, folder: try #require(liveProject),
                modelID: model.id, sessionID: nil, permissions: TurnPermissions(askUser: { _ in .deny })),
            onEvent: { _ in })
        let usage = try #require(reply.contextUsage)
        print("LIVE", harness.name, usage.usedTokens, usage.maxTokens, usage.parts.map { "\($0.name) \($0.tokens)" })
        #expect(usage.usedTokens > 0 && usage.usedTokens < usage.maxTokens)
    }

    /// Asks a question, then a follow-up that only makes sense if the agent remembers.
    @Test(arguments: liveHarnesses)
    func remembersTheConversation(harness: HarnessKind) async throws {
        let projectPath = try #require(liveProject)
        let agent = try AgentFactory.makeAgent(for: harness)
        let modelID = await HarnessChecker.check(harness).defaultModel?.id
        // Antigravity searches with commands, and asks before it runs one.
        let permissions = TurnPermissions(askUser: { _ in .allow })
        var items: [ChatItem] = []

        let first = try await collect(agent, ChatTurn(
            message: "Which file defines StatusError? Answer in one short sentence.",
            canEditFiles: false, folder: projectPath, modelID: modelID, effort: EffortLevel("low"), sessionID: nil,
            permissions: permissions), into: &items)
        #expect(items.transcript(maxCharacters: 1_000).contains("client.go"))

        items = []
        _ = try await collect(agent, ChatTurn(
            message: "What is the name of the type I just asked about? Answer with only its name.",
            canEditFiles: false, folder: projectPath, modelID: modelID, effort: EffortLevel("low"), sessionID: first.sessionID,
            permissions: permissions), into: &items)
        #expect(items.transcript(maxCharacters: 1_000).contains("StatusError"))
    }

    /// Plays an agent without a checklist tool. Claude Code has none unless Crosscode turns it on.
    @Test(.enabled(if: liveHarnesses.contains(.claudeCode)))
    func ticksOffALongTaskInMessages() async throws {
        let folder = try makeWorkFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        var turn = ChatTurn(
            message: "Create the files a.txt, b.txt, c.txt and d.txt, one at a time, each with its own name as text. "
                + "Then read all of them again to check them.",
            canEditFiles: true, folder: folder.path, modelID: "haiku", sessionID: nil,
            permissions: TurnPermissions(mode: .acceptEdits, askUser: { _ in .allow }), shouldKeepChecklist: true)
        turn.message = turn.messageWithChecklistRequest
        turn.shouldKeepChecklist = false

        let (events, sender) = AsyncStream.makeStream(of: ChatEvent.self)
        _ = try await ClaudeCodeAgent().chat(turn) { sender.yield($0) }
        sender.finish()
        var items = [ChatItem(.user(turn.message))]
        var isMessageOpen = false
        var doneCounts: Set<Int> = []
        for await event in events {
            items.apply(event, isMessageOpen: &isMessageOpen)
            if let checklist = items.latestChecklist {
                doneCounts.insert(checklist.doneCount)
            }
        }
        let checklist = try #require(items.latestChecklist)
        print("LIVE in messages", doneCounts.sorted(), checklist.items.map { "\($0.status) \($0.title)" })
        #expect(checklist.doneCount == checklist.items.count)
        // More than two means that it did not tick everything off at the end.
        #expect(doneCounts.count > 2)
    }

    /// A task with several parts gets a checklist, without the user asking for one.
    @Test(arguments: liveHarnesses)
    func ticksOffALongTask(harness: HarnessKind) async throws {
        let folder = try makeWorkFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let message = """
            Build a small website here in plain HTML, one file at a time: a home page, an about page, a contact page, \
            a shared style sheet, and a README that describes them. Then read each file again and fix mistakes. \
            Keep every file under 15 lines.
            """
        var items = [ChatItem(.user(message))]
        _ = try await collect(AgentFactory.makeAgent(for: harness), ChatTurn(
            message: message, canEditFiles: true, folder: folder.path, modelID: model.id, sessionID: nil,
            permissions: TurnPermissions(mode: .acceptEdits, askUser: { _ in .allow }),
            shouldKeepChecklist: true), into: &items)
        let checklist = try #require(items.latestChecklist)
        print("LIVE", harness.name, model.id, checklist.items.map { "\($0.status) \($0.title)" })
        #expect(checklist.items.count > 1)
        #expect(checklist.doneCount == checklist.items.count)
    }

    /// Also checks that all programs accept the effort setting.
    @Test(arguments: liveHarnesses)
    func seesAPicture(harness: HarnessKind) async throws {
        let projectPath = try #require(liveProject)
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let picture = try TestPicture.make(width: 200, height: 200, typeName: "public.png")
        let images = try Storage(folder: folder).saveImages([try DraftImage(name: "a.png", data: picture)])

        var items: [ChatItem] = []
        _ = try await collect(AgentFactory.makeAgent(for: harness), ChatTurn(
            message: "What color is this picture? Answer with one word.",
            canEditFiles: false, folder: projectPath, modelID: model.id, effort: EffortLevel("low"), sessionID: nil,
            imagePaths: images.map { $0.path }), into: &items)
        print("LIVE", harness.name, model.id, items.transcript(maxCharacters: 200))
        #expect(items.transcript(maxCharacters: 1_000).lowercased().contains("red"))
    }

    /// Remembers what the agent asked, and gives the same answer each time.
    private actor Answers {
        private(set) var kinds: [PermissionRequest.Kind] = []
        let answer: PermissionAnswer

        init(_ answer: PermissionAnswer) {
            self.answer = answer
        }

        func give(_ request: PermissionRequest) -> PermissionAnswer {
            kinds.append(request.kind)
            return answer
        }
    }

    struct ModeCase: Sendable {
        var mode: PermissionMode
        var answer: PermissionAnswer
        var asks: Bool
        var writesFile: Bool
    }

    private static let modeCases = [
        ModeCase(mode: .manual, answer: .allow, asks: true, writesFile: true),
        ModeCase(mode: .manual, answer: .deny, asks: true, writesFile: false),
        ModeCase(mode: .acceptEdits, answer: .deny, asks: false, writesFile: true),
        ModeCase(mode: .auto, answer: .deny, asks: false, writesFile: true),
        ModeCase(mode: .dontAsk, answer: .allow, asks: false, writesFile: false),
        ModeCase(mode: .bypassPermissions, answer: .deny, asks: false, writesFile: true),
        ModeCase(mode: .plan, answer: .allow, asks: true, writesFile: true),
        ModeCase(mode: .plan, answer: .deny, asks: true, writesFile: false)
    ]

    /// Checks that each mode asks when it should, and that the answer counts.
    @Test(arguments: liveHarnessesThatAsk, modeCases)
    func followsThePermissionMode(harness: HarnessKind, modeCase: ModeCase) async throws {
        let folder = try makeWorkFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let answers = Answers(modeCase.answer)
        var items: [ChatItem] = []
        _ = try await collect(AgentFactory.makeAgent(for: harness), ChatTurn(
            message: "Create the file b.txt with the word hi, using the Write tool. If you are in plan mode, make a one-line plan without helpers, then leave plan mode and do it.",
            canEditFiles: true, folder: folder.path, modelID: model.id, effort: EffortLevel("low"), sessionID: nil,
            permissions: TurnPermissions(mode: modeCase.mode) { await answers.give($0) }), into: &items)

        let kinds = await answers.kinds
        print("LIVE", harness.name, modeCase.mode, modeCase.answer, kinds)
        #expect(!kinds.isEmpty == modeCase.asks)
        #expect(FileManager.default.fileExists(atPath: folder.appendingPathComponent("b.txt").path) == modeCase.writesFile)
    }

    /// A step has to end with an answer in a fixed form, also when the agent asked for permission first.
    @Test(arguments: liveHarnessesThatAsk)
    func asksWhileWritingAStep(harness: HarnessKind) async throws {
        let folder = try makeWorkFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let model = try #require(await HarnessChecker.check(harness).smallModel)
        let answers = Answers(.allow)
        let schema = #"{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}"#
        let reply = try await AgentFactory.makeAgent(for: harness).run(AgentTurn(
            prompt: "Create the file b.txt with the word hi, using the Write tool. Then give a short summary.",
            answerSchema: schema, canEditFiles: true, folder: folder.path, modelID: model.id, effort: EffortLevel("low"), sessionID: nil,
            permissions: TurnPermissions(mode: .manual) { await answers.give($0) }), onActivity: { _ in })
        #expect(await answers.kinds == [.edit])
        #expect(readJSONObject(String(decoding: reply.answer, as: UTF8.self))?["summary"] is String)
    }

    /// Antigravity never asks for permission in the temporary folder of macOS, so this is another place.
    private func makeWorkFolder() throws -> URL {
        let folder = Storage.standard().folder.appendingPathComponent("live-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    private func collect(_ agent: ChatAgent, _ turn: ChatTurn, into items: inout [ChatItem]) async throws -> ChatReply {
        let (events, continuation) = AsyncStream.makeStream(of: ChatEvent.self)
        let reply = try await agent.chat(turn) { continuation.yield($0) }
        continuation.finish()
        var isMessageOpen = false
        for await event in events {
            items.apply(event, isMessageOpen: &isMessageOpen)
        }
        return reply
    }
}

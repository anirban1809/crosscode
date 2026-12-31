import Foundation
import Testing
@testable import CrosscodeCore

/// A small UI plugin, with one command that has a blank.
enum TestPlugin {
    static func manifest(
        id: String = "release-notes", kind: String = "ui", permissions: String = #"{"commands": {"log": ["git", "log"]}}"#
    ) -> String {
        return """
            {"version": 1, "id": "\(id)", "name": "Release notes", "description": "Writes notes",
             "kind": "\(kind)", "permissions": \(permissions)}
            """
    }

    static let script = """
        plugin({
          state: { name: "Ada" },
          view: (state) => column([field("Name", "name"), text("Hello " + state.name)])
        });
        """

    static func write(manifest: String, script: String = script, to folder: URL) throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try manifest.write(to: folder.appendingPathComponent("plugin.json"), atomically: true, encoding: .utf8)
        try script.write(to: folder.appendingPathComponent("main.js"), atomically: true, encoding: .utf8)
    }
}

struct PluginManifestTests {
    private func problem(in manifest: String) -> String? {
        do {
            _ = try PluginManifest.read(Data(manifest.utf8))
            return nil
        } catch {
            return error.localizedDescription
        }
    }

    @Test func readsAManifest() throws {
        let manifest = try PluginManifest.read(Data(TestPlugin.manifest().utf8))
        #expect(manifest.typedText == "/release-notes")
        #expect(manifest.place == .page)
        #expect(manifest.allowed.commandLines == ["git log"])
        #expect(!manifest.allowed.canReadFiles)
    }

    @Test(arguments: ["../outside", "Release Notes", "", "-start", "a/b", "."])
    func refusesAnIDThatIsNoFolderName(id: String) {
        #expect(problem(in: TestPlugin.manifest(id: id))?.contains("\"id\"") == true)
    }

    @Test func saysWhatIsWrong() {
        #expect(problem(in: "{") == "plugin.json: this is not valid JSON.")
        #expect(problem(in: #"{"version": 1}"#) == "plugin.json: \"id\" is missing.")
        #expect(problem(in: TestPlugin.manifest(kind: "web")) == "plugin.json: \"kind\" has a value that Crosscode does not know.")
        #expect(problem(in: TestPlugin.manifest(id: "skills"))?.contains("already a command") == true)
    }

    @Test(arguments: [
        #"["sh", "-c", "{code}"]"#, #"["{program}", "x"]"#, #"["/bin/ls"]"#, #"["./run.sh"]"#, "[]"
    ])
    func refusesCommandsThatCouldBecomeAnyCommand(command: String) {
        #expect(problem(in: TestPlugin.manifest(permissions: #"{"commands": {"x": \#(command)}}"#)) != nil)
    }
}

struct PluginMentionTests {
    private let notes: PluginManifest
    private let bugReport: PluginManifest
    private var all: [PluginManifest] { return [bugReport, notes] }

    init() throws {
        notes = try PluginManifest.read(Data(TestPlugin.manifest().utf8))
        var chatPlugin = try PluginManifest.read(Data(TestPlugin.manifest(id: "bug-report", kind: "chat").utf8))
        chatPlugin.name = "Report a problem"
        bugReport = chatPlugin
    }

    @Test func findsThePluginAtTheStartOfAMessage() {
        #expect(PluginMention.find(in: "@release-notes", from: all) == PluginMention(manifest: notes))
        #expect(PluginMention.find(in: " @Release-Notes \n for v2 \n", from: all) == PluginMention(manifest: notes, request: "for v2"))
    }

    @Test(arguments: [
        "", "@", "release-notes", "/release-notes", "@release", "@release-notes.md", "@release-notes/index.js",
        "Use @release-notes"
    ])
    func leavesOtherMessagesToTheAgent(message: String) {
        #expect(PluginMention.find(in: message, from: all) == nil)
    }

    @Test func suggestsWhatTheUserMayBeTyping() {
        #expect(PluginMention.suggestions(for: "@", from: all) == [bugReport, notes])
        #expect(PluginMention.suggestions(for: "@REL", from: all) == [notes])
        // "Report a problem" also has this text in it, but further on.
        #expect(PluginMention.suggestions(for: "@r", from: all) == [notes, bugReport])
        #expect(PluginMention.suggestions(for: "@problem", from: all) == [bugReport])
        for message in ["", "/rel", "@release-notes ", "@x", "Hi @rel"] {
            #expect(PluginMention.suggestions(for: message, from: all).isEmpty)
        }
    }

    @Test func onlyAChatPluginWithARequestGoesToTheAgent() {
        #expect(PluginMention(manifest: notes).opensInChat)
        #expect(PluginMention(manifest: notes, request: "for v2").opensInChat)
        #expect(PluginMention(manifest: bugReport).opensInChat)
        #expect(!PluginMention(manifest: bugReport, request: "It crashes").opensInChat)
    }

    @Test func givesTheAgentTheInstructionsAndTheRequest() {
        let mention = PluginMention(manifest: bugReport, request: "It crashes")
        #expect(mention.message == "@bug-report It crashes")
        #expect(PluginMention.find(in: mention.message, from: all) == mention)
        let message = mention.messageForAgent(instructions: "Look for the cause first.")
        #expect(message.contains("<plugin>\nLook for the cause first.\n</plugin>"))
        #expect(message.hasSuffix("My request: It crashes"))
    }
}

/// A plugin can be opened while the agent is still writing.
struct PluginInChatTests {
    private let plugin: ChatItem

    init() throws {
        let manifest = try PluginManifest.read(Data(TestPlugin.manifest().utf8))
        plugin = ChatItem(.plugin(PluginUse(PluginMention(manifest: manifest, request: "for v2"))))
    }

    @Test func theAgentGoesOnInItsOwnMessage() {
        var items = [ChatItem(.user("Hi"))]
        var isMessageOpen = false
        items.apply(.textAdded("Hel"), isMessageOpen: &isMessageOpen)
        items.append(plugin)
        items.apply(.textAdded("lo"), isMessageOpen: &isMessageOpen)
        #expect(items.map(\.content) == [.user("Hi"), .agent("Hello"), plugin.content])
        items.apply(.textFinished("Hello!"), isMessageOpen: &isMessageOpen)
        #expect(items.map(\.content) == [.user("Hi"), .agent("Hello!"), plugin.content])
        #expect(items.latestMessage?.content == .agent("Hello!"))
        // The next message is newer than the plugin.
        items.apply(.textAdded("Bye"), isMessageOpen: &isMessageOpen)
        #expect(items.map(\.content) == [.user("Hi"), .agent("Hello!"), plugin.content, .agent("Bye")])
    }

    @Test func theAgentDoesNotSeeIt() {
        #expect([plugin].transcript(maxCharacters: 1_000).isEmpty)
        #expect([plugin].latestMessage == nil)
    }

    @Test func isSavedWithTheConversation() throws {
        let saved = try JSONEncoder().encode(plugin)
        #expect(try JSONDecoder().decode(ChatItem.self, from: saved) == plugin)
    }
}

struct PluginCommandTests {
    @Test func fillsBlanksWithoutMakingNewWords() throws {
        let words = try PluginCommand.fill(
            ["git", "log", "{start}..{end}"], with: ["start": "v1; rm -rf /", "end": "HEAD"])
        #expect(words == ["git", "log", "v1; rm -rf /..HEAD"])
    }

    @Test func doesNotFillABlankInsideAValue() throws {
        let words = try PluginCommand.fill(["echo", "{first} {second}"], with: ["first": "{second}", "second": "2"])
        #expect(words == ["echo", "{second} 2"])
    }

    @Test func refusesOptionsAndMissingValues() {
        #expect(throws: CrosscodeError.self) {
            try PluginCommand.fill(["git", "log", "{version}"], with: ["version": "--output=file"])
        }
        #expect(throws: CrosscodeError.self) {
            try PluginCommand.fill(["git", "log", "{version}"], with: [:])
        }
    }
}

struct PluginStorageTests {
    private let storage = Storage(
        folder: FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-plugins-\(UUID().uuidString)"))

    private func install(_ manifest: String) throws {
        let source = storage.folder.appendingPathComponent("source")
        try TestPlugin.write(manifest: manifest, to: source)
        try storage.install(try PluginPackage.read(source))
    }

    @Test func installsAndRemoves() throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        #expect(storage.installedPlugins().isEmpty)
        try install(TestPlugin.manifest())
        try PluginData(id: "release-notes", storage: storage).set(.text("kept"), for: "name")
        try install(TestPlugin.manifest())

        let plugins = storage.installedPlugins()
        #expect(plugins.map(\.id) == ["release-notes"])
        #expect(plugins.first?.problem == nil)
        #expect(plugins.first?.package?.script == TestPlugin.script)
        #expect(try PluginData(id: "release-notes", storage: storage).value(for: "name") == .text("kept"))

        try storage.removePlugin("release-notes")
        #expect(storage.installedPlugins().isEmpty)
        #expect(try PluginData(id: "release-notes", storage: storage).value(for: "name") == .nothing)
    }

    @Test func asksAgainWhenPermissionsChangeAfterInstalling() throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        try install(TestPlugin.manifest())
        let changed = TestPlugin.manifest(permissions: #"{"commands": {"log": ["git", "push"]}}"#)
        try TestPlugin.write(manifest: changed, to: storage.pluginsFolder.appendingPathComponent("release-notes"))

        let plugin = try #require(storage.installedPlugins().first)
        #expect(plugin.package == nil)
        #expect(plugin.problem?.contains("permissions changed") == true)
    }

    @Test func doesNotFollowLinks() throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        let source = storage.folder.appendingPathComponent("source")
        try TestPlugin.write(manifest: TestPlugin.manifest(), to: source)
        let script = source.appendingPathComponent("main.js")
        try FileManager.default.removeItem(at: script)
        try FileManager.default.createSymbolicLink(atPath: script.path, withDestinationPath: "/etc/hosts")
        #expect(throws: CrosscodeError("main.js is not a normal file.")) { try PluginPackage.read(source) }
    }

    @Test func makesAndRemovesADraft() throws {
        defer { try? FileManager.default.removeItem(at: storage.folder) }
        let source = storage.folder.appendingPathComponent("source")
        try TestPlugin.write(manifest: TestPlugin.manifest(), to: source)
        let package = try PluginPackage.read(source)
        let draft = try storage.makePluginDraft(sessionID: UUID(), previewProjectID: nil, copyOf: package)
        let guide = draft.folder.appendingPathComponent("PLUGIN_GUIDE.md")
        #expect(FileManager.default.fileExists(atPath: guide.path))
        #expect(try PluginPackage.read(draft.folder) == package)

        try storage.install(try PluginPackage.read(draft.folder))
        let installedGuide = storage.pluginsFolder.appendingPathComponent("release-notes/PLUGIN_GUIDE.md")
        #expect(!FileManager.default.fileExists(atPath: installedGuide.path))

        try storage.removePluginDraft(draft)
        #expect(!FileManager.default.fileExists(atPath: draft.folder.path))
    }

    @Test func opensALibraryOfAnEarlierVersion() throws {
        let library = try JSONDecoder().decode(
            Library.self, from: Data(#"{"projects": [], "groups": [], "sessions": []}"#.utf8))
        #expect(library.pluginDrafts == nil)
    }
}

/// Runs scripts without a separate process.
final class PluginScriptTests {
    private var replies: [PluginReply] = []
    private lazy var script = PluginScript { [unowned self] in self.replies.append($0) }
    private var nextID = 1

    private func send(_ content: PluginRequest.Content) {
        replies = []
        script.handle(PluginRequest(id: nextID, content: content))
        nextID += 1
    }

    private var view: PluginBlock? {
        for case .show(let view, _) in replies {
            return try? JSONDecoder().decode(PluginBlock.self, from: Data(view.utf8))
        }
        return nil
    }

    private var busyActions: [String] {
        for case .show(_, let busyActions) in replies {
            return busyActions
        }
        return []
    }

    private var problem: PluginProblem? {
        for case .problem(let problem) in replies {
            return problem
        }
        return nil
    }

    @Test func showsAndChangesValues() {
        send(.start(script: TestPlugin.script))
        let name = PluginBlock.Input(label: "Name", name: "name", value: .text("Ada"))
        #expect(view == .column([.field(name, example: "", isLong: false), .text("Hello Ada", .normal)]))
        send(.change(name: "name", value: .text("Bo"), action: nil))
        guard case .column(let blocks) = view else {
            Issue.record("There is no column")
            return
        }
        #expect(blocks.last == .text("Hello Bo", .normal))
    }

    @Test func hearsWhatTheUserTypedAfterItsName() {
        let source = """
            plugin({
              state: { request: "none" }, view: (state) => text("For " + state.request),
              actions: { open(state, request) { state.request = request; } }
            });
            """
        send(.start(script: source, request: "\"v2\" only"))
        #expect(view == .text("For \"v2\" only", .normal))
    }

    @Test func waitsForTheApp() {
        send(.start(script: """
            plugin({
              state: { log: "" },
              view: (state) => text(state.log),
              actions: { async load(state) {
                state.log = "Loading";
                state.log = await crosscode.run("log", { version: "v1" });
              } }
            });
            """))
        send(.act(name: "load", argument: .nothing))
        #expect(view == .text("Loading", .normal))
        #expect(busyActions == ["load"])
        guard case .call(let id, let name, let arguments)? = replies.first else {
            Issue.record("The script did not call the app")
            return
        }
        #expect(name == "run")
        #expect(arguments == [.text("log"), .fields(["version": .text("v1")])])

        send(.answer(call: id, value: .text("one\ntwo"), problem: nil))
        #expect(view == .text("one\ntwo", .normal))
        #expect(busyActions.isEmpty)
    }

    @Test func saysInWhichLineACallFailed() {
        send(.start(script: """
            plugin({
              view: () => text("Hi"),
              actions: { async open() {
                await crosscode.run("log");
              } }
            });
            """))
        send(.answer(call: 1, value: .nothing, problem: "Not allowed"))
        #expect(problem == PluginProblem(message: "Not allowed", line: 4))
        #expect(busyActions.isEmpty)
    }

    @Test(arguments: [
        ("plugin({\n view: () => 1,\n actions: { a: }\n});", "Unexpected token", 3),
        ("const x = 1;", "has to call plugin", nil),
        ("plugin({\n view: () =>\n  choice(\"Kind\", \"kind\", [])\n});", "no such name in state", 3),
        ("plugin({ state: { a: \"\" },\n view: () => choice(\"Kind\", \"a\") });", "needs a list of options", 2),
        ("plugin({ view: () => button(\"Go\", \"go\") });", "no such name in actions", 1),
        ("plugin({ view: () => column([\"text\"]) });", "can only have blocks", 1),
        ("plugin({ view: () => text(\"Hi\", \"huge\") });", "\"style\" that Crosscode does not know", nil),
        ("plugin({ view: () => text(fetch(\"https://example.com\")) });", "fetch", 1)
    ] as [(String, String, Int?)])
    func explainsMistakes(source: String, message: String, line: Int?) {
        send(.start(script: source))
        #expect(problem?.message.contains(message) == true, "\(String(describing: problem))")
        #expect(problem?.line == line)
        #expect(view == nil)
    }

    @Test func readsEveryBlock() {
        send(.start(script: """
            plugin({
              state: { words: "", kind: "a", isOn: true, count: 2, chosen: "1" },
              actions: { go() {} },
              view: () => column([
                row([text("t", "title"), null, false]), card([markdown("m")]), section("s", [code("c")]),
                split(diff("d"), note("n")), line(), loading("l"), progress(0.5),
                field("f", "words", { example: "e", isLong: true, changed: "go" }), choice("c", "kind", ["a", "b"]),
                toggle("t", "isOn"), number("n", "count", { largest: 5 }), checkbox("c", true, "go", 1),
                button("b", "go", { isMain: true }), link("l", "go"), menu("m", [{ title: "x", action: "go" }]),
                list("chosen", [{ id: 1, title: "One", color: "green" }]), list("", []),
                table("chosen", ["A"], [{ id: "1", cells: [1, null] }])
              ])
            });
            """))
        #expect(problem == nil)
        guard case .column(let blocks) = view else {
            Issue.record("There is no column")
            return
        }
        #expect(blocks.count == 18)
    }

    /// The agent only knows what the guide says, so everything has to be in there.
    @Test func explainsEveryBlockAndCallInTheGuide() throws {
        let blocks = [
            "column", "row", "card", "section", "split", "line", "text", "markdown", "code", "diff", "note", "loading",
            "progress", "field", "choice", "toggle", "number", "checkbox", "button", "link", "menu", "list", "table"
        ]
        for block in blocks {
            #expect(PluginScriptLibrary.source.contains(" \(block): ("))
            #expect(PluginGuide.text.contains("`\(block)("))
        }
    }

    @Test func theExampleInTheGuideWorks() throws {
        let afterStart = try #require(PluginGuide.text.components(separatedBy: "```js\n").last)
        let example = try #require(afterStart.components(separatedBy: "\n```").first)
        send(.start(script: example))
        #expect(problem == nil)
        send(.answer(call: 1, value: .text("v2\nv1\n"), problem: nil))
        #expect(problem == nil)
        guard case .column(let blocks) = view, case .choice(let input, let options)? = blocks.first else {
            Issue.record("There is no choice")
            return
        }
        #expect(options == ["v2", "v1"])
        #expect(input.value == .text("v2"))

        for json in PluginGuide.text.components(separatedBy: "```json\n").dropFirst() {
            let manifest = try #require(json.components(separatedBy: "\n```").first)
            _ = try PluginManifest.read(Data(manifest.utf8))
        }
    }
}

struct PluginServicesTests {
    private func makeServices(
        _ project: TestProject, permissions: PluginPermissions, agent: ScriptedAgent = ScriptedAgent(replies: []),
        isAccepted: @escaping @Sendable (PluginAccess) async -> Bool = { _ in true }
    ) -> PluginServices {
        return PluginServices(
            permissions: permissions, dataID: "test", storage: project.storage,
            folder: CodeFolder(folder: project.projectPath, usesGit: true),
            agent: AgentChoice(harness: .claudeCode), makeAgent: { _ in agent }, isAccepted: isAccepted)
    }

    @Test func readsOnlyListedFiles() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let folder = URL(fileURLWithPath: project.projectPath)
        try ".env\n".write(to: folder.appendingPathComponent(".gitignore"), atomically: true, encoding: .utf8)
        try "KEY=1".write(to: folder.appendingPathComponent(".env"), atomically: true, encoding: .utf8)
        let services = makeServices(project, permissions: PluginPermissions(files: true))

        #expect(try await services.answer("files.list", arguments: []) == .list([.text(".gitignore"), .text("notes.txt")]))
        #expect(try await services.answer("files.read", arguments: [.text("notes.txt")]) == .text("one\ntwo\nthree\n"))
        for path in [".env", "/etc/hosts", "../home/library.json"] {
            await #expect(throws: CrosscodeError.self) {
                try await services.answer("files.read", arguments: [.text(path)])
            }
        }
    }

    @Test func runsOnlyListedCommands() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let permissions = PluginPermissions(commands: [
            "log": ["git", "log", "--format=%s", "-n", "{count}"], "broken": ["git", "log", "missing-branch"]
        ])
        let services = makeServices(project, permissions: permissions)
        let log = try await services.answer("run", arguments: [.text("log"), .fields(["count": .number(1)])])
        #expect(log == .text("Start\n"))
        await #expect(throws: CrosscodeError.self) { try await services.answer("run", arguments: [.text("push")]) }
        await #expect(throws: CrosscodeError.self) { try await services.answer("run", arguments: [.text("broken")]) }
        guard case .fields(let result) = try await services.answer("tryToRun", arguments: [.text("broken")]) else {
            Issue.record("There is no result")
            return
        }
        #expect(result["worked"] == .yesOrNo(false))
    }

    @Test func refusesWhatIsNotInTheManifestOrNotAccepted() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let agent = ScriptedAgent(replies: [ScriptedAgent.Reply(answer: "{}")])
        let withoutPermission = makeServices(project, permissions: PluginPermissions(), agent: agent)
        let notAccepted = makeServices(
            project, permissions: PluginPermissions(files: true, agent: true, commands: ["log": ["git", "log"]]),
            agent: agent, isAccepted: { _ in false })
        for services in [withoutPermission, notAccepted] {
            for (name, argument) in [("files.list", ""), ("files.read", "notes.txt"), ("run", "log"), ("ask", "Hi")] {
                await #expect(throws: CrosscodeError.self) {
                    try await services.answer(name, arguments: [.text(argument)])
                }
            }
        }
        #expect(agent.turns.isEmpty)
    }

    @Test func asksTheAgent() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let agent = ScriptedAgent(replies: [
            ScriptedAgent.Reply(answer: #"{"notes": "Faster"}"#), ScriptedAgent.Reply(answer: #"{"answer": "Yes"}"#)
        ])
        let services = makeServices(project, permissions: PluginPermissions(agent: true), agent: agent)
        let shape = PluginValue.fields(["notes": .text("string")])
        #expect(try await services.answer("ask", arguments: [.text("Q"), shape]) == .fields(["notes": .text("Faster")]))
        #expect(try await services.answer("ask", arguments: [.text("Q"), .nothing]) == .text("Yes"))
        let turn = try #require(agent.turns.first)
        #expect(!turn.canEditFiles)
        #expect(turn.isQuickQuestion)
        #expect(turn.answerSchema.contains("additionalProperties"))
    }

    @Test func keepsValues() async throws {
        let project = try await TestProject()
        defer { project.remove() }
        let services = makeServices(project, permissions: PluginPermissions())
        _ = try await services.answer("store.set", arguments: [.text("a"), .list([.number(1)])])
        #expect(try await services.answer("store.get", arguments: [.text("a")]) == .list([.number(1)]))
        #expect(try await services.answer("store.get", arguments: [.text("b")]) == .nothing)
    }
}

/// Runs scripts in a real separate process.
@MainActor
struct PluginProcessTests {
    private final class Events {
        var all: [PluginProcess.Event] = []

        var texts: [String] {
            return all.compactMap { event in
                if case .show(.text(let text, _), _) = event {
                    return text
                }
                return nil
            }
        }

        var endReason: String? {
            for case .ended(let reason) in all {
                return reason
            }
            return nil
        }
    }

    private var helper: String {
        // The test files and the helper are built into the same folder.
        return Bundle(for: PluginScriptTests.self).bundleURL
            .deletingLastPathComponent().appendingPathComponent("PluginTestHelper").path
    }

    private func wait(until isDone: () -> Bool) async throws {
        for _ in 0..<200 where !isDone() {
            try await Task.sleep(for: .milliseconds(50))
        }
        #expect(isDone())
    }

    @Test func talksToTheProcess() async throws {
        let events = Events()
        let process = PluginProcess(program: helper) { events.all.append($0) }
        process.start(script: """
            plugin({
              state: { count: 0 }, view: (state) => text(state.count),
              actions: { add(state, amount) { state.count += amount; } }
            });
            """)
        process.act("add", argument: .number(2))
        try await wait { events.texts.contains("2") }
        #expect(events.texts == ["0", "2"])
        process.stop()
    }

    @Test func stopsAScriptThatNeverFinishes() async throws {
        let events = Events()
        let process = PluginProcess(program: helper, secondsToAnswer: 2) { events.all.append($0) }
        process.start(script: """
            plugin({ view: () => text("Ready"), actions: { hang() { while (true) {} } } });
            """)
        try await wait { events.texts == ["Ready"] }
        process.act("hang", argument: .nothing)
        try await wait { events.endReason != nil }
        #expect(events.endReason?.contains("stopped answering") == true)
    }
}

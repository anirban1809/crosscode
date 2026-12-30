import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct SlashCommandTests {
    @Test func suggestsCommandsWhileTyping() {
        #expect(SlashCommand.suggestions(for: "/") == SlashCommand.allCases)
        #expect(SlashCommand.suggestions(for: "/Sk") == [.skills])
        #expect(SlashCommand.suggestions(for: "/skills") == [.skills])
        #expect(SlashCommand.suggestions(for: "").isEmpty)
        #expect(SlashCommand.suggestions(for: "skills").isEmpty)
        #expect(SlashCommand.suggestions(for: "/skills are great").isEmpty)
    }

    @Test func leavesOtherMessagesForTheAgent() {
        #expect(SlashCommand.find(in: " /skills\n") == .skills)
        #expect(SlashCommand.find(in: "/skill") == nil)
        #expect(SlashCommand.find(in: "/grill-me about this plan") == nil)
        #expect(SlashCommand.find(in: "/Users/me/notes.txt") == nil)
    }
}

@Suite struct SkillFinderTests {
    @Test func readsClaudeSkillsWithoutBuiltInCommands() {
        let line = #"{"type":"control_response","response":{"response":{"commands":[{"name":"release","description":"Makes a release (user)","source":"user","descriptionEnding":" (user)"},{"name":"compact","description":"Free up context","builtin":true},{"name":"deep-research","builtin":true,"source":"workflow"},{"name":"grill-me","description":"Asks","source":"synced"}]}}}"#
        let files = ClaudeSkillFiles(projectFolder: "/nowhere", homeFolder: "/nowhere")
        #expect(SkillFinder.readClaudeSkills(line, files: files) == [
            Skill(name: "release", details: "Makes a release", origin: .personal, harness: .claudeCode),
            Skill(name: "grill-me", details: "Asks", origin: .account, harness: .claudeCode)
        ])
    }

    @Test func readsCodexSkillsThatTheUserAdded() {
        let line = #"{"id":2,"result":{"data":[{"cwd":"/x","skills":[{"name":"design","description":"Designs","path":"/Users/me/.codex/skills/design/SKILL.md","scope":"user","enabled":true},{"name":"pdf:pdf","description":"Reads","path":"/Users/me/.codex/plugins/cache/pdf/SKILL.md","scope":"user","enabled":true},{"name":"off","scope":"user","enabled":false},{"name":"imagegen","scope":"system","enabled":true},{"name":"local","description":"","scope":"repo","enabled":true}]}]}}"#
        #expect(SkillFinder.readCodexSkills(line) == [
            Skill(name: "design", details: "Designs", origin: .personal, harness: .codex, file: "/Users/me/.codex/skills/design/SKILL.md"),
            Skill(name: "pdf:pdf", details: "Reads", origin: .plugin, harness: .codex, file: "/Users/me/.codex/plugins/cache/pdf/SKILL.md"),
            Skill(name: "local", details: "", origin: .project, harness: .codex)
        ])
    }

    @Test func readsAntigravitySkillsFromItsFolders() throws {
        let files = try TestFiles()
        defer { files.remove() }
        try files.write("", to: "project/.git/HEAD")
        try files.write("", to: "project/app/main.go")
        try files.write("---\nname: deploy\ndescription: Of the project\n---\n", to: "project/.agents/skills/deploy/SKILL.md")
        try files.write("---\nname: outside\n---\n", to: ".agents/skills/outside/SKILL.md")
        try files.write("---\nname: deploy\ndescription: Of the user\n---\n", to: "home/.gemini/config/skills/deploy/SKILL.md")
        try files.write("No fields", to: "home/.gemini/config/skills/plain/SKILL.md")
        try files.write("---\nname: chart\n---\n", to: "home/.gemini/config/plugins/charts/skills/chart/SKILL.md")
        try files.write("---\nname: hidden\n---\n", to: "home/.gemini/config/plugins/off/skills/hidden/SKILL.md")
        try files.write(#"{"plugins":{"off":{"enabled":false}}}"#, to: "home/.gemini/config/config.json")

        let skills = SkillFinder.readAntigravitySkills(
            projectFolder: files.path("project/app"), homeFolder: files.path("home"))
        #expect(skills.map(\.name) == ["deploy", "plain", "chart"])
        #expect(skills.map(\.details) == ["Of the project", "", ""])
        #expect(skills.map(\.origin) == [.project, .personal, .plugin])
        #expect(plainPath(skills[0].file) == files.path("project/.agents/skills/deploy/SKILL.md"))
    }

    @Test func findsTheFilesOfClaudeSkills() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let paths = [
            "project/.claude/skills/deploy/SKILL.md",
            "home/.claude/commands/commit.md",
            "home/.claude/plugins/synced/me/grill-me/skills/grill-me/SKILL.md",
            "home/.claude/skills/synced/me/docs/SKILL.md",
            "tools/skills/pdf/SKILL.md"
        ]
        try files.write("", to: "project/.git/HEAD")
        for path in paths {
            try files.write("x", to: path)
        }
        try files.write(
            #"{"plugins":{"tools@shop":[{"installPath":"\#(files.path("tools"))"}]}}"#,
            to: "home/.claude/plugins/installed_plugins.json")

        let finder = ClaudeSkillFiles(projectFolder: files.path("project"), homeFolder: files.path("home"))
        let found = [
            finder.find(name: "deploy", origin: .project),
            finder.find(name: "commit", origin: .personal),
            finder.find(name: "grill-me:grill-me", origin: .account),
            finder.find(name: "anthropic-skills:docs", origin: .account),
            finder.find(name: "tools:pdf", origin: .plugin)
        ]
        #expect(found.map { plainPath($0) } == paths.map { files.path($0) })
        #expect(finder.find(name: "deploy", origin: .personal) == nil)
        #expect(finder.find(name: "other:pdf", origin: .plugin) == nil)
    }

    @Test func readsLongAndQuotedFields() {
        let text = """
            ---
            name: "release-notes"
            description: >-
              Writes the notes.
              Use it for: releases.
            other: 'yes'
            ---
            name: not a field
            """
        #expect(SkillFile.instructions(in: text) == "name: not a field")
        #expect(SkillFile.instructions(in: "Only text") == "Only text")
        #expect(SkillFile.fields(in: text) == [
            "name": "release-notes", "description": "Writes the notes. Use it for: releases.", "other": "yes"
        ])
    }
}

@Suite struct SkillUseTests {
    private let grillMe = Skill(name: "tools:grill-me", details: "", origin: .account, harness: .claudeCode, file: "/x/SKILL.md")
    private let design = Skill(name: "design", details: "", origin: .personal, harness: .codex, file: "/y/SKILL.md")

    @Test func offersTheSkillsOfAllAgents() {
        let ownGrillMe = Skill(name: "grill-me", details: "", origin: .personal, harness: .codex)
        let withoutFile = Skill(name: "lost", details: "", origin: .other, harness: .claudeCode)
        let all = [grillMe, withoutFile, design, ownGrillMe]
        #expect(SkillUse.skills(for: .claudeCode, from: all) == [grillMe, withoutFile, design])
        #expect(SkillUse.skills(for: .codex, from: all) == [design, ownGrillMe])
        #expect(SkillUse.skills(for: .antigravity, from: all) == [grillMe, design])
        #expect(SkillUse.suggestions(for: "/GR", from: all) == [grillMe, ownGrillMe])
        #expect(SkillUse.suggestions(for: "/grill-me ", from: all).isEmpty)
        #expect(SkillUse.suggestions(for: "", from: all).isEmpty)
    }

    @Test func letsAnAgentStartItsOwnSkill() throws {
        let all = [grillMe, design]
        #expect(try SkillUse.prepare("/grill-me about this", for: .claudeCode, from: all) == "/tools:grill-me about this")
        #expect(try SkillUse.prepare("/design", for: .codex, from: all) == "$design")
    }

    @Test func givesTheInstructionsToOtherAgents() throws {
        let files = try TestFiles()
        defer { files.remove() }
        try files.write("---\nname: notes\n---\nWrite notes for $ARGUMENTS.", to: "notes/SKILL.md")
        let notes = Skill(
            name: "notes", details: "", origin: .personal, harness: .claudeCode, file: files.path("notes/SKILL.md"))
        for harness in [HarnessKind.codex, .antigravity] {
            let message = try SkillUse.prepare("/notes version 2\nin Dutch", for: harness, from: [notes])
            #expect(message.contains("<skill>\nWrite notes for version 2\nin Dutch.\n</skill>"))
            #expect(message.contains("are in " + files.path("notes")))
            #expect(message.hasSuffix("My request: version 2\nin Dutch"))
            #expect(!message.contains("name: notes"))
        }
        // The file of this one does not exist.
        #expect(throws: CrosscodeError.self) {
            try SkillUse.prepare("/grill-me", for: .codex, from: [grillMe])
        }
    }

    @Test func leavesOtherMessagesAlone() throws {
        for message in ["/compact", "/Users/me/design is wrong", "hello /design", "/", ""] {
            #expect(try SkillUse.prepare(message, for: .claudeCode, from: [grillMe, design]) == message)
        }
        #expect(!SkillUse.mayUseSkill("/Users/me"))
    }
}

@Suite struct SkillTextTests {
    private let example = """
        ---
        name: notes
        description: >-
          Writes the notes.
          Use it often.
        allowed-tools: Read
        ---

        Read the commits.

        """

    @Test func changesOnePartAndKeepsTheRest() {
        var text = SkillText(example)
        #expect(text.details == "Writes the notes. Use it often.")
        text.details = "New"
        text.name = "release-notes"
        text.instructions += "\nMore\n"
        #expect(text.wholeFile == """
            ---
            name: release-notes
            description: New
            allowed-tools: Read
            ---

            Read the commits.

            More

            """)
    }

    /// Otherwise the text would jump while the user types.
    @Test(arguments: [
        "", " ", "a ", " a", "a: b", "say \"hi\"", "C:\\new", "# x", "true", "12", "two\nlines", "it's", "'a'", "é 🎉", "\"", "- a", "a\n"
    ])
    func givesBackExactlyWhatWasTyped(typedText: String) {
        for start in ["", "No fields", example] {
            var text = SkillText(start)
            text.details = typedText
            text.instructions = typedText
            text.name = typedText
            #expect(text.details == typedText)
            #expect(text.name == typedText)
            #expect(text.instructions == typedText)
        }
    }

    @Test func settingTheSameValueChangesNothing() {
        var text = SkillText(example)
        text.name = text.name
        text.details = text.details
        text.instructions = text.instructions
        #expect(text == SkillText(example))
    }

    @Test func readsQuotes() {
        let text = SkillText("---\nname: 'it''s'\ndescription: \"a \\\"b\\\"\n  c\"\n---\nx")
        #expect(text.name == "it's")
        #expect(text.details == "a \"b\" c")
        #expect(text.instructions == "x")
    }

    @Test(arguments: [
        ("Release Notes", "release-notes"), ("  a  --b_c ", "a-b-c"), ("Café!", "cafe"), ("../x", "x"), ("???", "")
    ])
    func cleansNames(typedName: String, expected: String) {
        #expect(SkillText.cleanName(typedName) == expected)
    }
}

@Suite struct SkillStorageTests {
    private func makeStorage(_ files: TestFiles) throws -> SkillStorage {
        try files.write("", to: "project/.git/HEAD")
        return SkillStorage(projectFolder: files.path("project"), homeFolder: files.path("home"))
    }

    private func makeText(_ name: String) -> SkillText {
        return SkillText("---\nname: \(name)\ndescription: Old\n---\n\nDo it\n")
    }

    /// Deletes for real, but does not leave anything in the user's Trash.
    private func delete(_ skill: Skill, from storage: SkillStorage) throws {
        if let placeInTrash = try storage.delete(skill) {
            try FileManager.default.removeItem(at: placeInTrash)
        }
    }

    private let agents = [HarnessKind.claudeCode, .codex, .antigravity]

    /// The paths of the skill in the folder of each agent.
    private func places(_ name: String, _ origin: Skill.Origin) -> [String] {
        if origin == .personal {
            return ["home/.agents", "home/.claude", "home/.gemini/config"].map { "\($0)/skills/\(name)" }
        }
        return ["project/.agents", "project/.claude"].map { "\($0)/skills/\(name)" }
    }

    @Test(arguments: [Skill.Origin.personal, .project])
    func createsRenamesAndDeletesForAllAgents(origin: Skill.Origin) throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        let skills = try storage.create(makeText("My Notes"), for: agents, origin: origin)
        #expect(skills.map { $0.harness } == agents)
        #expect(skills.allSatisfy { $0.name == "my-notes" && storage.isShared($0) })
        for place in places("my-notes", origin) {
            #expect(FileManager.default.fileExists(atPath: files.path(place + "/SKILL.md")))
        }
        #expect(throws: CrosscodeError.self) { try storage.create(makeText("my-notes"), for: agents, origin: origin) }

        // Also works from the link in the folder of one agent.
        var linkedSkill = skills[0]
        linkedSkill.file = files.path(places("my-notes", origin)[1] + "/SKILL.md")
        var document = try SkillDocument(skill: linkedSkill)
        document.text.name = "Other Notes"
        document.text.details = "New"
        try storage.save(&document)
        #expect(document.skill.name == "other-notes")
        for place in places("other-notes", origin) {
            #expect(try String(contentsOfFile: files.path(place + "/SKILL.md"), encoding: .utf8).contains("New"))
        }

        #expect(storage.deletion(of: document.skill)?.isLink == false)
        try delete(document.skill, from: storage)
        for place in places("my-notes", origin) + places("other-notes", origin) {
            #expect(throws: (any Error).self) { try FileManager.default.attributesOfItem(atPath: files.path(place)) }
        }
    }

    /// The project can be in another place on the Mac of a colleague.
    @Test func linksInAProjectStillWorkAfterMovingIt() throws {
        let files = try TestFiles()
        defer { files.remove() }
        _ = try makeStorage(files).create(makeText("notes"), for: agents, origin: .project)
        try FileManager.default.moveItem(atPath: files.path("project"), toPath: files.path("moved"))
        #expect(FileManager.default.fileExists(atPath: files.path("moved/.claude/skills/notes/SKILL.md")))
    }

    @Test func worksWhenTheWholeFolderIsALink() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        try files.write("", to: "home/.agents/skills/notes.txt")
        try files.write("", to: "home/.claude/settings.json")
        try FileManager.default.createSymbolicLink(
            atPath: files.path("home/.claude/skills"), withDestinationPath: files.path("home/.agents/skills"))
        let skill = try storage.create(makeText("notes"), for: agents, origin: .personal)[0]
        #expect(FileManager.default.fileExists(atPath: files.path("home/.claude/skills/notes/SKILL.md")))
        var document = try SkillDocument(skill: skill)
        document.text.name = "other"
        try storage.save(&document)
        #expect(FileManager.default.fileExists(atPath: files.path("home/.claude/skills/other/SKILL.md")))
        try delete(document.skill, from: storage)
        #expect(!FileManager.default.fileExists(atPath: files.path("home/.agents/skills/other")))
    }

    @Test func doesNotHideTheSkillOfOneAgent() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        try files.write("x", to: "home/.claude/skills/notes/SKILL.md")
        #expect(throws: CrosscodeError.self) { try storage.create(makeText("notes"), for: agents, origin: .personal) }
        #expect(!FileManager.default.fileExists(atPath: files.path("home/.agents/skills/notes")))
    }

    @Test func refusesIncompleteSkills() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        for text in ["", "---\nname: a\n---\nx", "---\nname: a\ndescription: b\n---\n", "---\nname: ?\ndescription: b\n---\nx"] {
            #expect(throws: CrosscodeError.self) {
                try storage.create(SkillText(text), for: agents, origin: .personal)
            }
        }
        #expect(!FileManager.default.fileExists(atPath: files.path("home/.agents")))
    }

    @Test func doesNotRenameToTheNameOfAnotherSkill() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        let first = try storage.create(makeText("first"), for: agents, origin: .personal)[0]
        _ = try storage.create(makeText("second"), for: agents, origin: .personal)
        var document = try SkillDocument(skill: first)
        document.text.name = "second"
        #expect(throws: CrosscodeError.self) { try storage.save(&document) }
        #expect(try SkillDocument(skill: first).text.name == "first")
    }

    @Test func copiesTheOtherFilesToo() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        try files.write("x", to: "home/.claude/skills/notes/SKILL.md")
        try files.write("echo", to: "home/.claude/skills/notes/scripts/run.sh")
        let file = files.path("home/.claude/skills/notes/SKILL.md")
        let source = Skill(name: "notes", details: "", origin: .personal, harness: .claudeCode, file: file)
        let copy = try storage.create(makeText("copy"), for: agents, origin: .personal, copying: source)[0]
        #expect(FileManager.default.fileExists(atPath: files.path("home/.agents/skills/copy/scripts/run.sh")))
        #expect(storage.deletion(of: copy)?.otherFileCount == 1)
    }

    /// Codex tells where a link leads to. Only the link may be deleted or renamed.
    @Test func leavesTheOriginalOfALinkAlone() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        try files.write(makeText("notes").wholeFile, to: "elsewhere/notes/SKILL.md")
        try files.write("", to: "home/.codex/skills/other.txt")
        try FileManager.default.createSymbolicLink(
            atPath: files.path("home/.codex/skills/notes"), withDestinationPath: files.path("elsewhere/notes"))
        let original = files.path("elsewhere/notes/SKILL.md")
        let skill = Skill(name: "notes", details: "", origin: .personal, harness: .codex, file: original)

        var document = try SkillDocument(skill: skill)
        document.text.name = "renamed"
        try storage.save(&document)
        #expect(FileManager.default.fileExists(atPath: files.path("home/.codex/skills/renamed/SKILL.md")))
        #expect(try String(contentsOfFile: original, encoding: .utf8).contains("name: renamed"))

        #expect(storage.deletion(of: document.skill)?.isLink == true)
        try delete(document.skill, from: storage)
        #expect(!FileManager.default.fileExists(atPath: files.path("home/.codex/skills/renamed")))
        #expect(FileManager.default.fileExists(atPath: original))
    }

    @Test func deletesOnlyTheUsersOwnSkills() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        try files.write("x", to: "elsewhere/SKILL.md")
        try files.write("x", to: "home/.claude/skills/synced/account/a/SKILL.md")
        for (origin, path) in [
            (Skill.Origin.personal, "elsewhere/SKILL.md"), (.account, "home/.claude/skills/synced/account/a/SKILL.md")
        ] {
            let skill = Skill(name: "a", details: "", origin: origin, harness: .claudeCode, file: files.path(path))
            #expect(storage.deletion(of: skill) == nil)
            #expect(throws: CrosscodeError.self) { try storage.delete(skill) }
            #expect(FileManager.default.fileExists(atPath: files.path(path)))
        }
    }

    /// Without this, a file directly in the folder would take all other skills with it.
    @Test func deletesOnlyTheFileWhenItHasNoFolder() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        for path in ["skills/SKILL.md", "commands/review.md"] {
            let file = files.path("home/.claude/" + path)
            try files.write("x", to: "home/.claude/" + path)
            let skill = Skill(name: "a", details: "", origin: .personal, harness: .claudeCode, file: file)
            #expect(plainPath(storage.deletion(of: skill)?.item) == plainPath(file))
        }
    }

    @Test func doesNotWriteOverChangesOfAnotherApp() throws {
        let files = try TestFiles()
        defer { files.remove() }
        let storage = try makeStorage(files)
        let skill = try storage.create(makeText("notes"), for: agents, origin: .personal)[0]
        var document = try SkillDocument(skill: skill)
        document.text.instructions = "mine"
        try files.write("theirs", to: "home/.agents/skills/notes/SKILL.md")
        #expect(throws: SkillDocument.OtherVersionError.self) { try storage.save(&document) }
        #expect(document.hasUnsavedEdits)
        try storage.save(&document, replacesOtherVersion: true)
        #expect(try SkillDocument(skill: skill).text.instructions == "mine")
    }

    @Test func findsClaudeSkillsInFoldersWithAnotherName() throws {
        let files = try TestFiles()
        defer { files.remove() }
        try files.write(makeText("release-notes").wholeFile, to: "home/.claude/skills/notes/SKILL.md")
        let finder = ClaudeSkillFiles(projectFolder: files.path("project"), homeFolder: files.path("home"))
        let file = finder.find(name: "release-notes", origin: .personal)
        #expect(plainPath(file) == plainPath(files.path("home/.claude/skills/notes/SKILL.md")))
    }
}

/// macOS has two names for its temporary folder: "/var" and "/private/var". This always gives the first.
private func plainPath(_ path: String?) -> String? {
    guard let path else {
        return nil
    }
    return URL(fileURLWithPath: path).resolvingSymlinksInPath().path
}

/// A temporary folder with files for one test.
private struct TestFiles {
    private let root: URL

    init() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    func path(_ path: String) -> String {
        return root.appendingPathComponent(path).path
    }

    func write(_ text: String, to path: String) throws {
        let file = root.appendingPathComponent(path)
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.write(to: file, atomically: true, encoding: .utf8)
    }

    func remove() {
        try? FileManager.default.removeItem(at: root)
    }
}

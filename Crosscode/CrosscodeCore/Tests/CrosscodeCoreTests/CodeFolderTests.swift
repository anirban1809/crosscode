import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct CodeFolderTests {
    private func makeFolder(usesGit: Bool) async throws -> (code: CodeFolder, url: URL) {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        let files = [
            "src/list view:1.ts": "let Order = 1\n\torder(ü)\n",
            "src/deep/other.ts": "nothing\r\nORDER here\r\n",
            "readme.md": "An order\n",
            ".gitignore": "*.log\n",
            "debug.log": "order\n",
            "node_modules/x/index.js": "order\n"
        ]
        for (path, text) in files {
            let file = url.appendingPathComponent(path)
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try text.write(to: file, atomically: true, encoding: .utf8)
        }
        try Data([1, 0, 2]).write(to: url.appendingPathComponent("picture.dat"))
        if usesGit {
            try "*.log\nnode_modules/\n".write(to: url.appendingPathComponent(".gitignore"), atomically: true, encoding: .utf8)
            try await Git(folder: url.path).run(["init", "--quiet"])
        }
        return (CodeFolder(folder: url.path, usesGit: usesGit), url)
    }

    @Test(arguments: [true, false]) func searchesFiles(usesGit: Bool) async throws {
        let (code, url) = try await makeFolder(usesGit: usesGit)
        defer { try? FileManager.default.removeItem(at: url) }

        let files = try await code.files()
        #expect(files.contains("src/list view:1.ts") && files.contains("src/deep/other.ts"))
        #expect(!files.contains("debug.log") && !files.contains("node_modules/x/index.js"))

        let matches = try await code.search("order", matchesCase: false)
        #expect(Set(matches.map(\.path)) == ["src/list view:1.ts", "src/deep/other.ts", "readme.md"])
        let listMatches = matches.first { $0.path == "src/list view:1.ts" }?.matches
        #expect(listMatches == [.init(lineNumber: 1, text: "let Order = 1"), .init(lineNumber: 2, text: "order(ü)")])

        #expect(try await code.search("ORDER", matchesCase: true).map(\.path) == ["src/deep/other.ts"])
        #expect(try await code.search("not in any file", matchesCase: false).isEmpty)
        // Signs with a meaning in search patterns, and text that looks like an option.
        #expect(try await code.search("order(", matchesCase: false).count == 1)
        #expect(try await code.search("--help", matchesCase: false).isEmpty)
        // Without git, searching leaves nothing behind in the folder.
        #expect(FileManager.default.fileExists(atPath: url.path + "/.git") == usesGit)
    }

    @Test func opensOnlyTextInsideTheProject() async throws {
        let (code, url) = try await makeFolder(usesGit: false)
        defer { try? FileManager.default.removeItem(at: url) }
        #expect(try code.open("src/deep/other.ts").lines == ["nothing", "ORDER here"])
        #expect(throws: CrosscodeError.self) { try code.open("picture.dat") }
        #expect(throws: CrosscodeError.self) { try code.open("src") }
        #expect(throws: CrosscodeError.self) { try code.open("gone.ts") }
        #expect(throws: CrosscodeError.self) { try code.open("../outside.ts") }
        try FileManager.default.createSymbolicLink(atPath: url.path + "/link", withDestinationPath: "/etc/hosts")
        #expect(throws: CrosscodeError.self) { try code.open("link") }
    }

    @Test func seesEditsThatAreNotCommitted() async throws {
        let (code, url) = try await makeFolder(usesGit: true)
        defer { try? FileManager.default.removeItem(at: url) }
        let git = Git(folder: url.path)
        try await git.run(["add", "--all"])
        try await git.run([
            "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "--quiet", "--message", "Start"
        ])
        #expect(await code.hasUncommittedEdits("readme.md") == false)
        try "New\n".write(to: url.appendingPathComponent("readme.md"), atomically: true, encoding: .utf8)
        #expect(await code.hasUncommittedEdits("readme.md"))
        #expect(await code.hasUncommittedEdits("src/list view:1.ts") == false)
    }

    @Test func findsChangesSinceTheLastCommit() async throws {
        let (code, url) = try await makeFolder(usesGit: true)
        defer { try? FileManager.default.removeItem(at: url) }
        // Before the first commit, every file is new.
        #expect(try await code.changes().ofFile("readme.md") == .added)

        let git = Git(folder: url.path)
        try await git.run(["add", "--all"])
        try await git.run([
            "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "--quiet", "--message", "Start"
        ])
        #expect(try await code.changes() == FileChanges())

        try "New\n".write(to: url.appendingPathComponent("src/list view:1.ts"), atomically: true, encoding: .utf8)
        try "New\n".write(to: url.appendingPathComponent("src/deep/caf\u{E9}.ts"), atomically: true, encoding: .utf8)
        try "New\n".write(to: url.appendingPathComponent("ready.ts"), atomically: true, encoding: .utf8)
        try await git.run(["add", "ready.ts"])
        try FileManager.default.removeItem(at: url.appendingPathComponent("readme.md"))

        let changes = try await code.changes()
        #expect(changes == FileChanges([
            "src/list view:1.ts": .edited, "src/deep/caf\u{E9}.ts": .added, "ready.ts": .added, "readme.md": .deleted
        ]))
        #expect(changes.ofFile("src/deep/other.ts") == nil)

        // A project can be a folder inside a repository. Its paths then start at that folder.
        let innerCode = CodeFolder(folder: url.path + "/src", usesGit: true)
        #expect(try await innerCode.changes() == FileChanges(["list view:1.ts": .edited, "deep/caf\u{E9}.ts": .added]))
        #expect(try await CodeFolder(folder: url.path, usesGit: false).changes() == FileChanges())
    }

    @Test func readsConflicts() {
        let changes = FileChanges.parse("UU a.ts\0AA b.ts\0DU c.ts\0MM d.ts\0AM e.ts\0", projectPath: "")
        #expect(changes == FileChanges([
            "a.ts": .conflicted, "b.ts": .conflicted, "c.ts": .conflicted, "d.ts": .edited, "e.ts": .added
        ]))
    }

    @Test func combinesTheChangesInsideAFolder() {
        let changes = FileChanges([
            "new/deep/one.ts": .added, "new/two.ts": .added,
            "mixed/one.ts": .added, "mixed/two.ts": .deleted,
            "merge/one.ts": .edited, "merge/two.ts": .conflicted, "top.ts": .edited
        ])
        #expect(changes.insideFolder("new") == .added)
        #expect(changes.insideFolder("new/deep") == .added)
        #expect(changes.insideFolder("mixed") == .edited)
        #expect(changes.insideFolder("merge") == .conflicted)
        #expect(changes.insideFolder("other") == nil)
    }

    @Test func describesSelectedLines() {
        let file = CodeFile(path: "a.md", text: "one\n```\ntwo\n```\nfive\n")
        #expect(file.lines.count == 5)
        #expect(file.selection(1...1).explanationForAgent == "The user selected line 1 of a.md.\n\n```\none\n```")
        #expect(file.selection(2...4).explanationForAgent.contains("lines 2 to 4 of a.md.\n\n````\n```\ntwo\n```\n````"))
        #expect(file.selection(4...99).lastLine == 5)
        let items = [ChatItem(.code(file.selection(1...1))), ChatItem(.user("Why?"))]
        #expect(items.transcript(maxCharacters: 1_000).contains("selected line 1"))
    }

    @Test func describesTheOpenFile() {
        let file = OpenFile(path: "a.md", text: "one\n```\ntwo")
        let sameAsCopy = file.explanationForAgent(hasUncommittedEdits: false, wasSentBefore: false)
        #expect(sameAsCopy == "The user has a.md open, and selected nothing in it.")

        // The agent can't see these edits, so it gets the text, but only once.
        let edited = file.explanationForAgent(hasUncommittedEdits: true, wasSentBefore: false)
        #expect(edited.hasSuffix("This is the user's version:\n\n````\none\n```\ntwo\n````"))
        let editedAndSent = file.explanationForAgent(hasUncommittedEdits: true, wasSentBefore: true)
        #expect(editedAndSent.contains("not in your copy"))
        #expect(!editedAndSent.contains("two"))

        let longFile = OpenFile(path: "a.md", text: String(repeating: "x", count: 40_001))
        let tooLong = longFile.explanationForAgent(hasUncommittedEdits: true, wasSentBefore: false)
        #expect(tooLong.hasSuffix("It is too long to repeat here."))
        // The agent never got the text, so the next message must not say that it did.
        #expect(longFile.explanationForAgent(hasUncommittedEdits: true, wasSentBefore: true) == tooLong)
    }

    @Test func remembersTheFileOfAConversation() throws {
        let selection = CodeFile(path: "a.md", text: "one\n").selection(1...1)
        var items = [ChatItem(.user("Hello"))]
        #expect(items.latestFilePath == nil)
        items.append(ChatItem(.code(selection)))
        #expect(items.latestFilePath == "a.md")
        items += [ChatItem(.openFile("b.md")), ChatItem(.user("Why?"))]
        #expect(items.latestFilePath == "b.md")
        #expect(items.transcript(maxCharacters: 1_000).contains("The user had b.md open."))

        let saved = try JSONEncoder().encode(items)
        #expect(try JSONDecoder().decode([ChatItem].self, from: saved) == items)
    }

    @Test func knowsWhichViewASessionStartedIn() throws {
        var session = ChatSession(
            title: "Why?", projectID: UUID(), environmentID: nil, agent: AgentChoice(harness: .codex), mode: .ask)
        #expect(!session.isCodeThread)

        // Earlier versions did not save the view, so selected lines at the start have to tell it.
        let file = CodeFile(path: "a.md", text: "one\n")
        session.items = [ChatItem(.code(file.selection(1...1))), ChatItem(.user("Why?"))]
        let saved = try JSONEncoder().encode(session)
        #expect(!String(decoding: saved, as: UTF8.self).contains("startedInCodeView"))
        #expect(try JSONDecoder().decode(ChatSession.self, from: saved).isCodeThread)

        // A question about the whole project has no selected lines.
        session.items = [ChatItem(.user("Why?"))]
        session.startedInCodeView = true
        let savedAgain = try JSONEncoder().encode(session)
        #expect(try JSONDecoder().decode(ChatSession.self, from: savedAgain).isCodeThread)
    }

    @Test func arrangesFilesInFolders() {
        let tree = FileTree(files: ["a/b/one.ts", "a/two.ts", "c.ts"])
        #expect(tree.rows(openFolders: []).map(\.path) == ["a", "c.ts"])
        let openRows = tree.rows(openFolders: ["a", "a/b"])
        #expect(openRows.map(\.path) == ["a", "a/b", "a/b/one.ts", "a/two.ts", "c.ts"])
        #expect(openRows.map(\.depth) == [0, 1, 2, 1, 0])
        #expect(FileTree.folders(above: "a/b/one.ts") == ["a/b", "a"])
    }

    @Test func shortensLongLines() {
        let line = String(repeating: "x", count: 5_000) + "Needle" + String(repeating: "y", count: 5_000)
        let short = CodeFolder.shorten(line, around: "needle", matchesCase: false)
        #expect(short.count < 250 && short.contains("Needle") && short.hasPrefix("..."))
    }
}

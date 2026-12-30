import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct LanguageServerAnswerTests {
    private func read(_ json: String) throws -> Any {
        return try JSONSerialization.jsonObject(with: Data(json.utf8), options: .fragmentsAllowed)
    }

    @Test func putsMessagesTogether() {
        let bytes = MessageSplitter.pack(Data("{\"a\":\"ü\"}".utf8)) + MessageSplitter.pack(Data("{}".utf8))
        var splitter = MessageSplitter()
        var messages: [String] = []
        // One byte at a time is the hardest case.
        for byte in bytes {
            for message in splitter.add(Data([byte])) {
                messages.append(String(decoding: message, as: UTF8.self))
            }
        }
        #expect(messages == ["{\"a\":\"ü\"}", "{}"])
        var secondSplitter = MessageSplitter()
        #expect(secondSplitter.add(bytes).count == 2)
    }

    @Test func readsCompletions() throws {
        let range = "{\"start\":{\"line\":1,\"character\":2},\"end\":{\"line\":1,\"character\":4}}"
        let json = try read("""
            {"isIncomplete":true,"items":[
              {"label":"readAll","sortText":"2","detail":"func()"},
              {"label":" Print","sortText":"1","filterText":"Print","textEdit":{"range":\(range),"newText":"Print()"}},
              {"label":"loop","sortText":"3","insertTextFormat":2,"insertText":"for ${1:x} in"}
            ]}
            """)
        let completions = Completion.list(json)
        #expect(completions.map(\.label) == ["Print", "readAll", "loop"])
        #expect(completions.map(\.newText) == ["Print()", "readAll", "loop"])
        #expect(completions[0].range?.end == TextPosition(line: 1, character: 4))
        #expect(Completion.matching("rdall", in: completions).map(\.label) == ["readAll"])
        #expect(Completion.matching("", in: completions).count == 3)
        #expect(Completion.matching("x", in: completions).isEmpty)
        #expect(Completion.list(NSNull()).isEmpty)
    }

    @Test func readsOtherAnswers() throws {
        #expect(HoverText.read(try read("\"text\"")) == "text")
        #expect(HoverText.read(try read("{\"kind\":\"markdown\",\"value\":\"**a**\"}")) == "**a**")
        #expect(HoverText.read(try read("[{\"language\":\"go\",\"value\":\"x\"},\"\",\"y\"]")) == "```go\nx\n```\n\ny")
        #expect(HoverText.read(nil) == "")

        let range = "{\"start\":{\"line\":0,\"character\":0},\"end\":{\"line\":0,\"character\":1}}"
        let place = try read("[{\"uri\":\"file:///a%20b/c.go\",\"range\":\(range)}]")
        #expect(CodeLocation.first(in: place)?.file == "/a b/c.go")
        #expect(CodeLocation.first(in: NSNull()) == nil)

        let hint = try read("{\"range\":\(range),\"message\":\"m\",\"severity\":4}") as? JSONObject
        #expect(CodeProblem(try #require(hint)) == nil)
    }

    @Test func findsTheServerAndItsFolder() throws {
        #expect(LanguageServerKind.find(forPath: "src/App.TSX")?.languageID(forPath: "App.tsx") == "typescriptreact")
        #expect(LanguageServerKind.find(forPath: "notes.txt") == nil)

        let url = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: url) }
        try FileManager.default.createDirectory(atPath: url.path + "/core/src", withIntermediateDirectories: true)
        try Data().write(to: url.appendingPathComponent("core/Cargo.toml"))
        let rust = try #require(LanguageServerKind.find(forPath: "a.rs"))
        #expect(rust.rootFolder(forPath: "core/src/a.rs", projectFolder: url.path) == url.path + "/core")
        #expect(rust.rootFolder(forPath: "a.rs", projectFolder: url.path) == url.path)
    }
}

/// None of these run a real install command.
@Suite struct LanguageServerInstallTests {
    private func makeFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-servers-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    private func makeProgram(_ name: String, _ script: String, in folder: URL) throws -> String {
        let file = folder.appendingPathComponent(name)
        try Data("#!/bin/sh\n\(script)\n".utf8).write(to: file)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
        return file.path
    }

    /// Rust puts a link named "rust-analyzer" on the Mac, even when the server itself is missing.
    @Test(arguments: [0, 1]) func seesThroughTheRustStandIn(exitCode: Int) async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let rustup = try makeProgram("rustup", "[ \"$1 $2\" = 'which rust-analyzer' ] && exit \(exitCode); exit 9", in: folder)
        let standIn = folder.path + "/rust-analyzer"
        try FileManager.default.createSymbolicLink(atPath: standIn, withDestinationPath: rustup)
        let isInstalled = await LanguageServerKind.isReallyInstalled(standIn, rootFolder: folder.path)
        #expect(isInstalled == (exitCode == 0))
        // Another program in the same folder is not a stand-in.
        let other = try makeProgram("gopls", "exit 1", in: folder)
        #expect(await LanguageServerKind.isReallyInstalled(other, rootFolder: folder.path))
    }

    @Test func listsOnlyInstalledServers() async throws {
        // Every Mac has "sh", so it takes the place of a server that is installed.
        var installed = try #require(LanguageServerKind.find(forPath: "a.go"))
        installed.commands = [
            LanguageServerKind.Command(program: "crosscode-missing-server"),
            LanguageServerKind.Command(program: "sh")
        ]
        var missing = try #require(LanguageServerKind.find(forPath: "a.py"))
        missing.commands = [LanguageServerKind.Command(program: "crosscode-missing-server")]

        let servers = await LanguageServerKind.findInstalled(from: [missing, installed])
        let pathOfSh = try #require(ToolFinder.shared.path(of: "sh"))
        #expect(servers == [InstalledLanguageServer(name: "sh", languageName: "Go", path: pathOfSh)])
    }

    @Test func keepsServersAwayFromOtherPrograms() throws {
        for language in ["a.ts", "a.py", "a.go"] {
            let kind = try #require(LanguageServerKind.find(forPath: language))
            #expect(kind.installation.command.contains("'\(LanguageServerKind.ownFolder)'"))
        }
    }

    /// The settings of a project must not change what gets downloaded.
    @Test func onlyRustInstallsInsideTheProject() throws {
        for kind in LanguageServerKind.all {
            let folder = InstallRecipe.official(for: kind, rootFolder: "/project").folder
            #expect(folder == (kind.languageName == "Rust" ? "/project" : NSHomeDirectory()))
        }
    }
}

/// Talks to real servers. Each test only runs when its server is on this Mac.
@Suite(.serialized) @MainActor struct RealLanguageServerTests {
    private nonisolated static let hasGopls = ToolFinder.shared.path(of: "gopls") != nil

    private func makeGoProject(_ code: String) throws -> URL {
        let url = FileManager.default.temporaryDirectory.resolvingSymlinksInPath()
            .appendingPathComponent("crosscode test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        try Data("module example.com/test\n\ngo 1.21\n".utf8).write(to: url.appendingPathComponent("go.mod"))
        try Data(code.utf8).write(to: url.appendingPathComponent("main.go"))
        return url
    }

    @Test(.enabled(if: hasGopls)) func helpsWithGo() async throws {
        let code = "package main\n\nfunc greet() string { return \"hi\" }\n\nfunc main() {\n\tprintln(greet())\n}\n"
        let url = try makeGoProject(code)
        defer { try? FileManager.default.removeItem(at: url) }
        let path = url.path + "/main.go"

        let kind = try #require(LanguageServerKind.find(forPath: path))
        let program = try #require(ToolFinder.shared.path(of: "gopls"))
        let server = LanguageServer(kind: kind, command: kind.commands[0], program: program, rootFolder: url.path)
        defer { server.stop() }
        var problems: [CodeProblem] = []
        server.onProblems = { problemPath, newProblems in
            if problemPath == path {
                problems = newProblems
            }
        }
        try await server.waitUntilReady()
        server.open(path, text: code)

        let callOfGreet = TextPosition(line: 5, character: 11)
        #expect(try await server.hover(in: path, at: callOfGreet).contains("func greet() string"))
        let definition = try await server.definition(in: path, at: callOfGreet)
        #expect(definition?.file == path && definition?.range.start.line == 2)

        // An edit that is not saved. It has a mistake, and asks for a name from a package that is not imported yet.
        let edited = code.replacingOccurrences(of: "\tprintln(greet())", with: "\tgreet(1)\n\tstrings.ToUpp")
        server.change(path, text: edited)
        let completions = try await server.completions(in: path, at: TextPosition(line: 6, character: 14), typed: "p")
        let toUpper = try #require(completions.first { $0.label == "ToUpper" })
        let otherEdits = try await server.otherEdits(for: toUpper)
        #expect(otherEdits.contains { $0.newText.contains("\"strings\"") })

        for _ in 0..<100 where !problems.contains(where: { $0.lineNumber == 6 }) {
            try await Task.sleep(for: .milliseconds(100))
        }
        #expect(problems.contains { $0.lineNumber == 6 && $0.severity == .error })
    }

    @Test(arguments: [
        "echo 'not installed' >&2; exit 1",
        // The messages end before the error arrives.
        "exec 1>&-; sleep 0.2; echo 'not installed' >&2; exit 1",
        // Another program keeps the error output open after the server has stopped.
        "sleep 20 >/dev/null & echo 'not installed' >&2; exit 1"
    ])
    func tellsWhyAServerStopped(script: String) async throws {
        let kind = try #require(LanguageServerKind.find(forPath: "a.go"))
        let command = LanguageServerKind.Command(program: "sh", arguments: ["-c", script])
        let server = LanguageServer(kind: kind, command: command, program: "/bin/sh", rootFolder: "/tmp")
        await #expect(throws: CrosscodeError("sh stopped: not installed")) { try await server.waitUntilReady() }
    }
}

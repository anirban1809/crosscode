import Foundation
import Testing
@testable import CrosscodeCore

/// None of these run a real install command.
@Suite struct DeveloperToolTests {
    private func makeFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-tools-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    private func names(_ tools: [DeveloperTool]) -> [String] { return tools.map(\.name) }

    // MARK: Finding tools

    @Test func readsVersions() {
        #expect(DeveloperTool.readVersion("go version go1.27.5 darwin/arm64") == "1.27.5")
        #expect(DeveloperTool.readVersion("openjdk version \"25\" 2025-09-16") == "25")
        #expect(DeveloperTool.readVersion("git version 2.50.1 (Apple Git-155)") == "2.50.1")
        #expect(DeveloperTool.readVersion("no number") == "")
    }

    @Test func seesWhichLanguagesAProjectUses() throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        #expect(DeveloperTool.languages(ofProjectAt: folder.path).isEmpty)
        for file in ["go.mod", "package.json", "Shop.csproj", "notes.txt"] {
            try Data().write(to: folder.appendingPathComponent(file))
        }
        #expect(names(DeveloperTool.languages(ofProjectAt: folder.path)) == ["Go", ".NET", "Node.js"])
        #expect(DeveloperTool.languages(ofProjectAt: folder.path + "/missing").isEmpty)
    }

    @Test func findsOnlyToolsThatWork() async throws {
        var working = DeveloperTool.git
        working.name = "Working"
        // Every Mac has these programs. They take the place of a tool that works and one that is broken.
        working.programs = ["bash"]
        var broken = DeveloperTool.git
        broken.name = "Broken"
        broken.programs = ["false"]
        var missing = DeveloperTool.git
        missing.name = "Missing"
        missing.programs = ["crosscode-missing-tool"]

        let found = await DeveloperTool.findInstalled(from: [working, broken, missing])
        #expect(Array(found.keys) == ["Working"])
        #expect(found["Working"]?.version.isEmpty == false)
    }

    @Test func knowsWhatBringsANeededProgram() throws {
        for server in LanguageServerKind.all {
            guard let neededProgram = server.installation.neededProgram, neededProgram.program != "brew" else {
                continue
            }
            #expect(neededProgram.tool != nil, "Nothing brings \(neededProgram.program).")
        }
        let page = try #require(URL(string: "https://example.com"))
        #expect(NeededProgram(program: "npm", name: "Node.js", page: page).tool?.name == "Node.js")
        #expect(NeededProgram(program: "brew", name: "Homebrew", page: page).tool == nil)
        // A name that is wrong would hide the offer to add the server.
        for tool in DeveloperTool.all where tool.serverLanguage != nil {
            #expect(tool.languageServer != nil, "\(tool.name) has no such language server.")
        }
    }

    // MARK: Install commands

    @Test(arguments: DeveloperTool.all) func installCommandCanBeRead(tool: DeveloperTool) async throws {
        // With "-n", bash only checks the command and does not run it.
        let request = CommandRequest(program: "/bin/bash", arguments: ["-n", "-c", tool.installation.command], folder: "/tmp")
        let result = try await CommandRunner.run(request)
        #expect(result.exitCode == 0, "\(result.errorOutput)")
    }

    /// Packs a small program the way Go and Node.js do, with everything inside one folder.
    private func makeDownload(in folder: URL) async throws -> String {
        let script = """
            mkdir -p tool-1.0/bin && printf '#!/bin/sh\\necho 1.0\\n' > tool-1.0/bin/tool &&
            chmod +x tool-1.0/bin/tool && tar -czf tool.tar.gz tool-1.0
            """
        let result = try await CommandRunner.run(
            CommandRequest(program: "/bin/bash", arguments: ["-c", script], folder: folder.path))
        #expect(result.exitCode == 0)
        return "file://" + folder.path + "/tool.tar.gz"
    }

    private func install(_ command: String) async throws {
        let recipe = InstallRecipe(
            target: .harness(.codex), command: command, instructionsPage: URL(string: "https://example.com")!)
        try await ProgramInstaller.install(recipe, onOutput: { _ in })
    }

    @Test func aFailedDownloadKeepsTheEarlierVersion() async throws {
        let folder = try makeFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let address = try await makeDownload(in: folder)
        let target = folder.path + "/it's here/tool"

        try await install(DeveloperTool.download(address, into: target))
        #expect(FileManager.default.isExecutableFile(atPath: target + "/bin/tool"))
        #expect(!FileManager.default.fileExists(atPath: target + ".new"))

        await #expect(throws: CrosscodeError.self) {
            try await install(DeveloperTool.download(address + ".missing", into: target))
        }
        #expect(FileManager.default.isExecutableFile(atPath: target + "/bin/tool"))
        // Trying again replaces it.
        try await install(DeveloperTool.download(address, into: target))
        #expect(FileManager.default.isExecutableFile(atPath: target + "/bin/tool"))
    }
}

/// These never touch the settings of the user who runs the tests.
@Suite struct TerminalSettingsTests {
    private let home: URL
    private let setup: DeveloperTool.Setup

    init() throws {
        home = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-home-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        setup = DeveloperTool.Setup(
            program: home.path + "/tool/tool", searchFolders: [home.path + "/it's a tool"], variables: ["TOOL_HOME": "a $b"])
    }

    private func settings(shell: String) -> TerminalSettings {
        return TerminalSettings(home: home.path, ownFolder: home.path + "/own", shell: shell)
    }

    private func read(_ file: String) throws -> String {
        return try String(contentsOf: home.appendingPathComponent(file), encoding: .utf8)
    }

    /// Asks a shell that reads the changed settings.
    private func runInShell(_ shell: String, _ command: String) async throws -> String {
        let request = CommandRequest(
            program: shell, arguments: ["-l", "-c", command], folder: home.path,
            extraEnvironment: ["HOME": home.path, "ZDOTDIR": home.path])
        return try await CommandRunner.run(request).output.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    @Test(arguments: ["/bin/zsh", "/bin/bash"]) func aNewTerminalFindsTheTool(shell: String) async throws {
        defer { try? FileManager.default.removeItem(at: home) }
        try settings(shell: shell).save([setup])
        #expect(try await runInShell(shell, "echo \"$TOOL_HOME\"") == "a $b")
        let path = try await runInShell(shell, "echo \"$PATH\"")
        #expect(path.hasPrefix(home.path + "/it's a tool:"))
    }

    @Test func keepsWhatTheUserWrote() throws {
        defer { try? FileManager.default.removeItem(at: home) }
        // Many people keep their settings elsewhere, with a link to them.
        let realFile = home.appendingPathComponent("my-settings")
        try Data("export MINE=1".utf8).write(to: realFile)
        try FileManager.default.createSymbolicLink(
            at: home.appendingPathComponent(".zprofile"), withDestinationURL: realFile)

        try settings(shell: "/bin/zsh").save([setup])
        let text = try read("my-settings")
        #expect(text.hasPrefix("export MINE=1\n"))
        #expect(text.contains("/own/terminal-settings.sh"))
        // The line is there already, so a second tool changes nothing in this file.
        try settings(shell: "/bin/zsh").save([setup, setup])
        #expect(try read("my-settings") == text)
    }

    @Test func choosesTheFileThatTheShellReads() throws {
        defer { try? FileManager.default.removeItem(at: home) }
        #expect(settings(shell: "/bin/bash").changedFile == home.path + "/.bash_profile")
        try Data().write(to: home.appendingPathComponent(".profile"))
        #expect(settings(shell: "/bin/bash").changedFile == home.path + "/.profile")
        #expect(settings(shell: "/opt/homebrew/bin/nu").changedFile == nil)

        try settings(shell: "/opt/homebrew/bin/fish").save([setup])
        let text = try read(".config/fish/conf.d/crosscode.fish")
        #expect(text.contains("set -gx TOOL_HOME 'a $b'"))
    }
}

import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct ProjectFinderTests {
    /// A made-up home folder, filled with the files that other agents would write.
    private func makeHome() async throws -> URL {
        // Not in the temporary folder, because projects in there are skipped on purpose.
        let home = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("crosscode-test-\(UUID().uuidString)").resolvingSymlinksInPath()
        for folder in ["code/shop/.claude/worktrees/calm-owl", "code/my notes", "code/robot", "code/web", "Documents/Codex/chat"] {
            try FileManager.default.createDirectory(at: home.appendingPathComponent(folder), withIntermediateDirectories: true)
        }
        let git = Git(folder: home.path + "/code/shop")
        try await git.run(["init", "--quiet"])
        try await git.run([
            "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "--quiet", "--allow-empty", "--message", "Start"
        ])
        return home
    }

    private func write(_ text: String, to path: String, in home: URL) throws {
        let file = home.appendingPathComponent(path)
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.write(to: file, atomically: true, encoding: .utf8)
    }

    @Test func findsProjectsOfAllAgents() async throws {
        let home = try await makeHome()
        defer { try? FileManager.default.removeItem(at: home) }
        let code = home.path + "/code"
        try write(#"{"projects":{"\#(code)/shop":{},"\#(code)/shop/.claude/worktrees/calm-owl":{},"\#(code)/gone":{},"\#(home.path)":{}}}"#, to: ".claude.json", in: home)
        try write(#"{"cwd":"\#(code)/shop/.claude/worktrees/calm-owl","originCwd":"\#(code)/shop","lastActivityAt":4000000000000}"#,
                  to: "Library/Application Support/Claude/claude-code-sessions/a/b/local_1.json", in: home)
        try write("model = \"x\"\n[projects.\"\(code)/my notes\"]\ntrust_level = \"trusted\"\n[projects.\"\(home.path)/Documents/Codex/chat\"]\n",
                  to: ".codex/config.toml", in: home)
        try write(#"{"folder":"file://\#(code)/web"}"#, to: "Library/Application Support/Cursor/User/workspaceStorage/1/workspace.json", in: home)
        try write(#"{"folder":"file://\#(code)/robot"}"#, to: "Library/Application Support/Antigravity/User/workspaceStorage/1/workspace.json", in: home)

        let found = await ProjectFinder(home: home).find()
        #expect(Set(found.map(\.project.name)) == ["shop", "my notes", "web", "robot"])
        // The shop was used last, and two agents know it.
        #expect(found.first?.project.name == "shop")
        #expect(found.first?.sources == [.claudeCode, .claudeDesktop])
        #expect(found.first?.project.usesGit == true)
        let notes = found.first { $0.project.name == "my notes" }
        #expect(notes?.sources == [.codex])
        #expect(notes?.project.usesGit == false)
        #expect(FileManager.default.fileExists(atPath: code + "/my notes/.git") == false)
    }

    @Test func findsEnvironments() async throws {
        let home = try await makeHome()
        defer { try? FileManager.default.removeItem(at: home) }
        let robot = "code/robot"
        try write(#"{"projects":{"\#(home.path)/\#(robot)":{}}}"#, to: ".claude.json", in: home)
        try write("{}", to: robot + "/package.json", in: home)
        try write(#"{"env":{"PORT":"1","MODE":"test"}}"#, to: robot + "/.claude/settings.json", in: home)
        try write(#"{"env":{"PORT":"2"}}"#, to: robot + "/.claude/settings.local.json", in: home)
        try write("name = \"No tests\"", to: robot + "/.codex/environments/other.toml", in: home)
        try write("""
            version = 1
            name = "Robot"

            [setup]
            script = '''
            npm ci
            npm run build
            '''

            [[actions]]
            name = "Run"
            icon = "run"
            command = "npm start"

            [[actions]]
            name = "Test"
            icon = "test"
            command = "npm run \\"all\\""
            """, to: robot + "/.codex/environments/environment.toml", in: home)

        let environments = try #require(await ProjectFinder(home: home).find().first?.project.environments)
        #expect(environments.map(\.name) == ["Default", "Robot"])
        #expect(environments[0].variableValues == ["PORT": "2", "MODE": "test"])
        #expect(environments[1].checkCommand == "npm run \"all\"")
    }
}

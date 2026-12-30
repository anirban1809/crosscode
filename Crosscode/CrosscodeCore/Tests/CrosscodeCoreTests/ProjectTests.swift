import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct ProjectTests {
    /// A folder with one file and no git, plus a storage folder for Crosscode's own files.
    private struct PlainFolder {
        let parent: URL
        let project: URL
        let storage: Storage

        init() throws {
            parent = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
            project = parent.appendingPathComponent("plain")
            storage = Storage(folder: parent.appendingPathComponent("home"))
            try FileManager.default.createDirectory(at: project, withIntermediateDirectories: true)
            try write("one\n", to: "notes.txt")
        }

        func write(_ text: String, to name: String) throws {
            try text.write(to: project.appendingPathComponent(name), atomically: true, encoding: .utf8)
        }

        func read(_ name: String) throws -> String {
            return try String(contentsOf: project.appendingPathComponent(name), encoding: .utf8)
        }

        func exists(_ name: String) -> Bool {
            return FileManager.default.fileExists(atPath: project.appendingPathComponent(name).path)
        }

        func remove() {
            try? FileManager.default.removeItem(at: parent)
        }
    }

    @Test func startsGitInAFolderWithFiles() async throws {
        let folder = try PlainFolder()
        defer { folder.remove() }
        try folder.write("SECRET=1\n", to: ".env")
        #expect(try await ProjectMaker.status(of: folder.project.path) == .doesNotUseGit)

        let project = try await ProjectMaker.openExisting(folder: folder.project.path, usesGit: true)
        #expect(project.usesGit)
        let committedFiles = try await Git(folder: project.folder).run(["ls-files"])
        #expect(committedFiles == ".gitignore\nnotes.txt\n")
        guard case .usesGit = try await ProjectMaker.status(of: folder.project.path) else {
            Issue.record("The folder should use git now")
            return
        }
        // Sessions can make their own copy right away.
        let workspace = try await Workspace.create(name: "Try", projectFolder: project.folder, storage: folder.storage)
        #expect(FileManager.default.fileExists(atPath: workspace.folder + "/notes.txt"))
    }

    @Test func worksWithoutGit() async throws {
        let folder = try PlainFolder()
        defer { folder.remove() }
        let project = try await ProjectMaker.openExisting(folder: folder.project.path, usesGit: false)
        #expect(project.usesGit == false)

        let workspace = try await Workspace.useFolder(of: project, storage: folder.storage)
        #expect(workspace.folder == folder.project.path)
        let worktree = try Worktree(workspace: workspace, storage: folder.storage)
        #expect(try await worktree.uncommittedDiff().isEmpty)

        try folder.write("two\n", to: "notes.txt")
        try folder.write("new\n", to: "extra.txt")
        #expect(try await worktree.uncommittedDiff().map(\.path) == ["extra.txt", "notes.txt"])
        try await worktree.reset(to: "HEAD")
        #expect(try folder.read("notes.txt") == "one\n")
        #expect(folder.exists("extra.txt") == false)

        try folder.write("three\n", to: "notes.txt")
        _ = try await worktree.commitAll(message: "Keep")
        // Opening the folder again must not start a new record.
        _ = try await Workspace.useFolder(of: project, storage: folder.storage)
        try await worktree.reset(to: "HEAD")
        #expect(try folder.read("notes.txt") == "three\n")

        // Nothing of git is left in the user's folder.
        #expect(folder.exists(".git") == false)
        #expect(folder.exists(".gitignore") == false)
    }

    @Test func leavesARepositoryWithoutCommitsAlone() async throws {
        let folder = try PlainFolder()
        defer { folder.remove() }
        try await Git(folder: folder.project.path).run(["init", "--quiet"])
        guard case .hasNoCommits = try await ProjectMaker.status(of: folder.project.path) else {
            Issue.record("The folder should have no commits")
            return
        }
        let project = try await ProjectMaker.openExisting(folder: folder.project.path, usesGit: false)
        let workspace = try await Workspace.useFolder(of: project, storage: folder.storage)
        try folder.write("two\n", to: "notes.txt")
        let worktree = try Worktree(workspace: workspace, storage: folder.storage)
        #expect(try await worktree.uncommittedDiff().map(\.path) == ["notes.txt"])
        try await worktree.reset(to: "HEAD")
        #expect(folder.exists(".git/HEAD"))
    }

    @Test func createsProjectsWithAndWithoutGit() async throws {
        let folder = try PlainFolder()
        defer { folder.remove() }
        let withGit = try await ProjectMaker.createNew(name: "with", inside: folder.parent.path, usesGit: true)
        #expect(FileManager.default.fileExists(atPath: withGit.folder + "/.git"))
        let without = try await ProjectMaker.createNew(name: "without", inside: folder.parent.path, usesGit: false)
        #expect(try FileManager.default.contentsOfDirectory(atPath: without.folder).isEmpty)
        #expect(ProjectMaker.problem(withName: "with", inside: folder.parent.path) != nil)
        #expect(ProjectMaker.problem(withName: "other", inside: folder.parent.path) == nil)
    }

    @Test func refusesFoldersThatAreTooBroad() async throws {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        for folder in ["/", home, home + "/Documents"] {
            await #expect(throws: CrosscodeError.self) {
                _ = try await ProjectMaker.status(of: folder)
            }
        }
    }

    @Test func stepsKeepTheUsersOwnEditsWithoutGit() async throws {
        let folder = try PlainFolder()
        defer { folder.remove() }
        let project = try await ProjectMaker.openExisting(folder: folder.project.path, usesGit: false)
        let workspace = try await Workspace.useFolder(of: project, storage: folder.storage)
        let agent = ScriptedAgent(replies: [
            .init(answer: twoStepPlan),
            .init(files: ["notes.txt": "TWO\n"], answer: explainedStep)
        ])
        let engine = StepEngine(storage: folder.storage, makeAgent: { _ in agent })
        var task = CodingTask(
            title: "Change", request: "Change", worktreePath: workspace.folder, branchName: "",
            recordFolder: workspace.recordFolder, agent: AgentChoice(harness: .claudeCode), checkCommand: "")
        (task, _) = try await engine.plan(task, onActivity: { _ in })

        try folder.write("mine\n", to: "mine.txt")
        (task, _) = try await engine.writeStep(task, stepIndex: 0, onActivity: { _ in })
        #expect(try folder.read("mine.txt") == "mine\n")
        task = try await engine.acceptStep(task, stepIndex: 0)
        #expect(task.currentStepIndex == 1)
    }

    @Test func readsProjectsFromEarlierVersions() throws {
        let saved = #"{"id":"6F9619FF-8B86-D011-B42D-00CF4FC964FF","name":"old","folder":"/old","environments":[]}"#
        let project = try JSONDecoder().decode(Project.self, from: Data(saved.utf8))
        #expect(project.usesGit)
    }

    @Test func readsProjectsSavedByEarlierVersions() throws {
        // Earlier versions saved a setup command, and did not save whether git is used.
        let savedText = """
            {"id": "6F1C6B0E-3C1B-4B52-9C55-0D7B1B6A7C11", "name": "shop", "folder": "/code/shop", "environments": [
                {"id": "0B1D3C5E-7F90-4A1B-8C2D-3E4F5A6B7C8D", "name": "Default", "setupCommand": "npm install",
                 "checkCommand": "npm test", "variables": []}
            ]}
            """
        let project = try JSONDecoder().decode(Project.self, from: Data(savedText.utf8))
        #expect(project.usesGit)
        #expect(project.environments.map(\.checkCommand) == ["npm test"])
    }
}

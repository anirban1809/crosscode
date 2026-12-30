import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct WorkPlaceTests {
    private func write(_ text: String, to name: String, in folder: String) throws {
        try text.write(toFile: folder + "/" + name, atomically: true, encoding: .utf8)
    }

    private func read(_ name: String, in folder: String) throws -> String {
        return try String(contentsOfFile: folder + "/" + name, encoding: .utf8)
    }

    private func makeSession(in project: Project, workPlace: WorkPlace?) -> ChatSession {
        var session = ChatSession(
            title: "Hello", projectID: project.id, environmentID: nil,
            agent: AgentChoice(harness: .claudeCode), mode: .edit)
        session.workPlace = workPlace
        return session
    }

    @Test func changesAGitProjectDirectlyWithoutTouchingItsRepository() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let folder = test.projectPath
        let userGit = Git(folder: folder)

        // The user has a staged file, an edit that is not staged, and a new file.
        try write("staged\n", to: "staged.txt", in: folder)
        try await userGit.run(["add", "staged.txt"])
        try write("my edit\n", to: "notes.txt", in: folder)
        try write("mine\n", to: "mine.txt", in: folder)
        let statusBefore = try await userGit.run(["status", "--porcelain"])
        let commitBefore = try await userGit.headCommit()

        let project = try await ProjectMaker.openExisting(folder: folder, usesGit: true)
        let workspace = try await Workspace.useFolder(of: project, storage: test.storage)
        #expect(workspace.isProjectFolder)
        #expect(workspace.folder == project.folder)
        let worktree = try Worktree(workspace: workspace, storage: test.storage)
        // The user's own edits are not changes to review.
        #expect(try await worktree.uncommittedDiff().isEmpty)

        // The agent's changes are in the project folder right away.
        try write("agent\n", to: "notes.txt", in: workspace.folder)
        try write("agent\n", to: "extra.txt", in: workspace.folder)
        #expect(try read("notes.txt", in: folder) == "agent\n")
        #expect(try await worktree.uncommittedDiff().map(\.path) == ["extra.txt", "notes.txt"])

        // Discarding only takes away what the agent did.
        try await worktree.reset(to: "HEAD")
        #expect(try read("notes.txt", in: folder) == "my edit\n")
        #expect(try read("mine.txt", in: folder) == "mine\n")
        #expect(FileManager.default.fileExists(atPath: folder + "/extra.txt") == false)
        #expect(try await userGit.run(["status", "--porcelain"]) == statusBefore)

        // Keeping changes does not commit them to the user's branch.
        try write("agent\n", to: "notes.txt", in: workspace.folder)
        _ = try await worktree.commitAll(message: "Keep")
        #expect(try read("notes.txt", in: folder) == "agent\n")
        #expect(try await userGit.headCommit() == commitBefore)
        #expect(try await userGit.currentBranch() == "main")
        #expect(try await userGit.run(["branch", "--list"]) == "* main\n")
        #expect(try await userGit.run(["status", "--porcelain"]) == statusBefore)
    }

    @Test func aWorktreeLeavesTheProjectFolderAlone() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let workspace = try await Workspace.create(name: "Try", projectFolder: test.projectPath, storage: test.storage)
        #expect(workspace.isProjectFolder == false)
        try write("agent\n", to: "notes.txt", in: workspace.folder)
        #expect(try read("notes.txt", in: test.projectPath) == "one\ntwo\nthree\n")
    }

    @Test func followsTheChoiceOfTheUser() {
        let withGit = Project(name: "a", folder: "/a", usesGit: true, environments: [])
        #expect(makeSession(in: withGit, workPlace: .projectFolder).worksInProjectFolder(of: withGit))
        #expect(!makeSession(in: withGit, workPlace: .separateCopy).worksInProjectFolder(of: withGit))
        #expect(!makeSession(in: withGit, workPlace: nil).worksInProjectFolder(of: withGit))

        // A separate copy needs git.
        let withoutGit = Project(name: "b", folder: "/b", usesGit: false, environments: [])
        #expect(makeSession(in: withoutGit, workPlace: .separateCopy).worksInProjectFolder(of: withoutGit))

        // Once the agent has a folder, that is where it stays.
        var started = makeSession(in: withGit, workPlace: .projectFolder)
        started.workspace = Workspace(folder: "/copy", branchName: "crosscode/a")
        #expect(!started.worksInProjectFolder(of: withGit))
    }

    @Test func readsSessionsFromEarlierVersions() throws {
        let project = Project(name: "a", folder: "/a", environments: [])
        let session = makeSession(in: project, workPlace: nil)
        let saved = try JSONEncoder().encode(session)
        #expect(String(decoding: saved, as: UTF8.self).contains("workPlace") == false)
        let loaded = try JSONDecoder().decode(ChatSession.self, from: saved)
        #expect(loaded.workPlace == nil)
        #expect(!loaded.worksInProjectFolder(of: project))
    }
}

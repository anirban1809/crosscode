import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct BranchTests {
    /// A project with "main" open, and a branch "other" where notes.txt is different.
    private func makeProject() async throws -> TestProject {
        let test = try await TestProject()
        let git = Git(folder: test.projectPath)
        try await git.run(["switch", "--quiet", "-c", "other"])
        try write("other\n", in: test.projectPath)
        try await git.run(["commit", "--quiet", "--all", "--message", "Other", "--date", "2030-01-01T00:00:00"])
        try await git.run(["switch", "--quiet", "main"])
        return test
    }

    private func write(_ text: String, in folder: String) throws {
        try text.write(toFile: folder + "/notes.txt", atomically: true, encoding: .utf8)
    }

    private func readNotes(in folder: String) throws -> String {
        return try String(contentsOfFile: folder + "/notes.txt", encoding: .utf8)
    }

    @Test func listsTheCurrentBranchFirst() async throws {
        let test = try await makeProject()
        defer { test.remove() }
        let git = Git(folder: test.projectPath)
        #expect(try await git.branches() == [Branch(name: "main", isCurrent: true), Branch(name: "other")])

        let workspace = try await Workspace.create(name: "Try", projectFolder: test.projectPath, storage: test.storage)
        let branches = try await git.branches()
        #expect(branches.first == Branch(name: "main", isCurrent: true))
        #expect(branches.contains(Branch(name: workspace.branchName, isOpenElsewhere: true)))

        // Without an open branch, there is no current one.
        try await git.run(["switch", "--quiet", "--detach"])
        #expect(try await git.branches().contains { $0.isCurrent } == false)
    }

    @Test func startsAWorktreeFromTheChosenBranch() async throws {
        let test = try await makeProject()
        defer { test.remove() }
        let git = Git(folder: test.projectPath)
        // A tag with the same name must not be used instead.
        try await git.run(["tag", "other", "main"])

        let workspace = try await Workspace.create(
            name: "Try", projectFolder: test.projectPath, storage: test.storage, startBranch: "other")
        #expect(try readNotes(in: workspace.folder) == "other\n")
        #expect(workspace.branchName != "other")
        #expect(try readNotes(in: test.projectPath) == "one\ntwo\nthree\n")
        #expect(try await git.currentBranch() == "main")
    }

    @Test func switchesTheProjectFolderWithoutLosingEdits() async throws {
        let test = try await makeProject()
        defer { test.remove() }
        let git = Git(folder: test.projectPath)

        try write("my edit\n", in: test.projectPath)
        await #expect(throws: CrosscodeError.self) {
            try await git.switchBranch(to: "other")
        }
        #expect(try readNotes(in: test.projectPath) == "my edit\n")
        #expect(try await git.currentBranch() == "main")

        try write("one\ntwo\nthree\n", in: test.projectPath)
        try await git.switchBranch(to: "other")
        #expect(try readNotes(in: test.projectPath) == "other\n")
        #expect(try await git.currentBranch() == "other")
    }

    @Test func noticesFilesThatDifferOnTheChosenBranch() async throws {
        let test = try await makeProject()
        defer { test.remove() }
        let code = CodeFolder(folder: test.projectPath, usesGit: true)
        #expect(await code.hasUncommittedEdits("notes.txt") == false)
        #expect(await code.hasUncommittedEdits("notes.txt", startBranch: "main") == false)
        #expect(await code.hasUncommittedEdits("notes.txt", startBranch: "other"))
    }
}

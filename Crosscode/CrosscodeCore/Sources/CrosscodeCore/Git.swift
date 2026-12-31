import Foundation

/// A branch in the user's repository.
public struct Branch: Equatable, Identifiable, Sendable {
    public var name: String
    /// True for the branch that is open in the project folder.
    public var isCurrent: Bool
    /// True when another worktree has it open. Git then refuses to open it in the project folder too.
    public var isOpenElsewhere: Bool
    public var id: String { return name }

    public init(name: String, isCurrent: Bool = false, isOpenElsewhere: Bool = false) {
        self.name = name
        self.isCurrent = isCurrent
        self.isOpenElsewhere = isOpenElsewhere
    }
}

/// Runs git in one folder.
public struct Git: Sendable {
    public let folder: String
    /// Set when an agent works in the project folder itself. Git then keeps its own files here
    /// instead of in the project, and does not use the user's git settings.
    public let recordFolder: String?

    public init(folder: String, recordFolder: String? = nil) {
        self.folder = folder
        self.recordFolder = recordFolder
    }

    private var recordOptions: [String] {
        guard let recordFolder else {
            return []
        }
        return [
            "--git-dir", recordFolder, "--work-tree", folder,
            "-c", "user.name=Crosscode", "-c", "user.email=crosscode@localhost",
            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false"
        ]
    }

    /// Fails when git is not on this Mac.
    static func findProgram() throws -> String {
        guard let program = ToolFinder.shared.path(of: "git"), !AppleTools.isStandIn(program) else {
            throw CrosscodeError("Git is not installed. Install it in Settings, under \"Git and languages\", then try again.")
        }
        return program
    }

    /// Some commands, such as a search, end with their own exit code when they find nothing.
    @discardableResult
    public func run(
        _ arguments: [String], input: String = "", exitCodeForNothingFound: Int32? = nil
    ) async throws -> String {
        let program = try Git.findProgram()
        let request = CommandRequest(program: program, arguments: recordOptions + arguments, folder: folder, input: input)
        let result = try await CommandRunner.run(request)
        if result.exitCode != 0 && result.exitCode != exitCodeForNothingFound {
            let reason = result.errorOutput.trimmingCharacters(in: .whitespacesAndNewlines)
            throw CrosscodeError("Git could not finish \"git \(arguments.first ?? "")\": \(reason)")
        }
        return result.output
    }

    private func runForOneLine(_ arguments: [String]) async throws -> String {
        let output = try await run(arguments)
        return output.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    public func topFolder() async throws -> String {
        return try await runForOneLine(["rev-parse", "--show-toplevel"])
    }

    /// Where the folder is inside its repository, such as "apps/web/". Empty at the top.
    public func pathInRepository() async throws -> String {
        return try await runForOneLine(["rev-parse", "--show-prefix"])
    }

    public func headCommit() async throws -> String {
        return try await runForOneLine(["rev-parse", "HEAD"])
    }

    public func currentBranch() async throws -> String {
        return try await runForOneLine(["rev-parse", "--abbrev-ref", "HEAD"])
    }

    public func hasUncommittedChanges() async throws -> Bool {
        let output = try await runForOneLine(["status", "--porcelain"])
        return !output.isEmpty
    }

    /// The branches on this Mac. The current one comes first, then the ones with the newest commits.
    public func branches() async throws -> [Branch] {
        // Example of a row: "*", the name "main" and the folder that has it open, with a zero byte in between.
        let format = "%(HEAD)%00%(refname:lstrip=2)%00%(worktreepath)"
        let output = try await run(["for-each-ref", "--sort=-committerdate", "--format", format, "refs/heads"])
        var branches: [Branch] = []
        for row in output.split(separator: "\n") {
            let parts = row.split(separator: "\0", omittingEmptySubsequences: false)
            if parts.count != 3 {
                continue
            }
            let isCurrent = parts[0] == "*"
            branches.append(Branch(
                name: String(parts[1]), isCurrent: isCurrent, isOpenElsewhere: !isCurrent && !parts[2].isEmpty))
        }
        return branches.filter { $0.isCurrent } + branches.filter { !$0.isCurrent }
    }

    /// Opens another branch in this folder. Git refuses when that would overwrite uncommitted edits.
    public func switchBranch(to branch: String) async throws {
        try await run(["switch", "--quiet", "--no-guess", branch])
    }

    /// The new branch starts at `startBranch`, or at the last commit in this folder when that is nil.
    public func addWorktree(path: String, branch: String, startBranch: String? = nil) async throws {
        let start = startBranch.map { Git.fullName(ofBranch: $0) } ?? "HEAD"
        try await run(["worktree", "add", "--no-track", "-b", branch, path, start])
    }

    /// The full name can't be mistaken for a tag with the same name.
    static func fullName(ofBranch branch: String) -> String {
        return "refs/heads/\(branch)"
    }
}

/// The folder where an agent works.
///
/// Discarding changes deletes files. In a separate copy that is safe, so this type
/// accepts any folder inside Crosscode's own worktrees folder.
///
/// The user's project folder is only accepted together with a change record in
/// Crosscode's own folder, which says how the files were before. Git commands then
/// use that record, so they never touch the user's own repository.
public struct Worktree: Sendable {
    public let git: Git

    public init(workspace: Workspace, storage: Storage) throws {
        let folder = URL(fileURLWithPath: workspace.folder).standardizedFileURL.path
        if let recordFolder = workspace.recordFolder {
            let record = URL(fileURLWithPath: recordFolder).standardizedFileURL.path
            guard Worktree.isInside(record, storage.changeRecordsFolder) else {
                throw CrosscodeError("Crosscode will not change \(folder) because its record of changes is in the wrong place.")
            }
            git = Git(folder: folder, recordFolder: record)
            return
        }
        guard Worktree.isInside(folder, storage.worktreesFolder) else {
            throw CrosscodeError("Crosscode will not change \(workspace.folder) because it is outside its own work folder.")
        }
        git = Git(folder: folder)
    }

    private static func isInside(_ path: String, _ parentFolder: URL) -> Bool {
        return path.hasPrefix(parentFolder.standardizedFileURL.path + "/")
    }

    private static let diffOptions = [
        "-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", "--no-renames", "--unified=3"
    ]

    /// Everything that changed since the last accepted step, including new files.
    public func uncommittedDiff() async throws -> [FileDiff] {
        try await git.run(["add", "--all"])
        let output = try await git.run(Worktree.diffOptions + ["--cached", "HEAD"])
        return DiffParser.parse(output)
    }

    public func diff(from before: String, to after: String) async throws -> [FileDiff] {
        let output = try await git.run(Worktree.diffOptions + [before, after])
        return DiffParser.parse(output)
    }

    public func commitAll(message: String) async throws -> String {
        try await git.run(["add", "--all"])
        try await git.run(["commit", "--allow-empty", "--message", message])
        return try await git.headCommit()
    }

    /// Puts the files back to how they were at `commit`.
    public func reset(to commit: String) async throws {
        try await git.run(["reset", "--hard", commit])
        try await git.run(["clean", "--force", "-d"])
    }
}

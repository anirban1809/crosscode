import Foundation

/// Everything Crosscode saves between launches.
public struct Library: Codable, Equatable, Sendable {
    public var projects: [Project]
    public var groups: [SessionGroup]
    public var sessions: [ChatSession]
    /// Plugins that the user is making. Nil in libraries saved by earlier versions.
    public var pluginDrafts: [PluginDraft]?

    public init(projects: [Project] = [], groups: [SessionGroup] = [], sessions: [ChatSession] = []) {
        self.projects = projects
        self.groups = groups
        self.sessions = sessions
    }
}

/// A project folder on this Mac.
public struct Project: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var name: String
    public var folder: String
    /// With git, each session can work in its own copy. Without it, agents always work in the folder itself.
    public var usesGit: Bool
    public var environments: [WorkEnvironment]

    public init(name: String, folder: String, usesGit: Bool = true, environments: [WorkEnvironment]) {
        self.id = UUID()
        self.name = name
        self.folder = folder
        self.usesGit = usesGit
        self.environments = environments
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(UUID.self, forKey: .id)
        name = try values.decode(String.self, forKey: .name)
        folder = try values.decode(String.self, forKey: .folder)
        // Projects saved by earlier versions do not have this. They all use git.
        usesGit = try values.decodeIfPresent(Bool.self, forKey: .usesGit) ?? true
        environments = try values.decode([WorkEnvironment].self, forKey: .environments)
    }
}

/// How to check the project after a change, and the variables that commands get.
public struct WorkEnvironment: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var name: String
    /// Runs after each change, for example "npm test".
    public var checkCommand: String
    public var variables: [Variable]

    public struct Variable: Codable, Identifiable, Equatable, Sendable {
        public var id: UUID
        public var name: String
        public var value: String

        public init(name: String, value: String) {
            self.id = UUID()
            self.name = name
            self.value = value
        }
    }

    public init(name: String, checkCommand: String = "", variables: [Variable] = []) {
        self.id = UUID()
        self.name = name
        self.checkCommand = checkCommand
        self.variables = variables
    }

    public var variableValues: [String: String] {
        var values: [String: String] = [:]
        for variable in variables where !variable.name.isEmpty {
            values[variable.name] = variable.value
        }
        return values
    }
}

/// A group that the user made to keep related sessions together.
public struct SessionGroup: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var name: String

    public init(name: String) {
        self.id = UUID()
        self.name = name
    }
}

/// What the agent may do in a session.
public enum SessionMode: String, Codable, CaseIterable, Sendable {
    case ask
    case edit
    case steps

    public var label: String {
        switch self {
        case .ask: return "Ask only"
        case .edit: return "Edit files"
        case .steps: return "Step by step"
        }
    }

    public var explanation: String {
        switch self {
        case .ask: return "Reads the project and answers. Changes nothing."
        case .edit: return "Makes the whole change, then you review it."
        case .steps: return "Plans first, then stops after each step with reasons."
        }
    }
}

/// Which files the agent changes in a project that uses git. Menus show the choices in this order.
public enum WorkPlace: String, Codable, CaseIterable, Sendable {
    case projectFolder
    case separateCopy

    public var label: String {
        switch self {
        case .projectFolder: return "Project folder"
        case .separateCopy: return "Worktree"
        }
    }

    public var explanation: String {
        switch self {
        case .projectFolder: return "Changes your files directly, without a new branch."
        case .separateCopy: return "Works in its own copy, on a new branch."
        }
    }
}

/// One conversation with an agent.
public struct ChatSession: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var title: String
    public var projectID: UUID
    public var environmentID: UUID?
    public var groupID: UUID?
    /// The main session that this one was handed off from. Nil for a session that the user started on its own.
    public var parentID: UUID?
    public var agent: AgentChoice
    public var mode: SessionMode
    /// The user's choice. Some agents and modes can't use every choice, see `PermissionMode.adjusted`.
    /// Nil for sessions saved by earlier versions, which always accepted edits.
    public var permissionMode: PermissionMode?
    /// The user's choice when the session started. It only counts for a project that uses git.
    /// Nil for sessions saved by earlier versions, which always made a separate copy.
    public var workPlace: WorkPlace?
    /// The branch to start from, when the user chose another one than the project folder has open.
    public var startBranch: String?
    /// Nil until the agent starts working for the first time.
    public var workspace: Workspace?
    /// Lets the agent remember the conversation. Nil until its first reply.
    public var agentSessionID: String?
    /// How full the agent's context was after its last answer. Nil when the agent did not report it.
    public var contextUsage: ContextUsage?
    public var items: [ChatItem]
    /// Plans made in "Step by step". The last one is the one in use.
    public var plans: [CodingTask]
    /// True when there are changes that are not committed yet.
    public var hasChanges: Bool
    /// How the files were before and after each answer, by the id of the user's message.
    /// Nil for sessions saved by earlier versions.
    public var fileRecords: [UUID: FileRecord]?
    public var updatedAt: Date
    /// Nil for sessions saved by earlier versions, which did not keep this.
    public var startedInCodeView: Bool?
    /// Tells the agent how to work in this session, before the first message.
    /// Nil for most sessions. Only sessions that belong to a plugin have it.
    public var instructions: String?

    public init(title: String, projectID: UUID, environmentID: UUID?, agent: AgentChoice, mode: SessionMode) {
        self.id = UUID()
        self.title = title
        self.projectID = projectID
        self.environmentID = environmentID
        self.agent = agent
        self.mode = mode
        self.items = []
        self.plans = []
        self.hasChanges = false
        self.updatedAt = Date()
    }

    /// True when the session belongs in the code view, and false when it belongs in the chat view.
    public var isCodeThread: Bool {
        if let startedInCodeView {
            return startedInCodeView
        }
        // Only the code view can start a session with a question about selected lines.
        if case .code = items.first?.content {
            return true
        }
        return false
    }

    /// True when the agent changes the project folder itself, or will once it starts.
    public func worksInProjectFolder(of project: Project?) -> Bool {
        if let workspace {
            return workspace.isProjectFolder
        }
        if project?.usesGit == false {
            return true
        }
        return workPlace == .projectFolder
    }

    /// The plan in use, unless it is finished or was never made.
    public var activePlan: CodingTask? {
        guard let plan = plans.last, !plan.isFinished else {
            return nil
        }
        return plan
    }
}

/// Where a session's agent works. This is a separate copy of the project on its own
/// branch, or the project folder itself. A project without git always uses its folder.
public struct Workspace: Codable, Equatable, Sendable {
    public var folder: String
    /// Empty when the agent works in the project folder.
    public var branchName: String
    /// Where Crosscode records changes when the agent works in the project folder.
    public var recordFolder: String?

    public init(folder: String, branchName: String, recordFolder: String? = nil) {
        self.folder = folder
        self.branchName = branchName
        self.recordFolder = recordFolder
    }

    public var isProjectFolder: Bool { return recordFolder != nil }

    /// Lets an agent work in the project folder itself.
    ///
    /// Crosscode keeps its own record of the files, also for a project that uses git.
    /// The user's branch, commits and staged files then stay as they are.
    public static func useFolder(of project: Project, storage: Storage) async throws -> Workspace {
        let recordFolder = storage.changeRecordsFolder.appendingPathComponent(project.id.uuidString.lowercased())
        let workspace = Workspace(folder: project.folder, branchName: "", recordFolder: recordFolder.path)
        let worktree = try Worktree(workspace: workspace, storage: storage)
        do {
            _ = try await worktree.git.headCommit()
        } catch {
            // There is no record yet.
            try FileManager.default.createDirectory(at: recordFolder, withIntermediateDirectories: true)
            try await worktree.git.run(["init", "--quiet"])
            let ignoreFile = recordFolder.appendingPathComponent("info/exclude")
            try FileManager.default.createDirectory(
                at: ignoreFile.deletingLastPathComponent(), withIntermediateDirectories: true)
            try IgnoredFiles.list.write(to: ignoreFile, atomically: true, encoding: .utf8)
            _ = try await worktree.commitAll(message: "Before the first change")
        }
        return workspace
    }

    /// Makes a new branch and a separate copy of the project.
    /// They start from `startBranch`, or from the project folder's last commit when that is nil.
    public static func create(
        name: String, projectFolder: String, storage: Storage, branchPrefix: String = "crosscode",
        startBranch: String? = nil
    ) async throws -> Workspace {
        let project = Git(folder: projectFolder)
        do {
            _ = try await project.headCommit()
        } catch {
            throw CrosscodeError("\(projectFolder) is not a git project with at least one commit.")
        }

        let shortID = String(UUID().uuidString.prefix(6)).lowercased()
        let branchName = makeBranchName(prefix: branchPrefix, name: name, shortID: shortID)
        let folder = storage.worktreesFolder.appendingPathComponent(shortID).path
        try FileManager.default.createDirectory(at: storage.worktreesFolder, withIntermediateDirectories: true)
        try await project.addWorktree(path: folder, branch: branchName, startBranch: startBranch)
        return Workspace(folder: folder, branchName: branchName)
    }

    /// Git does not allow every character in a branch name, so others are left out.
    /// Example: the prefix "my work/" gives "mywork/fix-login-4f2a91".
    public static func makeBranchName(prefix: String, name: String, shortID: String) -> String {
        let ending = "\(makeSlug(from: name))-\(shortID)"
        let parts = prefix.split(separator: "/").map { part -> String in
            let allowed = part.filter { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-" || $0 == "_") }
            // Git reads a name that starts with a dash as an option.
            return String(allowed.drop { $0 == "-" })
        }
        let usableParts = parts.filter { !$0.isEmpty }
        return (usableParts + [ending]).joined(separator: "/")
    }

    /// Example: "Retry failed carrier calls, please!" becomes "retry-failed-carrier-calls".
    static func makeSlug(from text: String) -> String {
        let maxWords = 4
        let letters = text.lowercased().map { character -> Character in
            let isPlain = character.isASCII && (character.isLetter || character.isNumber)
            return isPlain ? character : " "
        }
        let words = String(letters).split(separator: " ").prefix(maxWords)
        if words.isEmpty {
            return "session"
        }
        return words.joined(separator: "-")
    }
}

/// Files that are downloaded or built, or that hold secrets, so nobody reviews them.
enum IgnoredFiles {
    static let list = """
        .DS_Store
        .env
        node_modules/
        .venv/
        venv/
        __pycache__/
        .build/
        DerivedData/

        """
}

public enum ProjectMaker {
    public enum FolderStatus: Equatable, Sendable {
        /// The project is the top folder of the repository, which may be above the chosen one.
        case usesGit(topFolder: String)
        /// There is a repository, but nothing was ever committed to it.
        case hasNoCommits(topFolder: String)
        case doesNotUseGit
    }

    /// Finds out whether a folder uses git.
    public static func status(of folder: String) async throws -> FolderStatus {
        if isTooBroad(folder) {
            throw CrosscodeError("This folder holds more than one project. Choose a folder inside it.")
        }
        // Without git, every project would look like one that does not use it.
        _ = try Git.findProgram()
        let git = Git(folder: folder)
        guard let topFolder = try? await git.topFolder(), !isTooBroad(topFolder) else {
            return .doesNotUseGit
        }
        let headCommit = try? await git.headCommit()
        return headCommit == nil ? .hasNoCommits(topFolder: topFolder) : .usesGit(topFolder: topFolder)
    }

    /// Agents would see and change far too much in a folder like Documents.
    private static func isTooBroad(_ folder: String) -> Bool {
        let path = URL(fileURLWithPath: folder).resolvingSymlinksInPath().path
        let home = FileManager.default.homeDirectoryForCurrentUser.resolvingSymlinksInPath().path
        let sharedFolders = ["Desktop", "Documents", "Downloads", "Library"].map { home + "/" + $0 }
        let holdsHome = path == "/" || home == path || home.hasPrefix(path + "/")
        return holdsHome || sharedFolders.contains(path)
    }

    /// Opens a folder the user picked, and suggests an environment for it.
    /// `usesGit` only matters for a folder that does not use git yet.
    public static func openExisting(folder: String, usesGit: Bool) async throws -> Project {
        switch try await status(of: folder) {
        case .usesGit(let topFolder):
            return makeProject(folder: topFolder, usesGit: true)
        case .hasNoCommits(let topFolder) where usesGit:
            try await startGit(in: topFolder)
            return makeProject(folder: topFolder, usesGit: true)
        case .doesNotUseGit where usesGit:
            try await startGit(in: folder)
            return makeProject(folder: folder, usesGit: true)
        case .hasNoCommits, .doesNotUseGit:
            return makeProject(folder: folder, usesGit: false)
        }
    }

    /// Explains what is wrong with a name for a new project, or returns nil when it can be used.
    public static func problem(withName name: String, inside parentFolder: String) -> String? {
        let trimmedName = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmedName.contains("/") || trimmedName.hasPrefix(".") {
            return "Choose a name without slashes that does not start with a dot."
        }
        let folder = URL(fileURLWithPath: parentFolder).appendingPathComponent(trimmedName)
        if !trimmedName.isEmpty && !parentFolder.isEmpty && FileManager.default.fileExists(atPath: folder.path) {
            return "There is already something called \"\(trimmedName)\" in that folder."
        }
        return nil
    }

    /// Makes a new folder with an empty project.
    public static func createNew(name: String, inside parentFolder: String, usesGit: Bool) async throws -> Project {
        let trimmedName = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmedName.isEmpty {
            throw CrosscodeError("Give the project a name.")
        }
        if let problem = problem(withName: trimmedName, inside: parentFolder) {
            throw CrosscodeError(problem)
        }
        let folder = URL(fileURLWithPath: parentFolder).appendingPathComponent(trimmedName)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        if usesGit {
            do {
                try await startGit(in: folder.path)
            } catch {
                // Otherwise the user could not try again with the same name.
                try? FileManager.default.removeItem(at: folder)
                throw error
            }
        }
        return makeProject(folder: folder.path, usesGit: usesGit)
    }

    /// Makes a repository and commits the files that are there.
    private static func startGit(in folder: String) async throws {
        let ignoreFile = URL(fileURLWithPath: folder).appendingPathComponent(".gitignore")
        if !FileManager.default.fileExists(atPath: ignoreFile.path) {
            try IgnoredFiles.list.write(to: ignoreFile, atomically: true, encoding: .utf8)
        }
        let name = URL(fileURLWithPath: folder).lastPathComponent
        let git = Git(folder: folder)
        try await git.run(["init", "--initial-branch", "main"])
        try await git.run(["add", "--all"])
        // Separate copies are made from a commit, so there must be one.
        try await git.run(["commit", "--allow-empty", "--message", "Start \(name)"])
    }

    static func makeProject(folder: String, usesGit: Bool) -> Project {
        let environment = WorkEnvironment(
            name: "Default", checkCommand: CommandSuggester.checkCommand(forProjectAt: folder))
        let name = URL(fileURLWithPath: folder).lastPathComponent
        return Project(name: name, folder: folder, usesGit: usesGit, environments: [environment])
    }
}

/// Suggests a check command by looking at which files a project has.
public enum CommandSuggester {
    private static let checkCommands: [(file: String, command: String)] = [
        ("go.mod", "go test ./..."),
        ("Package.swift", "swift test"),
        ("Cargo.toml", "cargo test"),
        ("package.json", "npm test"),
        ("pyproject.toml", "python3 -m pytest"),
        ("Makefile", "make test")
    ]

    public static func checkCommand(forProjectAt folder: String) -> String {
        for entry in checkCommands {
            if FileManager.default.fileExists(atPath: folder + "/" + entry.file) {
                return entry.command
            }
        }
        return ""
    }
}

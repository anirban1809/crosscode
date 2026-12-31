namespace Crosscode.Core;

/// <summary>Everything Crosscode saves between launches.</summary>
public sealed record Library
{
    public ValueList<Project> Projects { get; init; } = [];
    public ValueList<SessionGroup> Groups { get; init; } = [];
    public ValueList<ChatSession> Sessions { get; init; } = [];

    /// <summary>Plugins that the user is making. Null when there never was one.</summary>
    public ValueList<PluginDraft>? PluginDrafts { get; init; }
}

/// <summary>A project folder on this computer.</summary>
public sealed record Project(string Name, string Folder, ValueList<WorkEnvironment> Environments)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// With git, each session can work in its own copy. Without it, agents always work in the folder itself.
    /// </summary>
    public bool UsesGit { get; init; } = true;
}

/// <summary>How to check the project after a change, and the variables that commands get.</summary>
/// <param name="CheckCommand">Runs after each change, for example "npm test".</param>
public sealed record WorkEnvironment(string Name, string CheckCommand = "")
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ValueList<WorkEnvironmentVariable> Variables { get; init; } = [];

    public ValueMap<string, string> VariableValues
    {
        get
        {
            ValueMap<string, string> values = ValueMap<string, string>.Empty;
            foreach (WorkEnvironmentVariable variable in Variables)
            {
                if (variable.Name.Length > 0)
                {
                    values = values.Setting(variable.Name, variable.Value);
                }
            }
            return values;
        }
    }
}

public sealed record WorkEnvironmentVariable(string Name, string Value)
{
    public Guid Id { get; init; } = Guid.NewGuid();
}

/// <summary>A group that the user made to keep related sessions together.</summary>
public sealed record SessionGroup(string Name)
{
    public Guid Id { get; init; } = Guid.NewGuid();
}

/// <summary>What the agent may do in a session.</summary>
public enum SessionMode
{
    Ask,
    Edit,
    Steps
}

public static class SessionModes
{
    public static readonly ValueList<SessionMode> All = [SessionMode.Ask, SessionMode.Edit, SessionMode.Steps];

    /// <summary>The name in saved files.</summary>
    public static string RawValue(this SessionMode mode) => mode switch
    {
        SessionMode.Ask => "ask",
        SessionMode.Edit => "edit",
        SessionMode.Steps => "steps",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Label(this SessionMode mode) => mode switch
    {
        SessionMode.Ask => "Ask only",
        SessionMode.Edit => "Edit files",
        SessionMode.Steps => "Step by step",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Explanation(this SessionMode mode) => mode switch
    {
        SessionMode.Ask => "Reads the project and answers. Changes nothing.",
        SessionMode.Edit => "Makes the whole change, then you review it.",
        SessionMode.Steps => "Plans first, then stops after each step with reasons.",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}

/// <summary>
/// Which files the agent changes in a project that uses git. Menus show the choices in this order.
/// </summary>
public enum WorkPlace
{
    ProjectFolder,
    SeparateCopy
}

public static class WorkPlaces
{
    public static readonly ValueList<WorkPlace> All = [WorkPlace.ProjectFolder, WorkPlace.SeparateCopy];

    /// <summary>The name in saved files.</summary>
    public static string RawValue(this WorkPlace place) => place switch
    {
        WorkPlace.ProjectFolder => "projectFolder",
        WorkPlace.SeparateCopy => "separateCopy",
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };

    public static string Label(this WorkPlace place) => place switch
    {
        WorkPlace.ProjectFolder => "Project folder",
        WorkPlace.SeparateCopy => "Worktree",
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };

    public static string Explanation(this WorkPlace place) => place switch
    {
        WorkPlace.ProjectFolder => "Changes your files directly, without a new branch.",
        WorkPlace.SeparateCopy => "Works in its own copy, on a new branch.",
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };
}

/// <summary>One conversation with an agent.</summary>
public sealed record ChatSession(
    string Title, Guid ProjectId, Guid? EnvironmentId, AgentChoice Agent, SessionMode Mode)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? GroupId { get; init; }

    /// <summary>
    /// The main session that this one was handed off from. Null for a session that the user started on its own.
    /// </summary>
    public Guid? ParentId { get; init; }

    /// <summary>
    /// The user's choice. Some agents and modes can't use every choice, see PermissionModes.Adjusted.
    /// Null means that the user never chose one, and then the agent accepts edits.
    /// </summary>
    public PermissionMode? PermissionMode { get; init; }

    /// <summary>
    /// The user's choice when the session started. It only counts for a project that uses git.
    /// Null means a separate copy.
    /// </summary>
    public WorkPlace? WorkPlace { get; init; }

    /// <summary>
    /// The branch to start from, when the user chose another one than the project folder has open.
    /// </summary>
    public string? StartBranch { get; init; }

    /// <summary>Null until the agent starts working for the first time.</summary>
    public Workspace? Workspace { get; init; }

    /// <summary>Lets the agent remember the conversation. Null until its first reply.</summary>
    public string? AgentSessionId { get; init; }

    /// <summary>
    /// How full the agent's context was after its last answer. Null when the agent did not report it.
    /// </summary>
    public ContextUsage? ContextUsage { get; init; }

    public ValueList<ChatItem> Items { get; init; } = [];

    /// <summary>Plans made in "Step by step". The last one is the one in use.</summary>
    public ValueList<CodingTask> Plans { get; init; } = [];

    /// <summary>True when there are changes that are not committed yet.</summary>
    public bool HasChanges { get; init; }

    /// <summary>
    /// How the files were before and after each answer, by the id of the user's message.
    /// Null when nothing was recorded yet.
    /// </summary>
    public ValueMap<Guid, FileRecord>? FileRecords { get; init; }

    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Null when it was not kept. The first entry then tells it.</summary>
    public bool? StartedInCodeView { get; init; }

    /// <summary>
    /// Tells the agent how to work in this session, before the first message.
    /// Null for most sessions. Only sessions that belong to a plugin have it.
    /// </summary>
    public string? Instructions { get; init; }

    /// <summary>
    /// True when the session belongs in the code view, and false when it belongs in the chat view.
    /// </summary>
    public bool IsCodeThread
    {
        get
        {
            if (StartedInCodeView is { } startedInCodeView)
            {
                return startedInCodeView;
            }
            // Only the code view can start a session with a question about selected lines.
            return Items.FirstOrDefault()?.Content is ChatItemContent.Code;
        }
    }

    /// <summary>True when the agent changes the project folder itself, or will once it starts.</summary>
    public bool WorksInProjectFolder(Project? project)
    {
        if (Workspace is not null)
        {
            return Workspace.IsProjectFolder;
        }
        if (project?.UsesGit == false)
        {
            return true;
        }
        return WorkPlace == Core.WorkPlace.ProjectFolder;
    }

    /// <summary>The plan in use. Null when it is finished or was never made.</summary>
    public CodingTask? ActivePlan
    {
        get
        {
            CodingTask? plan = Plans.LastOrDefault();
            return plan is null || plan.IsFinished ? null : plan;
        }
    }
}

/// <summary>
/// Where a session's agent works. This is a separate copy of the project on its own
/// branch, or the project folder itself. A project without git always uses its folder.
/// </summary>
/// <param name="BranchName">Empty when the agent works in the project folder.</param>
/// <param name="RecordFolder">
/// Where Crosscode records changes when the agent works in the project folder. Null for a separate copy.
/// </param>
public sealed record Workspace(string Folder, string BranchName, string? RecordFolder = null)
{
    public bool IsProjectFolder => RecordFolder is not null;

    /// <summary>
    /// Lets an agent work in the project folder itself.
    ///
    /// Crosscode keeps its own record of the files, also for a project that uses git.
    /// The user's branch, commits and staged files then stay as they are.
    /// </summary>
    public static async Task<Workspace> UseFolder(
        Project project, Storage storage, CancellationToken cancellationToken = default)
    {
        string recordFolder = Path.Combine(storage.ChangeRecordsFolder, project.Id.ToString());
        var workspace = new Workspace(project.Folder, BranchName: "", recordFolder);
        var worktree = new Worktree(workspace, storage);
        if (await HasCommit(worktree.Git, cancellationToken))
        {
            return workspace;
        }

        // There is no record yet.
        Directory.CreateDirectory(recordFolder);
        await worktree.Git.Run(["init", "--quiet"], cancellationToken: cancellationToken);
        string settingsFolder = Path.Combine(recordFolder, "info");
        Directory.CreateDirectory(settingsFolder);
        await File.WriteAllTextAsync(Path.Combine(settingsFolder, "exclude"), IgnoredFiles.List, cancellationToken);
        await worktree.CommitAll("Before the first change", cancellationToken);
        return workspace;
    }

    /// <summary>
    /// Makes a new branch and a separate copy of the project.
    /// They start from startBranch, or from the project folder's last commit when that is null.
    /// </summary>
    public static async Task<Workspace> Create(
        string name, string projectFolder, Storage storage, string branchPrefix = "crosscode",
        string? startBranch = null, CancellationToken cancellationToken = default)
    {
        var project = new Git(projectFolder);
        if (!await HasCommit(project, cancellationToken))
        {
            throw new CrosscodeError($"{projectFolder} is not a git project with at least one commit.");
        }

        const int shortIdLength = 6;
        string shortId = Guid.NewGuid().ToString("N")[..shortIdLength];
        string branchName = MakeBranchName(branchPrefix, name, shortId);
        string folder = Path.Combine(storage.WorktreesFolder, shortId);
        Directory.CreateDirectory(storage.WorktreesFolder);
        await project.AddWorktree(folder, branchName, startBranch, cancellationToken);
        return new Workspace(folder, branchName);
    }

    /// <summary>False when git has no commit here, or does not know the folder at all.</summary>
    internal static async Task<bool> HasCommit(Git git, CancellationToken cancellationToken)
    {
        try
        {
            await git.HeadCommit(cancellationToken);
            return true;
        }
        catch (CrosscodeError)
        {
            return false;
        }
    }

    /// <summary>
    /// Git does not allow every character in a branch name, so others are left out.
    /// Example: the prefix "my work/" gives "mywork/fix-login-4f2a91".
    /// </summary>
    public static string MakeBranchName(string prefix, string name, string shortId)
    {
        List<string> parts = [];
        foreach (string part in prefix.Split('/'))
        {
            IEnumerable<char> allowed = part.Where(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_');
            // Git reads a name that starts with a dash as an option.
            string cleanPart = string.Concat(allowed).TrimStart('-');
            if (cleanPart.Length > 0)
            {
                parts.Add(cleanPart);
            }
        }
        parts.Add($"{MakeSlug(name)}-{shortId}");
        return string.Join("/", parts);
    }

    /// <summary>Example: "Retry failed carrier calls, please!" becomes "retry-failed-carrier-calls".</summary>
    internal static string MakeSlug(string text)
    {
        const int maxWords = 4;
        IEnumerable<char> letters = text.ToLowerInvariant()
            .Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : ' ');
        string[] words = string.Concat(letters).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "session" : string.Join("-", words.Take(maxWords));
    }
}

/// <summary>Files that are downloaded or built, or that hold secrets, so nobody reviews them.</summary>
internal static class IgnoredFiles
{
    public static readonly string List = string.Join(
        "\n",
        ".DS_Store",
        "Thumbs.db",
        "desktop.ini",
        ".env",
        "node_modules/",
        ".venv/",
        "venv/",
        "__pycache__/",
        ".build/",
        "DerivedData/",
        "");
}

public abstract record ProjectMakerFolderStatus
{
    /// <summary>
    /// The project is the top folder of the repository, which may be above the chosen one.
    /// </summary>
    public sealed record UsesGit(string TopFolder) : ProjectMakerFolderStatus;

    /// <summary>There is a repository, but nothing was ever committed to it.</summary>
    public sealed record HasNoCommits(string TopFolder) : ProjectMakerFolderStatus;

    public sealed record DoesNotUseGit : ProjectMakerFolderStatus;
}

public static class ProjectMaker
{
    /// <summary>Finds out whether a folder uses git.</summary>
    public static async Task<ProjectMakerFolderStatus> StatusOf(
        string folder, CancellationToken cancellationToken = default)
    {
        if (IsTooBroad(folder))
        {
            throw new CrosscodeError("This folder holds more than one project. Choose a folder inside it.");
        }
        // Without git, every project would look like one that does not use it.
        Git.FindProgram();
        var git = new Git(folder);
        string topFolder;
        try
        {
            topFolder = await git.TopFolder(cancellationToken);
        }
        catch (CrosscodeError)
        {
            // Git says this about a folder that is not in a repository.
            return new ProjectMakerFolderStatus.DoesNotUseGit();
        }
        if (IsTooBroad(topFolder))
        {
            return new ProjectMakerFolderStatus.DoesNotUseGit();
        }
        if (await Workspace.HasCommit(git, cancellationToken))
        {
            return new ProjectMakerFolderStatus.UsesGit(topFolder);
        }
        return new ProjectMakerFolderStatus.HasNoCommits(topFolder);
    }

    /// <summary>Agents would see and change far too much in a folder like Documents.</summary>
    private static bool IsTooBroad(string folder)
    {
        string path = PathTools.ResolveLinks(folder);
        bool isWholeDisk = Path.GetDirectoryName(path) is null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (isWholeDisk || PathTools.IsSameOrInside(PathTools.ResolveLinks(home), path))
        {
            return true;
        }
        foreach (string sharedFolder in SharedFolders(home))
        {
            if (string.Equals(PathTools.ResolveLinks(sharedFolder), path, PathTools.Comparison))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Folders of the user that hold things from many projects and apps.</summary>
    private static List<string> SharedFolders(string home)
    {
        string[] usualNames = ["Desktop", "Documents", "Downloads"];
        List<string> folders = usualNames.Select(name => Path.Combine(home, name)).ToList();
        if (!OperatingSystem.IsWindows())
        {
            folders.Add(Path.Combine(home, "Library"));
            return folders;
        }

        // Windows lets the user move these to another place, such as another disk.
        List<string?> movedFolders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(home, "AppData"),
            Path.Combine(home, "AppData", "LocalLow")
        ];
        // OneDrive sets these. Someone can have one for home and one for work.
        List<string?> oneDriveFolders =
        [
            Path.Combine(home, "OneDrive"),
            Environment.GetEnvironmentVariable("OneDrive"),
            Environment.GetEnvironmentVariable("OneDriveConsumer"),
            Environment.GetEnvironmentVariable("OneDriveCommercial")
        ];
        foreach (string? oneDriveFolder in oneDriveFolders)
        {
            if (string.IsNullOrEmpty(oneDriveFolder))
            {
                continue;
            }
            movedFolders.Add(oneDriveFolder);
            movedFolders.AddRange(usualNames.Select(name => Path.Combine(oneDriveFolder, name)));
        }
        foreach (string? folder in movedFolders)
        {
            if (!string.IsNullOrEmpty(folder))
            {
                folders.Add(folder);
            }
        }
        return folders;
    }

    /// <summary>
    /// Opens a folder the user picked, and suggests an environment for it.
    /// usesGit only matters for a folder that does not use git yet.
    /// </summary>
    public static async Task<Project> OpenExisting(
        string folder, bool usesGit, CancellationToken cancellationToken = default)
    {
        ProjectMakerFolderStatus status = await StatusOf(folder, cancellationToken);
        if (status is ProjectMakerFolderStatus.UsesGit repository)
        {
            return MakeProject(repository.TopFolder, usesGit: true);
        }
        if (!usesGit)
        {
            return MakeProject(folder, usesGit: false);
        }
        string topFolder = status is ProjectMakerFolderStatus.HasNoCommits empty ? empty.TopFolder : folder;
        await StartGit(topFolder, cancellationToken);
        return MakeProject(topFolder, usesGit: true);
    }

    /// <summary>
    /// Explains what is wrong with a name for a new project, or returns null when it can be used.
    /// </summary>
    public static string? ProblemWithName(string name, string parentFolder)
    {
        string trimmedName = name.Trim();
        if (trimmedName.Contains('/') || trimmedName.Contains('\\') || trimmedName.StartsWith('.'))
        {
            return "Choose a name without slashes that does not start with a dot.";
        }
        const string forbiddenCharacters = ":*?\"<>|";
        if (trimmedName.Any(letter => forbiddenCharacters.Contains(letter) || char.IsControl(letter)))
        {
            return "Windows does not allow these characters in a name: : * ? \" < > |";
        }
        if (trimmedName.EndsWith('.'))
        {
            return "Choose a name that does not end with a dot.";
        }
        if (IsNameOfDevice(trimmedName))
        {
            return $"Windows uses the name \"{trimmedName}\" for something else. Choose another one.";
        }
        if (trimmedName.Length > 0 && parentFolder.Length > 0 && Path.Exists(Path.Combine(parentFolder, trimmedName)))
        {
            return $"There is already something called \"{trimmedName}\" in that folder.";
        }
        return null;
    }

    /// <summary>
    /// Old programs use these names for devices such as a printer. That also counts with an ending: "con.txt".
    /// </summary>
    private static bool IsNameOfDevice(string name)
    {
        string nameWithoutEnding = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (nameWithoutEnding is "CON" or "PRN" or "AUX" or "NUL")
        {
            return true;
        }
        const int lengthWithNumber = 4;
        bool startsLikePort = nameWithoutEnding.StartsWith("COM", StringComparison.Ordinal)
            || nameWithoutEnding.StartsWith("LPT", StringComparison.Ordinal);
        return startsLikePort && nameWithoutEnding.Length == lengthWithNumber && char.IsDigit(nameWithoutEnding[^1]);
    }

    /// <summary>Makes a new folder with an empty project.</summary>
    public static async Task<Project> CreateNew(
        string name, string parentFolder, bool usesGit, CancellationToken cancellationToken = default)
    {
        string trimmedName = name.Trim();
        if (trimmedName.Length == 0)
        {
            throw new CrosscodeError("Give the project a name.");
        }
        if (ProblemWithName(trimmedName, parentFolder) is { } problem)
        {
            throw new CrosscodeError(problem);
        }
        string folder = Path.Combine(parentFolder, trimmedName);
        Directory.CreateDirectory(folder);
        if (usesGit)
        {
            try
            {
                await StartGit(folder, cancellationToken);
            }
            catch
            {
                RemoveUnfinishedProject(folder);
                throw;
            }
        }
        return MakeProject(folder, usesGit);
    }

    /// <summary>Otherwise the user could not try again with the same name.</summary>
    private static void RemoveUnfinishedProject(string folder)
    {
        try
        {
            PathTools.DeleteFolder(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The first problem is the one that the user has to hear about.
        }
    }

    /// <summary>Makes a repository and commits the files that are there.</summary>
    private static async Task StartGit(string folder, CancellationToken cancellationToken)
    {
        string ignoreFile = Path.Combine(folder, ".gitignore");
        if (!File.Exists(ignoreFile))
        {
            await File.WriteAllTextAsync(ignoreFile, IgnoredFiles.List, cancellationToken);
        }
        var git = new Git(folder);
        await git.Run(["init", "--initial-branch", "main"], cancellationToken: cancellationToken);
        await git.Run(["add", "--all"], cancellationToken: cancellationToken);
        // Separate copies are made from a commit, so there must be one.
        string message = $"Start {PathTools.LastPart(folder)}";
        await git.Run(["commit", "--allow-empty", "--message", message], cancellationToken: cancellationToken);
    }

    internal static Project MakeProject(string folder, bool usesGit)
    {
        var environment = new WorkEnvironment("Default", CommandSuggester.CheckCommand(folder));
        return new Project(PathTools.LastPart(folder), folder, [environment]) { UsesGit = usesGit };
    }
}

/// <summary>Suggests a check command by looking at which files a project has.</summary>
public static class CommandSuggester
{
    /// <summary>The installer for Windows has no program called "python3".</summary>
    private static readonly string Python = OperatingSystem.IsWindows() ? "python" : "python3";

    private static readonly (string File, string Command)[] CheckCommands =
    [
        ("go.mod", "go test ./..."),
        ("Package.swift", "swift test"),
        ("Cargo.toml", "cargo test"),
        ("package.json", "npm test"),
        ("pyproject.toml", $"{Python} -m pytest"),
        ("Makefile", "make test")
    ];

    /// <summary>Empty when no file tells how to check the project.</summary>
    public static string CheckCommand(string projectFolder)
    {
        foreach ((string file, string command) in CheckCommands)
        {
            if (File.Exists(Path.Combine(projectFolder, file)))
            {
                return command;
            }
        }
        return "";
    }
}

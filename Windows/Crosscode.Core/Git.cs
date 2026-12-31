namespace Crosscode.Core;

/// <summary>A branch in the user's repository.</summary>
/// <param name="IsCurrent">True for the branch that is open in the project folder.</param>
/// <param name="IsOpenElsewhere">
/// True when another worktree has it open. Git then refuses to open it in the project folder too.
/// </param>
public sealed record Branch(string Name, bool IsCurrent = false, bool IsOpenElsewhere = false)
{
    public string Id => Name;
}

/// <summary>Runs git in one folder.</summary>
/// <param name="RecordFolder">
/// Set when an agent works in the project folder itself. Git then keeps its own files here
/// instead of in the project, and does not use the user's git settings.
/// </param>
public sealed record Git(string Folder, string? RecordFolder = null)
{
    /// <summary>A place without files. Git looks for hooks there, and finds none.</summary>
    private static readonly string NoHooksFolder = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    private List<string> SharedOptions
    {
        get
        {
            List<string> options = [];
            if (OperatingSystem.IsWindows())
            {
                // Without this, git can't write files whose path has more than 260 characters.
                // A copy of a project has a longer path than the project itself.
                options.AddRange(["-c", "core.longpaths=true"]);
            }
            if (RecordFolder is not null)
            {
                options.AddRange([
                    "--git-dir", RecordFolder, "--work-tree", Folder,
                    "-c", "user.name=Crosscode", "-c", "user.email=crosscode@localhost",
                    "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={NoHooksFolder}", "-c", "core.autocrlf=false"
                ]);
            }
            return options;
        }
    }

    /// <summary>Fails when git is not on this computer.</summary>
    internal static string FindProgram()
    {
        return ToolFinder.Shared.PathOf("git") ?? throw new CrosscodeError(
            "Git is not installed. Install it in Settings, under \"Git and languages\", then try again.");
    }

    /// <summary>Runs git and returns what it printed.</summary>
    /// <param name="exitCodeForNothingFound">
    /// Some commands, such as a search, end with their own exit code when they find nothing.
    /// Null for all other commands.
    /// </param>
    public async Task<string> Run(
        IReadOnlyList<string> arguments, string input = "", int? exitCodeForNothingFound = null,
        CancellationToken cancellationToken = default)
    {
        string program = FindProgram();
        var request = new CommandRequest(program, [.. SharedOptions, .. arguments], Folder) { Input = input };
        CommandResult result = await CommandRunner.Run(request, cancellationToken: cancellationToken);
        if (result.ExitCode != 0 && result.ExitCode != exitCodeForNothingFound)
        {
            string reason = result.ErrorOutput.Trim();
            throw new CrosscodeError($"Git could not finish \"git {CommandName(arguments)}\": {reason}");
        }
        return result.Output;
    }

    /// <summary>Example: "commit" for "-c user.name=Ann commit".</summary>
    private static string CommandName(IReadOnlyList<string> arguments)
    {
        int position = 0;
        while (position < arguments.Count && arguments[position] == "-c")
        {
            // The setting comes after "-c".
            position += 2;
        }
        return position < arguments.Count ? arguments[position] : "";
    }

    /// <summary>Makes a commit of the files that were added, also when there are none.</summary>
    public async Task Commit(string message, CancellationToken cancellationToken = default)
    {
        List<string> arguments = [.. await MissingIdentity(cancellationToken)];
        arguments.AddRange(["commit", "--allow-empty", "--message", message]);
        await Run(arguments, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Options with a name and an address for commits, for a user who never told git theirs.
    /// On a Mac, git makes these up from the names of the user and the computer. On Windows it
    /// refuses to make a commit, so this does the same there. Empty when git knows them.
    /// </summary>
    private async Task<List<string>> MissingIdentity(CancellationToken cancellationToken)
    {
        // Git gets its own name and address for a record folder.
        if (!OperatingSystem.IsWindows() || RecordFolder is not null)
        {
            return [];
        }
        List<string> options = [];
        const int isNotSet = 1;
        string name = await Run(["config", "user.name"], exitCodeForNothingFound: isNotSet, cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(name))
        {
            options.AddRange(["-c", $"user.name={Environment.UserName}"]);
        }
        string address = await Run(["config", "user.email"], exitCodeForNothingFound: isNotSet, cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(address))
        {
            options.AddRange(["-c", $"user.email={Environment.UserName}@{Environment.MachineName}"]);
        }
        return options;
    }

    private async Task<string> RunForOneLine(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        string output = await Run(arguments, cancellationToken: cancellationToken);
        return output.Trim();
    }

    public async Task<string> TopFolder(CancellationToken cancellationToken = default)
    {
        string folder = await RunForOneLine(["rev-parse", "--show-toplevel"], cancellationToken);
        // Git writes "C:/code/shop", and everything else on Windows expects "C:\code\shop".
        return OperatingSystem.IsWindows() ? Path.GetFullPath(folder) : folder;
    }

    /// <summary>Where the folder is inside its repository, such as "apps/web/". Empty at the top.</summary>
    public Task<string> PathInRepository(CancellationToken cancellationToken = default)
    {
        return RunForOneLine(["rev-parse", "--show-prefix"], cancellationToken);
    }

    public Task<string> HeadCommit(CancellationToken cancellationToken = default)
    {
        return RunForOneLine(["rev-parse", "HEAD"], cancellationToken);
    }

    public Task<string> CurrentBranch(CancellationToken cancellationToken = default)
    {
        return RunForOneLine(["rev-parse", "--abbrev-ref", "HEAD"], cancellationToken);
    }

    public async Task<bool> HasUncommittedChanges(CancellationToken cancellationToken = default)
    {
        string output = await RunForOneLine(["status", "--porcelain"], cancellationToken);
        return output.Length > 0;
    }

    /// <summary>
    /// The branches on this computer. The current one comes first, then the ones with the newest commits.
    /// </summary>
    public async Task<ValueList<Branch>> Branches(CancellationToken cancellationToken = default)
    {
        // Example of a row: "*", the name "main" and the folder that has it open, with a zero byte in between.
        const string format = "%(HEAD)%00%(refname:lstrip=2)%00%(worktreepath)";
        const int partCount = 3;
        string output = await Run(
            ["for-each-ref", "--sort=-committerdate", "--format", format, "refs/heads"],
            cancellationToken: cancellationToken);
        List<Branch> currentBranches = [];
        List<Branch> otherBranches = [];
        foreach (string row in output.Lines())
        {
            string[] parts = row.Split('\0');
            if (parts.Length != partCount)
            {
                continue;
            }
            if (parts[0] == "*")
            {
                currentBranches.Add(new Branch(parts[1], IsCurrent: true));
            }
            else
            {
                otherBranches.Add(new Branch(parts[1], IsOpenElsewhere: parts[2].Length > 0));
            }
        }
        return [.. currentBranches, .. otherBranches];
    }

    /// <summary>
    /// Opens another branch in this folder. Git refuses when that would overwrite uncommitted edits.
    /// </summary>
    public Task SwitchBranch(string branch, CancellationToken cancellationToken = default)
    {
        return Run(["switch", "--quiet", "--no-guess", branch], cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The new branch starts at startBranch, or at the last commit in this folder when that is null.
    /// </summary>
    public Task AddWorktree(
        string path, string branch, string? startBranch = null, CancellationToken cancellationToken = default)
    {
        string start = startBranch is null ? "HEAD" : FullNameOfBranch(startBranch);
        return Run(["worktree", "add", "--no-track", "-b", branch, path, start], cancellationToken: cancellationToken);
    }

    /// <summary>The full name can't be mistaken for a tag with the same name.</summary>
    internal static string FullNameOfBranch(string branch) => $"refs/heads/{branch}";
}

/// <summary>
/// The folder where an agent works.
///
/// Discarding changes deletes files. In a separate copy that is safe, so this type
/// accepts any folder inside Crosscode's own worktrees folder.
///
/// The user's project folder is only accepted together with a change record in
/// Crosscode's own folder, which says how the files were before. Git commands then
/// use that record, so they never touch the user's own repository.
/// </summary>
public sealed class Worktree
{
    private static readonly string[] DiffOptions =
        ["-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", "--no-renames", "--unified=3"];

    public Git Git { get; }

    public Worktree(Workspace workspace, Storage storage)
    {
        string folder = Path.GetFullPath(workspace.Folder);
        if (workspace.RecordFolder is not null)
        {
            string record = Path.GetFullPath(workspace.RecordFolder);
            if (!PathTools.IsInside(record, storage.ChangeRecordsFolder))
            {
                throw new CrosscodeError(
                    $"Crosscode will not change {folder} because its record of changes is in the wrong place.");
            }
            Git = new Git(folder, record);
            return;
        }
        if (!PathTools.IsInside(folder, storage.WorktreesFolder))
        {
            throw new CrosscodeError(
                $"Crosscode will not change {workspace.Folder} because it is outside its own work folder.");
        }
        Git = new Git(folder);
    }

    /// <summary>Everything that changed since the last accepted step, including new files.</summary>
    public async Task<ValueList<FileDiff>> UncommittedDiff(CancellationToken cancellationToken = default)
    {
        await Git.Run(["add", "--all"], cancellationToken: cancellationToken);
        string output = await Git.Run([.. DiffOptions, "--cached", "HEAD"], cancellationToken: cancellationToken);
        return DiffParser.Parse(output);
    }

    public async Task<ValueList<FileDiff>> Diff(
        string before, string after, CancellationToken cancellationToken = default)
    {
        string output = await Git.Run([.. DiffOptions, before, after], cancellationToken: cancellationToken);
        return DiffParser.Parse(output);
    }

    /// <summary>Returns the name of the new commit.</summary>
    public async Task<string> CommitAll(string message, CancellationToken cancellationToken = default)
    {
        await Git.Run(["add", "--all"], cancellationToken: cancellationToken);
        await Git.Commit(message, cancellationToken);
        return await Git.HeadCommit(cancellationToken);
    }

    /// <summary>Puts the files back to how they were at the commit.</summary>
    public async Task Reset(string commit, CancellationToken cancellationToken = default)
    {
        await Git.Run(["reset", "--hard", commit], cancellationToken: cancellationToken);
        await Git.Run(["clean", "--force", "-d"], cancellationToken: cancellationToken);
    }
}

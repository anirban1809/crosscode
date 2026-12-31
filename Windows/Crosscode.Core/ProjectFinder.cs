using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>An agent that knows a project.</summary>
public enum FoundProjectSource
{
    ClaudeCode,
    ClaudeDesktop,
    Codex,
    Cursor,
    Antigravity
}

public static class FoundProjectSources
{
    public static readonly ValueList<FoundProjectSource> All =
    [
        FoundProjectSource.ClaudeCode, FoundProjectSource.ClaudeDesktop, FoundProjectSource.Codex,
        FoundProjectSource.Cursor, FoundProjectSource.Antigravity
    ];

    /// <summary>Also the text to show to the user.</summary>
    public static string RawValue(this FoundProjectSource source) => source switch
    {
        FoundProjectSource.ClaudeCode => "Claude Code",
        FoundProjectSource.ClaudeDesktop => "Claude desktop",
        FoundProjectSource.Codex => "Codex",
        FoundProjectSource.Cursor => "Cursor",
        FoundProjectSource.Antigravity => "Antigravity",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };
}

/// <summary>A project that another coding agent on this computer already knows.</summary>
/// <param name="Project">Ready to add, with the environments that were found.</param>
/// <param name="LastUsed">Null when none of the agents says.</param>
public sealed record FoundProject(Project Project, ValueList<FoundProjectSource> Sources, DateTimeOffset? LastUsed)
{
    public string Id => Project.Folder;

    public int VariableCount => Project.Environments.Sum(environment => environment.Variables.Count);
}

/// <summary>Looks through the files of other coding agents for projects. It only reads them.</summary>
public sealed class ProjectFinder
{
    /// <summary>
    /// Each folder starts git twice. Doing them all at once would slow the computer down.
    /// </summary>
    private const int FoldersAtOnce = 8;

    private static readonly StringComparer PathComparer = StringComparer.FromComparison(PathTools.Comparison);

    private readonly string home;
    /// <summary>Where apps keep their settings.</summary>
    private readonly string supportFolder;
    /// <summary>Where Windows keeps the files of apps from its store. Null on other systems.</summary>
    private readonly string? storeAppsFolder;

    public ProjectFinder() : this(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
    {
        if (OperatingSystem.IsWindows())
        {
            // An administrator can put this folder on another drive.
            supportFolder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
    }

    public ProjectFinder(string home)
    {
        this.home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        supportFolder = SupportFolderIn(this.home);
        storeAppsFolder = OperatingSystem.IsWindows() ? Path.Combine(this.home, "AppData", "Local", "Packages") : null;
    }

    internal static string SupportFolderIn(string home)
    {
        return OperatingSystem.IsWindows()
            ? Path.Combine(home, "AppData", "Roaming")
            : Path.Combine(home, "Library", "Application Support");
    }

    /// <summary>A folder that one agent mentions.</summary>
    private sealed record Mention(string Folder, FoundProjectSource Source, DateTimeOffset? LastUsed);

    /// <summary>Finds all projects, the last used ones first.</summary>
    public async Task<ValueList<FoundProject>> Find(CancellationToken cancellationToken = default)
    {
        List<Mention> mentions = [
            .. ClaudeCodeMentions(),
            .. ClaudeDesktopMentions(),
            .. CodexMentions(),
            .. EditorMentions("Cursor", FoundProjectSource.Cursor),
            .. EditorMentions("Antigravity", FoundProjectSource.Antigravity)
        ];

        // Agents can write the same folder in different ways, which Windows allows.
        var mentionsByFolder = new SortedDictionary<string, List<Mention>>(PathComparer);
        foreach (Mention mention in mentions)
        {
            string? folder = CleanFolder(ProjectFolderOf(mention.Folder));
            if (folder is null || !IsProject(folder))
            {
                continue;
            }
            if (!mentionsByFolder.TryGetValue(folder, out List<Mention>? mentionsOfFolder))
            {
                mentionsOfFolder = [];
                mentionsByFolder[folder] = mentionsOfFolder;
            }
            mentionsOfFolder.Add(mention);
        }

        var found = new Dictionary<string, FoundProject>(PathComparer);
        foreach (string[] folders in mentionsByFolder.Keys.Chunk(FoldersAtOnce))
        {
            Project?[] projects = await Task.WhenAll(folders.Select(folder => MakeProject(folder, cancellationToken)));
            for (int i = 0; i < folders.Length; i++)
            {
                if (projects[i] is { } project)
                {
                    // Two folders can belong to the same git project.
                    FoundProject entry = found.GetValueOrDefault(project.Folder, new FoundProject(project, [], null));
                    found[project.Folder] = AddMentions(entry, mentionsByFolder[folders[i]]);
                }
            }
        }
        return found.Values
            .OrderByDescending(entry => entry.LastUsed ?? DateTimeOffset.MinValue)
            .ThenBy(entry => entry.Project.Name, SkillFinder.NaturalOrder)
            .ToValueList();
    }

    private static FoundProject AddMentions(FoundProject entry, List<Mention> mentions)
    {
        ValueList<FoundProjectSource> sources = entry.Sources;
        DateTimeOffset? lastUsed = entry.LastUsed;
        foreach (Mention mention in mentions)
        {
            if (!sources.Contains(mention.Source))
            {
                sources = sources.Adding(mention.Source);
            }
            if (lastUsed is null || mention.LastUsed > lastUsed)
            {
                lastUsed = mention.LastUsed;
            }
        }
        return entry with { Sources = sources, LastUsed = lastUsed };
    }

    // MARK: Which folders count

    /// <summary>
    /// Claude makes copies of a project inside it. Those belong to the project itself.
    /// Example: "/code/shop/.claude/worktrees/calm-owl" becomes "/code/shop".
    /// </summary>
    internal static string ProjectFolderOf(string folder)
    {
        // Both ways to write a path have the same length, so the position is right for the original too.
        int copyFolder = folder.Replace('\\', '/').IndexOf("/.claude/worktrees/", StringComparison.Ordinal);
        return copyFolder < 0 ? folder : folder[..copyFolder];
    }

    /// <summary>
    /// Writes a folder in the way of this system: "c:/code/shop" becomes "C:\code\shop" on Windows.
    /// Null when it is not a full path, such as a folder on another computer.
    /// </summary>
    private static string? CleanFolder(string folder)
    {
        string path = FolderLinks.WithoutLongPathMark(folder);
        if (OperatingSystem.IsWindows())
        {
            path = FilePaths.WithWindowsSeparators(path);
        }
        // Looking at a folder in the network can take very long when the other computer is off.
        if (!Path.IsPathFullyQualified(path) || FilePaths.IsNetworkPath(path))
        {
            return null;
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private bool IsProject(string folder)
    {
        if (FoldersWithoutProjects().Any(other => PathTools.IsSameOrInside(folder, other)))
        {
            return false;
        }
        if (PathTools.IsSameOrInside(home, folder))
        {
            // The home folder itself, or one that holds it.
            return false;
        }
        return Directory.Exists(folder);
    }

    private List<string> FoldersWithoutProjects()
    {
        List<string> folders = [
            Path.Combine(home, ".claude"), Path.Combine(home, ".codex"),
            // Codex makes a folder here for each chat without a project.
            Path.Combine(home, "Documents", "Codex")
        ];
        if (OperatingSystem.IsWindows())
        {
            string windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string temporaryFolder = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            folders.AddRange([Path.Combine(home, "AppData"), temporaryFolder, windowsFolder]);
        }
        else
        {
            folders.AddRange([Path.Combine(home, "Library"), "/tmp", "/private/tmp", "/private/var", "/var"]);
        }
        return folders;
    }

    /// <summary>Null when the folder can't be a project, for example the Documents folder.</summary>
    private static async Task<Project?> MakeProject(string folder, CancellationToken cancellationToken)
    {
        ProjectMakerFolderStatus status;
        try
        {
            status = await ProjectMaker.StatusOf(folder, cancellationToken);
        }
        catch (CrosscodeError)
        {
            return null;
        }
        // Importing must not change the folder, so it does not start git either.
        Project project = status is ProjectMakerFolderStatus.UsesGit usesGit
            ? ProjectMaker.MakeProject(usesGit.TopFolder, usesGit: true)
            : ProjectMaker.MakeProject(folder, usesGit: false);
        return AddEnvironments(project);
    }

    // MARK: Projects of each agent

    private List<Mention> ClaudeCodeMentions()
    {
        List<Mention> mentions = [];
        if (ReadJson(Path.Combine(home, ".claude.json")).Object("projects") is not { } projects)
        {
            return mentions;
        }
        foreach ((string folder, _) in projects)
        {
            string chatFolder = Path.Combine(home, ".claude", "projects", ClaudeChatFolderName(folder));
            mentions.Add(new Mention(folder, FoundProjectSource.ClaudeCode, ChangeDateOf(chatFolder)));
        }
        return mentions;
    }

    /// <summary>
    /// Claude keeps the chats of "/code/my shop" in a folder called "-code-my-shop",
    /// and those of "C:\code\my shop" in "C--code-my-shop".
    /// </summary>
    internal static string ClaudeChatFolderName(string folder)
    {
        return string.Concat(folder.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-'));
    }

    private List<Mention> ClaudeDesktopMentions()
    {
        List<Mention> mentions = [];
        foreach (string appFolder in ClaudeDesktopFolders())
        {
            foreach (string file in JsonFilesBelow(Path.Combine(appFolder, "claude-code-sessions")))
            {
                JsonObject? session = ReadJson(file);
                // The first is the project, the second can be a copy of it.
                string? folder = session.Text("originCwd") ?? session.Text("cwd");
                if (folder is not null)
                {
                    DateTimeOffset? lastUsed = ReadDate(session.Number("lastActivityAt"));
                    mentions.Add(new Mention(folder, FoundProjectSource.ClaudeDesktop, lastUsed));
                }
            }
        }
        return mentions;
    }

    /// <summary>
    /// Windows keeps the settings of an app in another place when it was installed as a package.
    /// The name of that place starts with the name of the app.
    /// </summary>
    private List<string> ClaudeDesktopFolders()
    {
        List<string> folders = [Path.Combine(supportFolder, "Claude")];
        if (storeAppsFolder is not null)
        {
            foreach (string package in SkillFinder.SubfoldersOf(storeAppsFolder))
            {
                if (Path.GetFileName(package).StartsWith("Claude_", StringComparison.OrdinalIgnoreCase))
                {
                    folders.Add(Path.Combine(package, "LocalCache", "Roaming", "Claude"));
                }
            }
        }
        return folders;
    }

    private static string[] JsonFilesBelow(string folder)
    {
        // Folders that can't be read are skipped, and so are links, which could go around in circles.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json", options) : [];
    }

    /// <summary>Null when there is no date, or a number that can't be one.</summary>
    private static DateTimeOffset? ReadDate(double? milliseconds)
    {
        double lastPossible = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
        bool isDate = milliseconds >= 0 && milliseconds <= lastPossible;
        return isDate ? DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds!.Value) : null;
    }

    private List<Mention> CodexMentions()
    {
        string text = SkillFile.ReadIfPossible(Path.Combine(home, ".codex", "config.toml")) ?? "";
        return CodexFolders(text)
            .Select(folder => new Mention(folder, FoundProjectSource.Codex, LastUsed: null))
            .ToList();
    }

    /// <summary>
    /// Codex has a line for each project in its settings, such as:
    /// [projects."/code/my shop"] or [projects.'C:\code\my shop']
    /// </summary>
    internal static List<string> CodexFolders(string settings)
    {
        const string start = "[projects.";
        List<string> folders = [];
        foreach (string line in settings.Lines())
        {
            string trimmedLine = line.Trim();
            if (!trimmedLine.StartsWith(start, StringComparison.Ordinal) || !trimmedLine.EndsWith(']'))
            {
                continue;
            }
            if (SimpleToml.ReadText(trimmedLine[start.Length..^1]) is { } folder)
            {
                folders.Add(folder);
            }
        }
        return folders;
    }

    /// <summary>
    /// Cursor and Antigravity are made from Visual Studio Code, which keeps one
    /// small file for each folder that was opened.
    /// </summary>
    private List<Mention> EditorMentions(string appName, FoundProjectSource source)
    {
        List<Mention> mentions = [];
        string storageFolder = Path.Combine(supportFolder, appName, "User", "workspaceStorage");
        foreach (string entry in SkillFinder.SubfoldersOf(storageFolder))
        {
            string? address = ReadJson(Path.Combine(entry, "workspace.json")).Text("folder");
            if (address is not null && FolderFromAddress(address) is { } folder)
            {
                mentions.Add(new Mention(folder, source, ChangeDateOf(entry)));
            }
        }
        return mentions;
    }

    /// <summary>
    /// Example: "file:///c%3A/code/my%20shop" becomes "c:/code/my shop".
    /// Null for a folder that is not on this computer.
    /// </summary>
    internal static string? FolderFromAddress(string address)
    {
        const string start = "file://";
        if (!address.StartsWith(start, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string path = Uri.UnescapeDataString(address[start.Length..]);
        if (!path.StartsWith('/'))
        {
            // The name of another computer comes first here.
            return null;
        }
        // The slash in front of a drive belongs to the address, not to the path.
        return FilePaths.StartsWithDrive(path[1..]) ? path[1..] : path;
    }

    // MARK: Environments

    private static Project AddEnvironments(Project project)
    {
        WorkEnvironment first = project.Environments[0] with { Variables = ClaudeVariables(project.Folder) };
        ValueList<WorkEnvironment> environments = project.Environments.Replacing(0, first);
        return project with { Environments = environments.AddingAll(CodexEnvironments(project.Folder)) };
    }

    private static ValueList<WorkEnvironmentVariable> ClaudeVariables(string folder)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        // The local file comes last, because it replaces values from the shared one.
        string[] fileNames = ["settings.json", "settings.local.json"];
        foreach (string fileName in fileNames)
        {
            JsonObject? variables = ReadJson(Path.Combine(folder, ".claude", fileName)).Object("env");
            foreach (string name in variables?.Select(entry => entry.Key) ?? [])
            {
                if (variables.Text(name) is { } value)
                {
                    values[name] = value;
                }
            }
        }
        return values.Select(entry => new WorkEnvironmentVariable(entry.Key, entry.Value)).ToValueList();
    }

    private static List<WorkEnvironment> CodexEnvironments(string folder)
    {
        List<WorkEnvironment> environments = [];
        foreach (string file in SkillFinder.SubfoldersOf(Path.Combine(folder, ".codex", "environments")))
        {
            if (Path.GetExtension(file) != ".toml" || SkillFile.ReadIfPossible(file) is not { } text)
            {
                continue;
            }
            List<SimpleToml.Section> sections = SimpleToml.ReadSections(text);
            string name = sections[0].Values.GetValueOrDefault("name", "Codex");
            SimpleToml.Section? testAction = sections.FirstOrDefault(section =>
                section.Name == "actions" && section.Values.GetValueOrDefault("icon") == "test");
            // The test command is all that is used from this file, so without one there is nothing to import.
            if (testAction?.Values.GetValueOrDefault("command") is { } checkCommand)
            {
                environments.Add(new WorkEnvironment(name, checkCommand));
            }
        }
        return environments;
    }

    // MARK: Reading files

    /// <summary>
    /// Null when the file does not exist or has something else in it. Then there is nothing to import from it.
    /// </summary>
    private static JsonObject? ReadJson(string file)
    {
        return SkillFile.ReadIfPossible(file) is { } text ? Json.ReadObject(text) : null;
    }

    private static DateTimeOffset? ChangeDateOf(string path)
    {
        // For something that does not exist, .NET gives a date in the year 1601.
        return Path.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)) : null;
    }
}

using System.Globalization;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Where a skill comes from.</summary>
public enum SkillOrigin
{
    Personal,
    Project,
    Plugin,
    /// <summary>Comes from the user's account on claude.ai.</summary>
    Account,
    Other
}

public static class SkillOrigins
{
    /// <summary>Also the text to show to the user.</summary>
    public static string RawValue(this SkillOrigin origin) => origin switch
    {
        SkillOrigin.Personal => "Personal",
        SkillOrigin.Project => "Project",
        SkillOrigin.Plugin => "Agent plugin",
        SkillOrigin.Account => "claude.ai",
        SkillOrigin.Other => "Other",
        _ => throw new ArgumentOutOfRangeException(nameof(origin))
    };
}

/// <summary>Instructions for a certain kind of work, which an agent reads when it needs them.</summary>
/// <param name="Name">The skill of a plugin has the plugin's name in front, such as "tools:pdf".</param>
/// <param name="Harness">The agent that has this skill.</param>
/// <param name="File">The path of the file with the instructions. Null when Crosscode could not find it.</param>
public sealed record Skill(string Name, string Details, SkillOrigin Origin, HarnessKind Harness, string? File = null)
{
    public string Id => string.Join("/", Harness.RawValue(), Origin.RawValue(), Name);

    /// <summary>The name without the plugin.</summary>
    public string ShortName => Name[(Name.LastIndexOf(':') + 1)..];

    /// <summary>Example: "/grill-me"</summary>
    public string TypedText => "/" + ShortName;
}

/// <summary>
/// Finds the skills that the user added to an agent. Skills that come with the agent itself are left out.
/// None of this uses up the user's plan.
/// </summary>
public static class SkillFinder
{
    private static readonly TimeSpan TimeToWait = TimeSpan.FromSeconds(20);

    private static string HomeFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>`folder` is where the agent would work. A project can have skills of its own.</summary>
    public static async Task<ValueList<Skill>> Find(
        HarnessKind kind, string folder, CancellationToken cancellationToken = default)
    {
        string program = ToolFinder.Shared.PathOf(kind.CommandName())
            ?? throw new CrosscodeError($"{kind.Name()} is not installed.");
        List<Skill> skills;
        switch (kind)
        {
            case HarnessKind.ClaudeCode:
            case HarnessKind.OpenRouter:
                skills = await AskClaudeCode(program, folder, cancellationToken);
                break;
            case HarnessKind.Codex:
                skills = await AskCodex(program, folder, cancellationToken);
                break;
            case HarnessKind.Antigravity:
                // Asking the program would add an empty conversation to the user's history.
                skills = ReadAntigravitySkills(folder, HomeFolder);
                break;
            default:
                skills = ReadSkillFolders(kind, folder, HomeFolder);
                break;
        }
        return skills.OrderBy(skill => skill.Name, NaturalOrder).ToValueList();
    }

    /// <summary>The order that File Explorer uses: "step 2" comes before "step 10".</summary>
    internal static StringComparer NaturalOrder => StringComparer.Create(
        CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// <summary>Starts the program, sends the messages, and returns the first message that is an answer.</summary>
    private static async Task<string> Ask(
        HarnessKind kind, CommandRequest request, IReadOnlyList<string> messages, Func<JsonObject, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        string? answer = null;
        await CommandRunner.Converse(request, messages, TimeToWait, line =>
        {
            if (Json.ReadObject(line) is not { } message || !isAnswer(message))
            {
                return false;
            }
            Volatile.Write(ref answer, line);
            return true;
        }, cancellationToken);
        return Volatile.Read(ref answer) ?? throw new CrosscodeError(
            $"Did not list its skills. Run \"{kind.CommandName()}\" in Terminal to check it.");
    }

    // MARK: Claude Code

    private static async Task<List<Skill>> AskClaudeCode(
        string program, string folder, CancellationToken cancellationToken)
    {
        // The last option keeps it from starting the tool servers of the project, which can be slow.
        string[] arguments = [.. HarnessChecker.ClaudeArguments, "--strict-mcp-config"];
        var request = new CommandRequest(program, arguments, folder);
        string line = await Ask(
            HarnessKind.ClaudeCode, request, [HarnessChecker.ClaudeGreeting],
            message => message.Text("type") == "control_response", cancellationToken);
        return ReadClaudeSkills(line, new ClaudeSkillFiles(folder, HomeFolder));
    }

    /// <summary>Claude Code lists skills and its built-in commands together.</summary>
    internal static List<Skill> ReadClaudeSkills(string line, ClaudeSkillFiles files)
    {
        JsonObject? answer = Json.ReadObject(line).Object("response").Object("response");
        List<Skill> skills = [];
        foreach (JsonObject entry in answer.Objects("commands"))
        {
            bool isBuiltIn = entry.Flag("builtin") ?? false;
            if (isBuiltIn || entry.Text("name") is not { } name || entry.Text("source") is not { } source)
            {
                continue;
            }
            string details = entry.Text("description") ?? "";
            // Such as " (user)". The list shows the origin in its own place.
            if (entry.Text("descriptionEnding") is { } ending && details.EndsWith(ending, StringComparison.Ordinal))
            {
                details = details[..^ending.Length];
            }
            SkillOrigin origin = ClaudeOrigin(source);
            skills.Add(new Skill(name, details, origin, HarnessKind.ClaudeCode, files.Find(name, origin)));
        }
        return skills;
    }

    private static SkillOrigin ClaudeOrigin(string source) => source switch
    {
        "user" => SkillOrigin.Personal,
        "project" or "local" => SkillOrigin.Project,
        "plugin" => SkillOrigin.Plugin,
        "synced" => SkillOrigin.Account,
        _ => SkillOrigin.Other
    };

    // MARK: Codex

    private static async Task<List<Skill>> AskCodex(string program, string folder, CancellationToken cancellationToken)
    {
        var request = new CommandRequest(program, ["app-server"], folder);
        const int skillListId = 2;
        var question = new JsonObject
        {
            ["id"] = skillListId,
            ["method"] = "skills/list",
            ["params"] = new JsonObject { ["cwds"] = new JsonArray(folder) }
        };
        string[] messages = [.. HarnessChecker.CodexGreeting, question.ToLine()];
        string line = await Ask(
            HarnessKind.Codex, request, messages, message => message.Whole("id") == skillListId, cancellationToken);
        if (Json.ReadObject(line).Object("error") is { } error)
        {
            throw new CrosscodeError(error.Text("message") ?? "Codex did not list its skills.");
        }
        return ReadCodexSkills(line);
    }

    internal static List<Skill> ReadCodexSkills(string line)
    {
        List<Skill> skills = [];
        foreach (JsonObject folder in Json.ReadObject(line).Object("result").Objects("data"))
        {
            foreach (JsonObject entry in folder.Objects("skills"))
            {
                bool isEnabled = entry.Flag("enabled") ?? true;
                string scope = entry.Text("scope") ?? "";
                bool comesWithCodex = scope == "system";
                if (!isEnabled || comesWithCodex || entry.Text("name") is not { } name)
                {
                    continue;
                }
                string? path = entry.Text("path");
                if (path is not null)
                {
                    path = FolderLinks.WithoutLongPathMark(path);
                }
                string details = entry.Text("description") ?? "";
                skills.Add(new Skill(name, details, CodexOrigin(scope, path ?? ""), HarnessKind.Codex, path));
            }
        }
        return skills;
    }

    /// <summary>Codex counts the skills of plugins as the user's own. Only their place tells them apart.</summary>
    private static SkillOrigin CodexOrigin(string scope, string path)
    {
        if (path.Replace('\\', '/').Contains("/.codex/plugins/", StringComparison.Ordinal))
        {
            return SkillOrigin.Plugin;
        }
        return scope switch
        {
            "user" => SkillOrigin.Personal,
            "repo" => SkillOrigin.Project,
            _ => SkillOrigin.Other
        };
    }

    // MARK: Antigravity

    /// <summary>Antigravity accepts all of these names for its folder in a project.</summary>
    internal static readonly string[] AntigravityFolderNames = [".agents", ".agent", "_agents", "_agent"];

    /// <summary>
    /// Reads the folders that Antigravity's own guide names. When two skills have the same name,
    /// Antigravity uses the one that is closest to where it works, so that one comes first here.
    /// </summary>
    internal static List<Skill> ReadAntigravitySkills(string projectFolder, string homeFolder)
    {
        List<Skill> found = [];
        foreach (string folder in FoldersUpToProjectRoot(projectFolder))
        {
            foreach (string name in AntigravityFolderNames)
            {
                found.AddRange(ReadSettingsFolder(Path.Combine(folder, name), SkillOrigin.Project));
            }
        }
        string personalFolder = Path.Combine(homeFolder, ".gemini", "config");
        found.AddRange(ReadSettingsFolder(personalFolder, SkillOrigin.Personal));
        return KeepFirstOfEachName(found);
    }

    private static List<Skill> KeepFirstOfEachName(List<Skill> found) => found.DistinctBy(skill => skill.Name).ToList();

    // MARK: Other agents

    /// <summary>
    /// Reads the folders that the agent's own guide names. Leaves out the skills of plugins.
    /// The folder that is closest to where the agent works comes first, because the agent prefers it too.
    /// </summary>
    internal static List<Skill> ReadSkillFolders(HarnessKind kind, string projectFolder, string homeFolder)
    {
        (string[] personalPaths, string[] projectPaths) = SkillStorage.SkillPathsOf(kind);
        List<Skill> found = [];
        foreach (string folder in FoldersUpToProjectRoot(projectFolder))
        {
            foreach (string path in projectPaths)
            {
                found.AddRange(ReadSkills(FilePaths.InFolder(folder, path), SkillOrigin.Project, kind));
            }
        }
        foreach (string path in personalPaths)
        {
            found.AddRange(ReadSkills(FilePaths.InFolder(homeFolder, path), SkillOrigin.Personal, kind));
        }
        return KeepFirstOfEachName(found);
    }

    /// <summary>
    /// The folder itself and the ones above it, up to the one with the git data.
    /// Without git, only the folder itself.
    /// </summary>
    internal static List<string> FoldersUpToProjectRoot(string start)
    {
        string startFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(start));
        List<string> folders = [];
        string folder = startFolder;
        // The top of a drive, such as "C:\", has nothing above it.
        while (Path.GetDirectoryName(folder) is { } parent)
        {
            folders.Add(folder);
            if (Path.Exists(Path.Combine(folder, ".git")))
            {
                return folders;
            }
            folder = parent;
        }
        return [startFolder];
    }

    private static List<Skill> ReadSettingsFolder(string folder, SkillOrigin origin)
    {
        List<Skill> skills = ReadSkills(Path.Combine(folder, "skills"), origin, HarnessKind.Antigravity);
        List<string> turnedOffPlugins = ReadTurnedOffPlugins(Path.Combine(folder, "config.json"));
        foreach (string plugin in SubfoldersOf(Path.Combine(folder, "plugins")))
        {
            if (!turnedOffPlugins.Contains(Path.GetFileName(plugin)))
            {
                string skillFolder = Path.Combine(plugin, "skills");
                skills.AddRange(ReadSkills(skillFolder, SkillOrigin.Plugin, HarnessKind.Antigravity));
            }
        }
        return skills;
    }

    /// <summary>Reads lines such as {"plugins": {"swarm": {"enabled": false}}}</summary>
    private static List<string> ReadTurnedOffPlugins(string file)
    {
        // Most folders have no such file. All plugins are then on.
        string text = SkillFile.ReadIfPossible(file) ?? "";
        List<string> names = [];
        if (Json.ReadObject(text).Object("plugins") is not { } plugins)
        {
            return names;
        }
        foreach ((string name, JsonNode? value) in plugins)
        {
            if ((value as JsonObject).Flag("enabled") == false)
            {
                names.Add(name);
            }
        }
        return names;
    }

    private static List<Skill> ReadSkills(string folder, SkillOrigin origin, HarnessKind harness)
    {
        List<Skill> skills = [];
        foreach (string skillFolder in SubfoldersOf(folder))
        {
            string file = Path.Combine(skillFolder, "SKILL.md");
            if (SkillFile.ReadIfPossible(file) is not { } text)
            {
                // A folder without this file is not a skill.
                continue;
            }
            Dictionary<string, string> fields = SkillFile.Fields(text);
            string name = fields.GetValueOrDefault("name", Path.GetFileName(skillFolder));
            string details = fields.GetValueOrDefault("description", "");
            skills.Add(new Skill(name, details, origin, harness, file));
        }
        return skills;
    }

    /// <summary>
    /// Everything in the folder that is not hidden. This includes files, because a skill can be one file.
    /// </summary>
    internal static List<string> SubfoldersOf(string folder)
    {
        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Most of the folders that an agent looks in do not exist.
            return [];
        }
        return entries
            .Where(entry => !Path.GetFileName(entry).StartsWith('.'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}

using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Finds the files of Claude Code's skills. Claude Code only tells their names.</summary>
internal sealed class ClaudeSkillFiles
{
    private readonly List<string> projectFolders;
    private readonly string claudeFolder;

    public ClaudeSkillFiles(string projectFolder, string homeFolder)
    {
        projectFolders = SkillFinder.FoldersUpToProjectRoot(projectFolder);
        claudeFolder = Path.Combine(homeFolder, ".claude");
    }

    /// <summary>Null when the file is in a place that Crosscode does not know.</summary>
    public string? Find(string name, SkillOrigin origin)
    {
        // "tools:pdf" is the skill "pdf" of the plugin "tools".
        string[] nameParts = name.Split(':');
        string skillName = nameParts[^1];
        string? pluginName = nameParts.Length > 1 ? nameParts[0] : null;

        List<string> candidates = [];
        switch (origin)
        {
            case SkillOrigin.Personal:
                candidates = FilesOf(skillName, claudeFolder);
                break;
            case SkillOrigin.Project:
                foreach (string folder in projectFolders)
                {
                    candidates.AddRange(FilesOf(skillName, Path.Combine(folder, ".claude")));
                }
                break;
            case SkillOrigin.Plugin:
                foreach (string plugin in PluginFolders(pluginName))
                {
                    candidates.AddRange(FilesOf(skillName, plugin));
                }
                break;
            case SkillOrigin.Account:
                candidates = FilesFromAccounts(skillName, pluginName);
                break;
            case SkillOrigin.Other:
                break;
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private List<string> FilesFromAccounts(string skillName, string? pluginName)
    {
        List<string> files = [];
        if (pluginName is not null)
        {
            foreach (string account in SkillFinder.SubfoldersOf(Path.Combine(claudeFolder, "plugins", "synced")))
            {
                files.AddRange(FilesOf(skillName, Path.Combine(account, pluginName)));
            }
        }
        foreach (string account in SkillFinder.SubfoldersOf(Path.Combine(claudeFolder, "skills", "synced")))
        {
            files.Add(Path.Combine(account, skillName, "SKILL.md"));
        }
        return files;
    }

    /// <summary>The second place is for commands, an older kind of skill with only one file.</summary>
    private static List<string> FilesOf(string skillName, string folder)
    {
        List<string> usualFiles =
        [
            Path.Combine(folder, "skills", skillName, "SKILL.md"),
            Path.Combine(folder, "commands", skillName + ".md")
        ];
        // The folder "notes" can have a skill that is called "release-notes" in its file.
        // Reading all files takes longer, so this only happens when it is needed.
        if (usualFiles.Any(File.Exists))
        {
            return usualFiles;
        }
        List<string> matchingFiles = [];
        foreach (string skillFolder in SkillFinder.SubfoldersOf(Path.Combine(folder, "skills")))
        {
            string file = Path.Combine(skillFolder, "SKILL.md");
            // Not every folder in there is a skill.
            if (new SkillText(ReadOrEmpty(file)).Name == skillName)
            {
                matchingFiles.Add(file);
            }
        }
        return matchingFiles;
    }

    /// <summary>
    /// Reads where the installed plugins are. Their names look like "tools@marketplace".
    /// Finds all plugins when the name is null.
    /// </summary>
    private List<string> PluginFolders(string? pluginName)
    {
        // Without plugins, there is no such file.
        string text = ReadOrEmpty(Path.Combine(claudeFolder, "plugins", "installed_plugins.json"));
        JsonObject? plugins = Json.ReadObject(text).Object("plugins");
        List<string> folders = [];
        foreach ((string fullName, _) in plugins ?? [])
        {
            string name = fullName.Split('@')[0];
            if (pluginName is not null && name != pluginName)
            {
                continue;
            }
            foreach (JsonObject installation in plugins.Objects(fullName))
            {
                if (installation.Text("installPath") is { } path)
                {
                    folders.Add(path);
                }
            }
        }
        folders.Sort(StringComparer.Ordinal);
        return folders;
    }

    private static string ReadOrEmpty(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}

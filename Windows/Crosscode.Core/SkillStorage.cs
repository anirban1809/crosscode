using System.Text;

namespace Crosscode.Core;

/// <summary>What deleting a skill does, so the app can tell the user before.</summary>
/// <param name="Item">The folder of the skill, or its file when it has no folder of its own.</param>
/// <param name="IsLink">The skill itself is somewhere else, and stays there.</param>
/// <param name="OtherFileCount">The files in the folder besides the one with the instructions.</param>
public sealed record SkillStorageDeletion(string Item, bool IsLink, int OtherFileCount);

/// <summary>
/// Creates, saves and deletes skills.
///
/// A new skill is for all agents. It is stored once, in the folder ".agents/skills" that several agents
/// already share. The agents that do not read that folder get a link to it in their own folder:
/// <code>
/// ~/.agents/skills/release-notes
/// ~/.claude/skills/release-notes -> ~/.agents/skills/release-notes
/// </code>
/// </summary>
public sealed class SkillStorage
{
    private const string FileName = "SKILL.md";
    private const string SharedPath = ".agents/skills";

    private readonly List<string> projectFolders;
    private readonly string homeFolder;
    /// <summary>Moves a folder or file to the Recycle Bin. Returns its place there, when that is known.</summary>
    private readonly Func<string, string?> moveToRecycleBin;

    /// <summary>`homeFolder` is null for the user's own home folder.</summary>
    public SkillStorage(string projectFolder, string? homeFolder = null)
        : this(projectFolder, homeFolder, RecycleBin.Move)
    {
    }

    /// <summary>For tests, which should not leave anything in the user's Recycle Bin.</summary>
    internal SkillStorage(string projectFolder, string? homeFolder, Func<string, string?> moveToRecycleBin)
    {
        projectFolders = SkillFinder.FoldersUpToProjectRoot(projectFolder);
        this.homeFolder = homeFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.moveToRecycleBin = moveToRecycleBin;
    }

    // MARK: Folders

    /// <summary>Where new skills go. `origin` is either personal or project.</summary>
    public string SharedFolderFor(SkillOrigin origin)
    {
        // The last one is the top folder of the project.
        string topFolder = origin == SkillOrigin.Project ? projectFolders[^1] : homeFolder;
        return FilePaths.InFolder(topFolder, SharedPath);
    }

    /// <summary>True when the skill is in the folder for all agents.</summary>
    public bool IsShared(Skill skill) => SharedItemOf(skill) is not null;

    private string? SharedItemOf(Skill skill)
    {
        if (RealFileOf(skill) is not { } file)
        {
            return null;
        }
        List<string> topFolders = [homeFolder, .. projectFolders];
        foreach (string topFolder in topFolders)
        {
            foreach (string item in SkillFinder.SubfoldersOf(FilePaths.InFolder(topFolder, SharedPath)))
            {
                string fileInItem = Path.Combine(item, FileName);
                if (!FolderLinks.IsLink(item) && FolderLinks.IsSamePath(FolderLinks.RealPathOf(fileInItem), file))
                {
                    return item;
                }
            }
        }
        return null;
    }

    /// <summary>The links to a shared skill in the folders of the agents.</summary>
    private List<string> LinksTo(string sharedItem)
    {
        string realSharedItem = FolderLinks.RealPathOf(sharedItem);
        List<string> links = [];
        foreach (HarnessKind harness in HarnessKinds.All)
        {
            List<string> folders = [
                .. FoldersOf(harness, SkillOrigin.Personal), .. FoldersOf(harness, SkillOrigin.Project)
            ];
            foreach (string item in folders.SelectMany(SkillFinder.SubfoldersOf))
            {
                // Several agents read the same folders.
                bool isNewLink = FolderLinks.IsLink(item) && !links.Contains(item);
                if (isNewLink && FolderLinks.IsSamePath(FolderLinks.RealPathOf(item), realSharedItem))
                {
                    links.Add(item);
                }
            }
        }
        return links;
    }

    /// <summary>
    /// Where the agent reads skills from, inside the home folder and inside a project.
    /// The first folder is for links to shared skills.
    /// </summary>
    internal static (string[] Personal, string[] Project) SkillPathsOf(HarnessKind harness)
    {
        switch (harness)
        {
            case HarnessKind.ClaudeCode:
            case HarnessKind.OpenRouter:
                return ([".claude/skills", ".claude/commands"], [".claude/skills", ".claude/commands"]);
            case HarnessKind.Codex:
                return ([".codex/skills", ".agents/skills"], [".agents/skills", ".codex/skills"]);
            case HarnessKind.Antigravity:
                string[] projectPaths = SkillFinder.AntigravityFolderNames.Select(name => name + "/skills").ToArray();
                return ([".gemini/config/skills"], projectPaths);
            case HarnessKind.OpenCode:
                return (
                    [".config/opencode/skills", ".agents/skills", ".claude/skills"],
                    [".opencode/skills", ".agents/skills", ".claude/skills"]);
            case HarnessKind.GrokBuild:
                return (
                    [".grok/skills", ".agents/skills", ".claude/skills"],
                    [".grok/skills", ".agents/skills", ".claude/skills"]);
            case HarnessKind.MuseCode:
                return (
                    [".config/muse/skills", ".agents/skills", ".claude/skills", ".codex/skills"],
                    [".agents/skills", ".claude/skills", ".codex/skills"]);
            case HarnessKind.Kiro:
                return ([".kiro/skills", ".agents/skills"], [".kiro/skills", ".agents/skills"]);
            default:
                throw new ArgumentOutOfRangeException(nameof(harness));
        }
    }

    private List<string> FoldersOf(HarnessKind harness, SkillOrigin origin)
    {
        (string[] personalPaths, string[] projectPaths) = SkillPathsOf(harness);
        List<string> folders = [];
        if (origin == SkillOrigin.Personal)
        {
            folders.AddRange(personalPaths.Select(path => FilePaths.InFolder(homeFolder, path)));
        }
        if (origin == SkillOrigin.Project)
        {
            // The top folder of the project comes first, because new skills belong there.
            for (int i = projectFolders.Count - 1; i >= 0; i--)
            {
                string projectFolder = projectFolders[i];
                folders.AddRange(projectPaths.Select(path => FilePaths.InFolder(projectFolder, path)));
            }
        }
        return folders;
    }

    /// <summary>
    /// The folder or file to delete or rename. Null when the skill is not the user's own.
    ///
    /// The path of the file is not enough to know this. Codex tells where a link leads to, and
    /// deleting that would delete the original.
    /// </summary>
    private string? ItemOf(Skill skill)
    {
        if (RealFileOf(skill) is not { } file)
        {
            return null;
        }
        if (SharedItemOf(skill) is { } sharedItem)
        {
            return sharedItem;
        }
        List<string> skillFolders = FoldersOf(skill.Harness, skill.Origin);
        foreach (string item in skillFolders.SelectMany(SkillFinder.SubfoldersOf))
        {
            string realFileInItem = FolderLinks.RealPathOf(Path.Combine(item, FileName));
            bool isFileItself = FolderLinks.IsSamePath(FolderLinks.RealPathOf(item), file);
            if (isFileItself || FolderLinks.IsSamePath(realFileInItem, file))
            {
                return item;
            }
        }

        // Codex also finds skills that are deeper, such as "skills/office/pdf".
        bool isInSkillFolder = skillFolders.Any(folder =>
        {
            string start = FolderLinks.RealPathOf(folder) + Path.DirectorySeparatorChar;
            return file.StartsWith(start, PathTools.Comparison);
        });
        if (isInSkillFolder && FolderLinks.IsSamePath(Path.GetFileName(file), FileName))
        {
            return Path.GetDirectoryName(file);
        }
        return null;
    }

    /// <summary>
    /// Where the file of the skill really is. Agents can write the path of the same file in different ways,
    /// so compare this one. Null when the file is not known.
    /// </summary>
    public static string? RealFileOf(Skill skill)
    {
        return skill.File is null ? null : FolderLinks.RealPathOf(skill.File);
    }

    // MARK: Creating

    /// <summary>
    /// Makes a skill for all of these agents. Returns how each of them has it.
    /// `copying` is the skill that the new one is a copy of. Its other files are copied too.
    /// </summary>
    public ValueList<Skill> Create(
        SkillText text, IReadOnlyList<HarnessKind> harnesses, SkillOrigin origin, Skill? copying = null)
    {
        SkillText newText = text.Tidy(before: null);
        if (newText.Problem(before: null) is { } problem)
        {
            throw new CrosscodeError(problem);
        }
        string parent = SharedFolderFor(origin);
        string folder = Path.Combine(parent, newText.Name);
        CheckIsFree(folder);
        // Another skill with this name in the folder of an agent would hide the new one there.
        foreach (string agentFolder in harnesses.SelectMany(harness => FoldersOf(harness, origin)))
        {
            CheckIsFree(Path.Combine(agentFolder, newText.Name));
        }

        string file = Path.Combine(folder, FileName);
        try
        {
            if (FolderToCopy(copying) is { } sourceFolder)
            {
                CopyFolder(sourceFolder, folder);
            }
            else
            {
                Directory.CreateDirectory(folder);
            }
            PathTools.WriteWholeFile(file, Encoding.UTF8.GetBytes(newText.WholeFile));
            foreach (HarnessKind harness in harnesses)
            {
                AddLink(folder, harness, origin);
            }
        }
        catch (Exception error)
        {
            RemoveHalfSkill(folder);
            throw ErrorToShow(error);
        }
        return harnesses
            .Select(harness => new Skill(newText.Name, newText.Details, origin, harness, file))
            .ToValueList();
    }

    /// <summary>Half a skill would be in the way when the user tries again.</summary>
    private void RemoveHalfSkill(string folder)
    {
        try
        {
            LinksTo(folder).ForEach(FolderLinks.Remove);
            PathTools.DeleteFolder(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The user hears about the first problem, which is the reason for this one too.
        }
    }

    /// <summary>The messages of the system about files are clear enough to show.</summary>
    private static Exception ErrorToShow(Exception error)
    {
        return error is IOException or UnauthorizedAccessException ? new CrosscodeError(error.Message) : error;
    }

    private void AddLink(string sharedItem, HarnessKind harness, SkillOrigin origin)
    {
        List<string> agentFolders = FoldersOf(harness, origin);
        // Some people link the whole folder of an agent to the shared one.
        string sharedFolder = FolderLinks.RealPathOf(Path.GetDirectoryName(sharedItem)!);
        bool readsSharedFolder = agentFolders.Any(folder =>
        {
            return FolderLinks.IsSamePath(FolderLinks.RealPathOf(folder), sharedFolder);
        });
        if (readsSharedFolder)
        {
            return;
        }
        Directory.CreateDirectory(agentFolders[0]);
        MakeLink(Path.Combine(agentFolders[0], Path.GetFileName(sharedItem)), sharedItem, origin);
    }

    private static void MakeLink(string link, string sharedItem, SkillOrigin origin)
    {
        string? shortDestination = null;
        if (origin == SkillOrigin.Project)
        {
            // Other people have the project in another place, so the link starts from its own folder.
            // An agent's folder in a project, such as ".claude/skills", is always two levels deep.
            string path = FilePaths.InFolder(Path.Combine("..", ".."), SharedPath);
            string candidate = Path.Combine(path, Path.GetFileName(sharedItem));
            string realLinkFolder = FolderLinks.RealPathOf(Path.GetDirectoryName(link)!);
            string result = FolderLinks.RealPathOf(Path.Combine(realLinkFolder, candidate));
            if (FolderLinks.IsSamePath(result, FolderLinks.RealPathOf(sharedItem)))
            {
                shortDestination = candidate;
            }
        }
        FolderLinks.Make(link, sharedItem, shortDestination);
    }

    /// <summary>Null when the skill is only one file.</summary>
    private static string? FolderToCopy(Skill? source)
    {
        // Copying a link would give a second link to the same skill.
        if (source is null || RealFileOf(source) is not { } file)
        {
            return null;
        }
        string folder = Path.GetDirectoryName(file)!;
        bool hasOwnFolder = !FolderLinks.IsSamePath(Path.GetFileName(folder), "skills");
        return hasOwnFolder && FolderLinks.IsSamePath(Path.GetFileName(file), FileName) ? folder : null;
    }

    private static void CopyFolder(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (string folder in Directory.GetDirectories(source))
        {
            string newFolder = Path.Combine(destination, Path.GetFileName(folder));
            if (FolderLinks.IsLink(folder))
            {
                // Following it could go around in circles.
                FolderLinks.Make(newFolder, FolderLinks.RealPathOf(folder));
            }
            else
            {
                CopyFolder(folder, newFolder);
            }
        }
    }

    private static void CheckIsFree(string item)
    {
        if (FolderLinks.IsTaken(item))
        {
            throw new CrosscodeError(
                $"There is already a skill called \"{Path.GetFileName(item)}\" here. Choose another name.");
        }
    }

    // MARK: Saving

    /// <summary>
    /// Gives the folder the new name too, when the user changed the name of the skill.
    /// Returns the document as it is after saving.
    /// </summary>
    public SkillDocument Save(SkillDocument document, bool replacesOtherVersion = false)
    {
        SkillText textBefore = document.SavedText;
        SkillText newText = document.Text.Tidy(textBefore);
        if (newText.Problem(textBefore) is { } problem)
        {
            throw new CrosscodeError(problem);
        }

        string newName = newText.Name;
        bool hasNewName = newName != textBefore.Name;
        string? oldItem = ItemOf(document.Skill);
        string? newItem = null;
        List<string> oldLinks = [];
        // A folder with another name than its skill was named like that for a reason.
        if (hasNewName && oldItem is not null && Path.GetFileName(oldItem) == textBefore.Name)
        {
            newItem = Path.Combine(Path.GetDirectoryName(oldItem)!, newName);
            // Windows sees "Notes" and "notes" as the same folder.
            if (!string.Equals(newName, textBefore.Name, StringComparison.OrdinalIgnoreCase))
            {
                CheckIsFree(newItem);
            }
            if (SharedItemOf(document.Skill) is { } sharedItem)
            {
                oldLinks = LinksTo(sharedItem).Where(link => Path.GetFileName(link) == textBefore.Name).ToList();
            }
        }

        try
        {
            SkillDocument savedDocument = (document with { Text = newText }).Write(replacesOtherVersion);
            Skill skill = document.Skill with { Details = newText.Details };
            if (oldItem is not null && hasNewName)
            {
                skill = skill with { Name = newName };
            }
            if (oldItem is null || newItem is null)
            {
                return savedDocument with { Skill = skill };
            }
            Rename(oldItem, newItem, oldLinks, skill.Origin);
            string newFile = Path.Combine(newItem, FileName);
            return savedDocument with { File = newFile, Skill = skill with { File = newFile } };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ErrorToShow(error);
        }
    }

    private static void Rename(string oldItem, string newItem, List<string> oldLinks, SkillOrigin origin)
    {
        Directory.Move(oldItem, newItem);
        foreach (string oldLink in oldLinks)
        {
            FolderLinks.Remove(oldLink);
            string newLink = Path.Combine(Path.GetDirectoryName(oldLink)!, Path.GetFileName(newItem));
            // Another skill can have this name there. That one stays.
            if (!FolderLinks.IsTaken(newLink))
            {
                MakeLink(newLink, newItem, origin);
            }
        }
    }

    // MARK: Deleting

    /// <summary>
    /// Null when the skill is not the user's own, so only its plugin or account can remove it.
    /// </summary>
    public SkillStorageDeletion? DeletionOf(Skill skill)
    {
        if (ItemOf(skill) is not { } item)
        {
            return null;
        }
        bool isLink = FolderLinks.IsLink(item);
        int otherFileCount = isLink ? 0 : CountOtherFiles(item, RealFileOf(skill)!);
        return new SkillStorageDeletion(item, isLink, otherFileCount);
    }

    private static int CountOtherFiles(string item, string skillFile)
    {
        if (!Directory.Exists(item))
        {
            return 0;
        }
        // Files behind a link stay when the skill is deleted.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        IEnumerable<string> files = Directory.EnumerateFiles(item, "*", options);
        return files.Count(file => !FolderLinks.IsSamePath(FolderLinks.RealPathOf(file), skillFile));
    }

    /// <summary>
    /// Moves the skill to the Recycle Bin, so the user can still get it back.
    /// Returns its place there, or null when that is not known. A link is only removed.
    /// </summary>
    public string? Delete(Skill skill)
    {
        string item = ItemOf(skill) ?? throw new CrosscodeError("Crosscode can only delete your own skills.");
        try
        {
            if (FolderLinks.IsLink(item))
            {
                FolderLinks.Remove(item);
                return null;
            }
            // Without the skill, its links lead nowhere. They can't be found any more once it is gone.
            List<string> oldLinks = IsShared(skill) ? LinksTo(item) : [];
            string? placeInRecycleBin = moveToRecycleBin(item);
            oldLinks.ForEach(FolderLinks.Remove);
            return placeInRecycleBin;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ErrorToShow(error);
        }
    }
}

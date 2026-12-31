namespace Crosscode.Core;

/// <summary>How a file differs from the last commit.</summary>
public enum FileChange
{
    /// <summary>Also a file that git does not keep track of yet.</summary>
    Added,
    Edited,
    Deleted,
    /// <summary>A merge left two versions of the file, and the user still has to choose.</summary>
    Conflicted
}

/// <summary>The files of a project that differ from the last commit.</summary>
public sealed record FileChanges
{
    private readonly ValueMap<string, FileChange> changesByFile;
    private readonly ValueMap<string, FileChange> changesByFolder;

    public FileChanges() : this(new Dictionary<string, FileChange>())
    {
    }

    public FileChanges(IReadOnlyDictionary<string, FileChange> changesByFile)
    {
        this.changesByFile = changesByFile.ToValueMap();
        var folders = new Dictionary<string, FileChange>();
        foreach ((string path, FileChange change) in changesByFile)
        {
            foreach (string folder in FileTree.FoldersAbove(path))
            {
                bool hasOtherChange = folders.TryGetValue(folder, out FileChange otherChange);
                folders[folder] = hasOtherChange ? Combine(change, otherChange) : change;
            }
        }
        changesByFolder = folders.ToValueMap();
    }

    /// <summary>Null when the file is the same as in the last commit.</summary>
    public FileChange? OfFile(string path)
    {
        return changesByFile.TryGetValue(path, out FileChange change) ? change : null;
    }

    /// <summary>One change that stands for all changes inside the folder, at any depth. Null without changes.</summary>
    public FileChange? InsideFolder(string path)
    {
        return changesByFolder.TryGetValue(path, out FileChange change) ? change : null;
    }

    private static FileChange Combine(FileChange first, FileChange second)
    {
        if (first == second)
        {
            return first;
        }
        // A conflict needs the user's attention, so it must not get lost among other changes.
        if (first == FileChange.Conflicted || second == FileChange.Conflicted)
        {
            return FileChange.Conflicted;
        }
        return FileChange.Edited;
    }

    /// <summary>
    /// Reads the output of "git status --porcelain -z --no-renames".
    ///
    /// Git gives paths from the top of the repository. projectPath is where the project is
    /// in there, such as "apps/web/". It is empty when the project is the whole repository.
    /// </summary>
    internal static FileChanges Parse(string output, string projectPath)
    {
        // Example of an entry: " M src/app.ts". Two letters, a space and the path.
        const int letterCount = 2;
        const int pathStart = 3;
        var changesByFile = new Dictionary<string, FileChange>();
        foreach (string entry in output.Split('\0'))
        {
            if (entry.Length <= pathStart)
            {
                continue;
            }
            string path = entry[pathStart..];
            if (path.StartsWith(projectPath, StringComparison.Ordinal))
            {
                changesByFile[path[projectPath.Length..]] = ChangeFrom(entry[..letterCount]);
            }
        }
        return new FileChanges(changesByFile);
    }

    /// <summary>
    /// The first letter is about what is ready to be committed. The second is about edits after that.
    /// </summary>
    private static FileChange ChangeFrom(string letters)
    {
        string[] conflicts = ["DD", "AU", "UD", "UA", "DU", "AA", "UU"];
        if (conflicts.Contains(letters))
        {
            return FileChange.Conflicted;
        }
        if (letters.Contains('D'))
        {
            return FileChange.Deleted;
        }
        if (letters == "??" || letters.Contains('A'))
        {
            return FileChange.Added;
        }
        return FileChange.Edited;
    }
}

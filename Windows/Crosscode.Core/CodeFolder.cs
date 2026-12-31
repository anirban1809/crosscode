using System.Globalization;
using System.Text;

namespace Crosscode.Core;

/// <summary>Finds, searches, opens and saves the source files of one project.</summary>
public sealed record CodeFolder(string Folder, bool UsesGit)
{
    /// <summary>Bigger files are almost always data, and would make the window slow.</summary>
    private const int MaxFileBytes = 1_500_000;
    private const int MaxMatchesPerFile = 20;
    /// <summary>Nobody reads more results than this, and a longer list makes the window slow.</summary>
    public const int MaxMatches = 2_000;

    /// <summary>The paths of all files, inside the project folder. Leaves out files that git ignores.</summary>
    public async Task<ValueList<string>> Files(CancellationToken cancellationToken = default)
    {
        string output;
        if (UsesGit)
        {
            output = await new Git(Folder).Run(
                ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], cancellationToken: cancellationToken);
        }
        else
        {
            // An empty search text matches every file that has text in it.
            output = await Grep(["--files-with-matches", "-e", ""], cancellationToken);
        }
        // A file with a merge conflict is listed more than once.
        var paths = new HashSet<string>(output.Split('\0', StringSplitOptions.RemoveEmptyEntries));
        List<string> sortedPaths = [.. paths];
        sortedPaths.Sort(CompareLikeFileExplorer);
        return sortedPaths.ToValueList();
    }

    /// <summary>File Explorer puts "step 2" before "step 10", and does not separate upper and lower case.</summary>
    private static int CompareLikeFileExplorer(string first, string second)
    {
        int order = CultureInfo.CurrentCulture.CompareInfo.Compare(first, second, CompareOptions.NumericOrdering);
        // Names such as "1" and "01" count as equal. They still need a fixed order.
        return order != 0 ? order : string.CompareOrdinal(first, second);
    }

    /// <summary>The files that differ from the last commit. Always empty for a project without git.</summary>
    public async Task<FileChanges> Changes(CancellationToken cancellationToken = default)
    {
        if (!UsesGit)
        {
            return new FileChanges();
        }
        var git = new Git(Folder);
        string projectPath = await git.PathInRepository(cancellationToken);
        // Without "--no-optional-locks", this could get in the way of a git command
        // that the user runs at the same moment.
        string[] arguments = [
            "--no-optional-locks", "status", "--porcelain", "-z", "--no-renames", "--untracked-files=all", "--", "."
        ];
        string output = await git.Run(arguments, cancellationToken: cancellationToken);
        return FileChanges.Parse(output, projectPath);
    }

    /// <summary>Finds lines that contain the text exactly as typed.</summary>
    public async Task<ValueList<FileMatches>> Search(
        string text, bool matchesCase, CancellationToken cancellationToken = default)
    {
        List<string> options = [
            "--line-number", "--no-column", "--fixed-strings", "--max-count",
            MaxMatchesPerFile.ToString(CultureInfo.InvariantCulture)
        ];
        if (!matchesCase)
        {
            options.Add("--ignore-case");
        }
        options.AddRange(["-e", text]);
        string output = await Grep(options, cancellationToken);

        List<FileMatches> results = [];
        List<FileMatchesMatch> matchesInFile = [];
        string currentPath = "";
        int matchCount = 0;
        foreach (string row in output.Lines())
        {
            // Example of a row: src/app.ts, line number 12 and the text, with a zero byte in between.
            string[] parts = row.Split('\0', count: 3);
            if (parts.Length != 3 || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out int lineNumber))
            {
                continue;
            }
            if (matchCount == MaxMatches)
            {
                break;
            }
            matchCount += 1;
            // The matches of one file come right after each other.
            if (parts[0] != currentPath)
            {
                AddResult(results, currentPath, matchesInFile);
                currentPath = parts[0];
                matchesInFile = [];
            }
            matchesInFile.Add(new FileMatchesMatch(lineNumber, Shorten(parts[2], text, matchesCase)));
        }
        AddResult(results, currentPath, matchesInFile);
        return results.ToValueList();
    }

    private static void AddResult(List<FileMatches> results, string path, List<FileMatchesMatch> matches)
    {
        if (matches.Count > 0)
        {
            results.Add(new FileMatches(path, matches.ToValueList()));
        }
    }

    private async Task<string> Grep(IReadOnlyList<string> options, CancellationToken cancellationToken)
    {
        var git = new Git(Folder);
        // "-I" leaves out files that are not text.
        string[] arguments = ["grep", "--no-color", "-I", "--null"];
        if (UsesGit)
        {
            return await git.Run(
                [.. arguments, "--untracked", .. options], exitCodeForNothingFound: 1,
                cancellationToken: cancellationToken);
        }
        string ignoreFile = Path.Combine(Path.GetTempPath(), $"crosscode-ignored-{Guid.NewGuid()}");
        await File.WriteAllTextAsync(ignoreFile, IgnoredFiles.List, cancellationToken);
        try
        {
            string[] settings = ["-c", $"core.excludesFile={ignoreFile}"];
            return await git.Run(
                [.. settings, .. arguments, "--no-index", "--exclude-standard", .. options],
                exitCodeForNothingFound: 1, cancellationToken: cancellationToken);
        }
        finally
        {
            File.Delete(ignoreFile);
        }
    }

    /// <summary>Cuts a long line to the part around the match, so the match can be seen in a narrow list.</summary>
    internal static string Shorten(string line, string text, bool matchesCase)
    {
        const int maxCharacters = 200;
        const int charactersBeforeMatch = 24;
        string trimmed = line.Trim();
        StringComparison comparison = matchesCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int place = trimmed.IndexOf(text, comparison);
        if (place <= charactersBeforeMatch)
        {
            // The match is near the start, or it has letters that git compares in another way.
            return trimmed.First(maxCharacters);
        }
        string partFromMatch = trimmed[place..];
        string partBeforeMatch = trimmed[..place].Last(charactersBeforeMatch);
        return "..." + (partBeforeMatch + partFromMatch).First(maxCharacters);
    }

    /// <summary>
    /// Opens a file of the project. A full path is a file outside the project, such as a library
    /// that the project uses. Those can only be read.
    /// </summary>
    public CodeFile Open(string path)
    {
        bool isOutside = FilePaths.IsFullPath(path);
        string file = isOutside ? path : LocationInProject(path);
        if (Directory.Exists(file))
        {
            throw new CrosscodeError($"{path} is a folder.");
        }
        var information = new FileInfo(file);
        if (!information.Exists)
        {
            throw new CrosscodeError($"{path} is not there any more.");
        }
        if (information.Length > MaxFileBytes)
        {
            throw new CrosscodeError($"{path} is too big to show here.");
        }
        byte[] data = ReadFile(file, path);
        if (data.Contains((byte)0))
        {
            throw new CrosscodeError($"{path} is not a text file.");
        }
        var codeFile = new CodeFile(path, Encoding.UTF8.GetString(data));
        return codeFile with { ReadOnlyReason = FindReadOnlyReason(codeFile, file, data, isOutside) };
    }

    private static byte[] ReadFile(string file, string path)
    {
        try
        {
            return File.ReadAllBytes(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CrosscodeError($"{path} could not be opened: {error.Message}");
        }
    }

    /// <summary>Null when the user can edit the file.</summary>
    private static string? FindReadOnlyReason(CodeFile codeFile, string file, byte[] data, bool isOutside)
    {
        if (isOutside)
        {
            return "This file is not part of the project.";
        }
        bool wouldStayTheSame = Encoding.UTF8.GetBytes(codeFile.TextOnDisk).AsSpan().SequenceEqual(data);
        if (!wouldStayTheSame)
        {
            // Saving would also change parts of the file that the user did not touch.
            return "This file has unusual characters or line endings that Crosscode can't save.";
        }
        return CanWrite(file) ? null : "You are not allowed to change this file.";
    }

    private static bool CanWrite(string file)
    {
        try
        {
            // Opening the file is the only sure way to find out. It does not change anything.
            using var stream = new FileStream(
                file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            // Another app uses the file at this moment. That is over soon.
            return true;
        }
    }

    /// <summary>Replaces the file on disk with this version.</summary>
    public void Save(CodeFile file)
    {
        if (file.ReadOnlyReason is { } reason)
        {
            throw new CrosscodeError(reason);
        }
        string location = LocationInProject(file.Path);
        byte[] data = Encoding.UTF8.GetBytes(file.TextOnDisk);
        try
        {
            ReplaceFile(location, data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CrosscodeError($"{file.Path} could not be saved: {error.Message}");
        }
    }

    /// <summary>Writes a new file first and then swaps them, so a crash can't leave half a file.</summary>
    private static void ReplaceFile(string location, byte[] data)
    {
        if (!File.Exists(location))
        {
            // Someone deleted it while it was open here. The user still wants to keep this version.
            File.WriteAllBytes(location, data);
            return;
        }
        string newFile = $"{location}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(newFile, data);
            if (OperatingSystem.IsWindows())
            {
                SwapOnWindows(newFile, location, data);
                return;
            }
            // Otherwise a script could not be started any more.
            File.SetUnixFileMode(newFile, File.GetUnixFileMode(location));
            File.Move(newFile, location, overwrite: true);
        }
        finally
        {
            // It is only still there when something went wrong.
            File.Delete(newFile);
        }
    }

    private static void SwapOnWindows(string newFile, string location, byte[] data)
    {
        try
        {
            // This keeps who may use the file. Moving the new file over the old one would not.
            File.Replace(newFile, location, destinationBackupFileName: null);
        }
        catch (IOException)
        {
            // Another app has the file open. Then Windows allows to change it, but not to swap it.
            File.WriteAllBytes(location, data);
        }
    }

    private string LocationInProject(string path)
    {
        string projectFolder = PathTools.ResolveLinks(Folder);
        string file = PathTools.ResolveLinks(FilePaths.InFolder(Folder, path));
        if (!PathTools.IsInside(file, projectFolder))
        {
            throw new CrosscodeError($"{path} is a link to a file outside the project.");
        }
        return file;
    }

    /// <summary>When each of these files was last changed. Used to find out what other apps have changed.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> ChangeDates(IReadOnlyList<string> paths)
    {
        var dates = new Dictionary<string, DateTimeOffset>();
        foreach (string path in paths)
        {
            var file = new FileInfo(FilePaths.InFolder(Folder, path));
            // A file that was removed in the meantime has no date.
            if (file.Exists)
            {
                dates[path] = file.LastWriteTimeUtc;
            }
        }
        return dates;
    }

    /// <summary>
    /// True when the project folder has a newer version of the file than the last commit.
    /// An agent that works in a separate copy of the commit does not see those edits.
    /// When the agent starts from another branch, a file that is different there counts too.
    /// </summary>
    public async Task<bool> HasUncommittedEdits(
        string path, string? startBranch = null, CancellationToken cancellationToken = default)
    {
        if (!UsesGit)
        {
            return false;
        }
        // ":(literal)" stops git from reading signs such as "*" in the name as a pattern.
        string exactPath = $":(literal){path}";
        if (startBranch is not null)
        {
            string branch = Git.FullNameOfBranch(startBranch);
            if (await HasOutput(["diff", "--name-only", branch, "--", exactPath], cancellationToken))
            {
                return true;
            }
        }
        return await HasOutput(["status", "--porcelain", "--", exactPath], cancellationToken);
    }

    private async Task<bool> HasOutput(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            string output = await new Git(Folder).Run(arguments, cancellationToken: cancellationToken);
            return output.Length > 0;
        }
        catch (CrosscodeError)
        {
            // Git can't compare a file with a branch that is gone, for example. Then no edits are known.
            return false;
        }
    }
}

/// <summary>One line where a text was found. A long line is cut.</summary>
public sealed record FileMatchesMatch(int LineNumber, string Text);

/// <summary>The places in one file where a text was found.</summary>
public sealed record FileMatches(string Path, ValueList<FileMatchesMatch> Matches)
{
    public string Id => Path;
}

/// <summary>A file that is open in the code view, with the edits of the user.</summary>
public sealed record CodeFile
{
    /// <summary>Some apps on Windows put this invisible character at the start of a file, to say it is UTF-8.</summary>
    private const char ByteOrderMark = '\uFEFF';

    private readonly bool startsWithByteOrderMark;
    /// <summary>Files made on Windows end their lines with two characters.</summary>
    private readonly bool usesWindowsLineEnds;

    public CodeFile(string path, string text)
    {
        Path = path;
        startsWithByteOrderMark = text.StartsWith(ByteOrderMark);
        string visibleText = startsWithByteOrderMark ? text[1..] : text;
        Text = visibleText.Replace("\r\n", "\n");
        Lines = Split(Text);
        usesWindowsLineEnds = Text.Length != visibleText.Length;
    }

    public string Path { get; init; }

    /// <summary>Every line ends with one line break character here, also when the file on disk uses two.</summary>
    public string Text { get; private init; }

    public ValueList<string> Lines { get; private init; }

    /// <summary>Why the user can't edit this file. Null when editing is fine.</summary>
    public string? ReadOnlyReason { get; init; }

    public CodeFile ReplaceText(string newText)
    {
        // Pasted text can have the line ends of Windows.
        string plainText = newText.Replace("\r\n", "\n");
        return this with { Text = plainText, Lines = Split(plainText) };
    }

    /// <summary>The text as it goes into the file.</summary>
    internal string TextOnDisk
    {
        get
        {
            string text = usesWindowsLineEnds ? Text.Replace("\n", "\r\n") : Text;
            return startsWithByteOrderMark ? ByteOrderMark + text : text;
        }
    }

    private static ValueList<string> Split(string text)
    {
        ValueList<string> lines = text.Split('\n').ToValueList();
        // A file that ends with a line break does not have one more line after it.
        bool endsWithLineBreak = lines.Count > 1 && lines[^1].Length == 0;
        return endsWithLineBreak ? lines.RemovingLast() : lines;
    }

    public CodeSelection Selection(LineRange lineNumbers)
    {
        int first = Math.Clamp(lineNumbers.First, 1, Lines.Count);
        int last = Math.Clamp(lineNumbers.Last, first, Lines.Count);
        string text = string.Join("\n", Lines.Skip(first - 1).Take(last - first + 1));
        return new CodeSelection(Path, first, last, text);
    }
}

/// <summary>Lines of a file that a conversation is about.</summary>
public sealed record CodeSelection(string Path, int FirstLine, int LastLine, string Text)
{
    internal const int MaxCharacters = 40_000;

    /// <summary>True when the file had edits that the agent's own copy does not have.</summary>
    public bool HasUncommittedEdits { get; init; }

    /// <summary>Example: "line 12" or "lines 12 to 40"</summary>
    public string Place => FirstLine == LastLine ? $"line {FirstLine}" : $"lines {FirstLine} to {LastLine}";

    /// <summary>What the agent gets in front of the user's message.</summary>
    public string ExplanationForAgent
    {
        get
        {
            string explanation = $"The user selected {Place} of {Path}.";
            if (Text.Length > MaxCharacters)
            {
                return explanation + " That is too much to repeat here, so read it in the file.";
            }
            if (HasUncommittedEdits)
            {
                explanation += " The user's version of this file has edits that are not in your copy, "
                    + "so line numbers can differ. This is the user's version:";
            }
            return explanation + "\n\n" + PutInFence(Text);
        }
    }

    /// <summary>Puts marks around the code. They have to be longer than any such marks in the code itself.</summary>
    internal static string PutInFence(string code)
    {
        string fence = "```";
        while (code.Contains(fence))
        {
            fence += "`";
        }
        return $"{fence}\n{code}\n{fence}";
    }
}

/// <summary>The file on screen in the code view. A message without selected text is sent with it.</summary>
public sealed record OpenFile(string Path, string Text)
{
    /// <summary>
    /// What the agent gets in front of the user's message.
    /// The agent can read the file itself, so the text is only repeated when its own copy is older.
    /// `wasSentBefore` is true when the agent already got this same version of the file.
    /// </summary>
    public string ExplanationForAgent(bool hasUncommittedEdits, bool wasSentBefore)
    {
        string explanation = $"The user has {Path} open, and selected nothing in it.";
        if (!hasUncommittedEdits)
        {
            return explanation;
        }
        string warning = explanation + " The user's version of this file has edits that are not in your copy.";
        if (Text.Length > CodeSelection.MaxCharacters)
        {
            return warning + " It is too long to repeat here.";
        }
        if (wasSentBefore)
        {
            return warning + " It is still the version that you got earlier.";
        }
        return warning + " This is the user's version:\n\n" + CodeSelection.PutInFence(Text);
    }
}

/// <summary>
/// A file or folder in the list of files. The path is the one inside the project folder,
/// and the depth is how many folders the row is in.
/// </summary>
public sealed record FileTreeRow(string Path, string Name, int Depth, bool IsFolder)
{
    public string Id => Path;
}

/// <summary>The files of a project, arranged in folders.</summary>
public sealed class FileTree
{
    private sealed class FolderContent
    {
        public List<string> FolderPaths { get; } = [];
        public List<string> FilePaths { get; } = [];
    }

    /// <summary>The project folder itself has an empty path.</summary>
    private readonly Dictionary<string, FolderContent> folders = new() { [""] = new FolderContent() };

    /// <summary>The paths have to be sorted already.</summary>
    public FileTree(IReadOnlyList<string> files)
    {
        foreach (string path in files)
        {
            string folderPath = FolderPathOf(path);
            AddFolder(folderPath);
            folders[folderPath].FilePaths.Add(path);
        }
    }

    private void AddFolder(string path)
    {
        if (folders.ContainsKey(path))
        {
            return;
        }
        folders[path] = new FolderContent();
        string parentPath = FolderPathOf(path);
        AddFolder(parentPath);
        folders[parentPath].FolderPaths.Add(path);
    }

    /// <summary>The rows to show, given the folders that the user opened. Folders come before files.</summary>
    public ValueList<FileTreeRow> Rows(IReadOnlySet<string> openFolders)
    {
        List<FileTreeRow> rows = [];
        AddRows(rows, folderPath: "", depth: 0, openFolders);
        return rows.ToValueList();
    }

    private void AddRows(List<FileTreeRow> rows, string folderPath, int depth, IReadOnlySet<string> openFolders)
    {
        if (!folders.TryGetValue(folderPath, out FolderContent? folder))
        {
            return;
        }
        foreach (string path in folder.FolderPaths)
        {
            rows.Add(new FileTreeRow(path, NameOf(path), depth, IsFolder: true));
            if (openFolders.Contains(path))
            {
                AddRows(rows, path, depth + 1, openFolders);
            }
        }
        foreach (string path in folder.FilePaths)
        {
            rows.Add(new FileTreeRow(path, NameOf(path), depth, IsFolder: false));
        }
    }

    /// <summary>Example: "src/views/List.tsx" is in "src/views". A file at the top is in "".</summary>
    public static string FolderPathOf(string path)
    {
        int separator = LastSeparator(path);
        return separator < 0 ? "" : path[..separator];
    }

    public static string NameOf(string path)
    {
        return path[(LastSeparator(path) + 1)..];
    }

    /// <summary>Paths in a project have "/", but the full path of a file outside it can have "\".</summary>
    private static int LastSeparator(string path) => path.LastIndexOfAny(['/', '\\']);

    /// <summary>The folders to open so that this file can be seen.</summary>
    public static ValueList<string> FoldersAbove(string path)
    {
        List<string> result = [];
        string folder = FolderPathOf(path);
        while (folder.Length > 0)
        {
            result.Add(folder);
            folder = FolderPathOf(folder);
        }
        return result.ToValueList();
    }
}

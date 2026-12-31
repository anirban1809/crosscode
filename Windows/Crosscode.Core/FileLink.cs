using System.Globalization;
using System.Text.RegularExpressions;

namespace Crosscode.Core;

/// <summary>A file that a message mentions, such as "src/app.ts:12".</summary>
public sealed record FileLink(ValueList<string> Paths, LineRange? Lines = null)
{
    /// <summary>
    /// Usually one path. There are more when several files have the mentioned name.
    /// A path is inside the project folder, or a full path for a file somewhere else.
    /// </summary>
    public ValueList<string> Paths { get; init; } = Paths;

    /// <summary>The lines that the message points to, if any.</summary>
    public LineRange? Lines { get; init; } = Lines;
}

/// <summary>A link, and the part of the text that it belongs to.</summary>
public sealed record FileNamesMatch(TextSpan Range, FileLink Link);

/// <summary>Finds the names of files in a message. Only files that exist count.</summary>
public sealed partial class FileNames : IEquatable<FileNames>
{
    /// <summary>Longer text is never the name of a file.</summary>
    private const int MaxCharacters = 500;
    /// <summary>Signs that can stand around a name in a sentence. The last ones are curly quotes and long dashes.</summary>
    private const string Separators = "\"'`()[]{}<>,;|=*\u2018\u2019\u201C\u201D\u2013\u2014\u2026";
    /// <summary>Signs that can come after a name at the end of a sentence.</summary>
    private static readonly char[] SentenceEnds = ['.', ':', '!', '?'];

    /// <summary>The folder that the agent works in.</summary>
    public string Folder { get; }

    /// <summary>
    /// True when "\" separates folders and upper and lower case are the same. The folder tells this too,
    /// so that these rules can be tested on other systems.
    /// </summary>
    private readonly bool usesWindowsPaths;
    private readonly HashSet<string> files;
    /// <summary>The paths of all files with the same name, for messages that leave out the folder.</summary>
    private readonly Dictionary<string, List<string>> pathsByName;

    /// <summary>The files are paths inside the folder.</summary>
    public FileNames(string folder, IReadOnlyList<string> files)
    {
        Folder = folder;
        usesWindowsPaths = OperatingSystem.IsWindows() || FilePaths.StartsWithDrive(folder);
        StringComparer comparer = usesWindowsPaths ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        this.files = new HashSet<string>(files, comparer);
        pathsByName = new Dictionary<string, List<string>>(comparer);
        foreach (string path in files)
        {
            string name = FileTree.NameOf(path);
            if (!pathsByName.TryGetValue(name, out List<string>? sameName))
            {
                sameName = [];
                pathsByName[name] = sameName;
            }
            sameName.Add(path);
        }
    }

    /// <summary>The names follow from the files, so there is no need to compare those too.</summary>
    public bool Equals(FileNames? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }
        return other is not null && Folder == other.Folder && files.SetEquals(other.files);
    }

    public override bool Equals(object? other) => Equals(other as FileNames);
    public override int GetHashCode() => HashCode.Combine(Folder, files.Count);

    // MARK: Finding links

    /// <summary>Finds the names of files between the other words of a sentence.</summary>
    public ValueList<FileNamesMatch> LinksIn(string text)
    {
        List<FileNamesMatch> matches = [];
        int position = 0;
        while (position < text.Length)
        {
            if (IsSeparator(text[position]))
            {
                position += 1;
                continue;
            }
            int wordStart = position;
            while (position < text.Length && !IsSeparator(text[position]))
            {
                position += 1;
            }
            string word = text[wordStart..position].TrimEnd(SentenceEnds);
            if (LooksLikeFile(word) && LinkFor(word) is { } link)
            {
                matches.Add(new FileNamesMatch(new TextSpan(wordStart, word.Length), link));
            }
        }
        return matches.ToValueList();
    }

    private static bool IsSeparator(char character)
    {
        return char.IsWhiteSpace(character) || Separators.Contains(character);
    }

    /// <summary>A word such as "build" can be the name of a file, but in a sentence it rarely means one.</summary>
    private bool LooksLikeFile(string word)
    {
        return word.Contains('.') || word.Contains('/') || (usesWindowsPaths && word.Contains('\\'));
    }

    /// <summary>The file that this text is the name of. Null when there is no such file.</summary>
    public FileLink? LinkFor(string text)
    {
        if (text.Length == 0 || text.Length > MaxCharacters)
        {
            return null;
        }
        // The name itself can look like it ends with a line number, so the whole text goes first.
        if (FindPaths(text) is { } paths)
        {
            return new FileLink(paths);
        }
        if (SplitLines(text) is not { } parts || FindPaths(parts.Name) is not { } pathsOfName)
        {
            return null;
        }
        return new FileLink(pathsOfName, parts.Lines);
    }

    /// <summary>The file that a link in a message goes to. Null for links to websites.</summary>
    public FileLink? LinkForAddress(string address)
    {
        const string fileMark = "file://";
        string text = address;
        if (text.StartsWith(fileMark, StringComparison.OrdinalIgnoreCase))
        {
            text = text[fileMark.Length..];
        }
        text = Uri.UnescapeDataString(text);
        // The address of C:\work is file:///C:/work, with one more slash in front.
        bool hasSlashBeforeDrive = text.StartsWith('/') && FilePaths.StartsWithDrive(text[1..]);
        return LinkFor(hasSlashBeforeDrive ? text[1..] : text);
    }

    // MARK: Finding files

    private ValueList<string>? FindPaths(string name)
    {
        string path = PathInFolder(name);
        if (path.Length == 0 || path.EndsWith('/') || path.Split('/').Contains(".."))
        {
            return null;
        }
        if (files.TryGetValue(path, out string? listedPath))
        {
            return [listedPath];
        }
        // Files that git ignores are not in the list, but they can still be opened.
        if (IsFileOnDisk(path))
        {
            return [usesWindowsPaths && FilePaths.IsFullPath(path) ? FilePaths.WithWindowsSeparators(path) : path];
        }
        // Agents often write only the last part of a path.
        if (!pathsByName.TryGetValue(FileTree.NameOf(path), out List<string>? sameName))
        {
            return null;
        }
        List<string> matches = sameName.FindAll(file => file.EndsWith("/" + path, Comparison));
        return matches.Count == 0 ? null : matches.ToValueList();
    }

    private StringComparison Comparison =>
        usesWindowsPaths ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Example: "./src/app.ts" becomes "src/app.ts". A path outside the folder stays a full path.
    /// The result always has "/" between the folders.
    /// </summary>
    private string PathInFolder(string name)
    {
        string path = WithSlashes(name);
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = WithSlashes(home) + path[1..];
        }
        if (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }
        string folderStart = WithSlashes(Folder).TrimEnd('/') + "/";
        return path.StartsWith(folderStart, Comparison) ? path[folderStart.Length..] : path;
    }

    private string WithSlashes(string path) => usesWindowsPaths ? path.Replace('\\', '/') : path;

    private bool IsFileOnDisk(string path)
    {
        // Only looking at \\server\file already makes Windows connect to that server and sign in there.
        // A message must not be able to cause that. Text such as "//example.com/logo.png" looks the same.
        if (usesWindowsPaths && FilePaths.IsNetworkPath(path))
        {
            return false;
        }
        return File.Exists(FilePaths.IsFullPath(path) ? path : FilePaths.InFolder(Folder, path));
    }

    // MARK: Line numbers

    /// <summary>
    /// Splits "app.ts:12", "app.ts:12-20", "app.ts:12:5" and "app.ts#L12-L20" into the name and the lines.
    /// In "C:\app.ts:12", the name needs at least one character before its colon and a number after it,
    /// so the drive stays a part of the name.
    /// </summary>
    private static (string Name, LineRange Lines)? SplitLines(string text)
    {
        Match match = NameWithColon().Match(text);
        if (!match.Success)
        {
            match = NameWithHash().Match(text);
        }
        if (!match.Success || !TryReadNumber(match.Groups["first"], out int first) || first == 0)
        {
            return null;
        }
        int last = first;
        if (TryReadNumber(match.Groups["last"], out int number))
        {
            last = Math.Max(first, number);
        }
        return (match.Groups["name"].Value, new LineRange(first, last));
    }

    /// <summary>False when the number is missing, or too long to be the number of a line.</summary>
    private static bool TryReadNumber(Group digits, out int number)
    {
        return int.TryParse(digits.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    [GeneratedRegex(@"^(?<name>.+?):(?<first>[0-9]+)(-(?<last>[0-9]+)|:[0-9]+)?\z")]
    private static partial Regex NameWithColon();

    [GeneratedRegex(@"^(?<name>.+?)#L(?<first>[0-9]+)(-L?(?<last>[0-9]+))?\z")]
    private static partial Regex NameWithHash();
}

using System.Globalization;

namespace Crosscode.Core;

public sealed record FileDiff(string Path, ValueList<Hunk> Hunks, bool IsBinary)
{
    public string Id => Path;

    public int AddedCount => CountOf(DiffLineKind.Added);
    public int RemovedCount => CountOf(DiffLineKind.Removed);

    private int CountOf(DiffLineKind kind) => Hunks.Sum(hunk => hunk.Lines.Count(line => line.Kind == kind));
}

/// <summary>One group of neighbouring changed lines.</summary>
public sealed record Hunk(string Id, int NewStart, int NewCount, ValueList<DiffLine> Lines)
{
    /// <summary>How many lines that did not change are between another hunk and this one, which comes after it.</summary>
    public int UnchangedLineCountAfter(Hunk previous)
    {
        // When a hunk only removes lines, git gives the number of the line before them.
        int previousEnd = previous.NewCount == 0 ? previous.NewStart : previous.NewStart + previous.NewCount - 1;
        int firstLine = NewCount == 0 ? NewStart + 1 : NewStart;
        return Math.Max(firstLine - previousEnd - 1, 0);
    }

    /// <summary>How many lines away a line number is. Zero means it is inside this hunk.</summary>
    internal int DistanceToLine(int line)
    {
        int lastLine = NewStart + Math.Max(NewCount, 1) - 1;
        if (line < NewStart)
        {
            return NewStart - line;
        }
        if (line > lastLine)
        {
            return line - lastLine;
        }
        return 0;
    }
}

public enum DiffLineKind
{
    Same,
    Added,
    Removed
}

public sealed record DiffLine(int Id, DiffLineKind Kind, int Number, string Text);

/// <summary>Reads the text that "git diff" prints.</summary>
public static class DiffParser
{
    /// <summary>A file while its lines are still being read.</summary>
    private sealed class OpenFile(string path)
    {
        public string Path = path;
        public bool IsBinary;
        public readonly List<OpenHunk> Hunks = [];
    }

    private sealed record OpenHunk(string Id, int NewStart, int NewCount)
    {
        public readonly List<DiffLine> Lines = [];
    }

    private sealed record Ranges(int OldStart, int OldCount, int NewStart, int NewCount);

    public static ValueList<FileDiff> Parse(string text)
    {
        List<OpenFile> files = [];
        int oldNumber = 0;
        int newNumber = 0;
        int oldLinesLeft = 0;
        int newLinesLeft = 0;

        foreach (string line in text.Split('\n'))
        {
            bool isInsideHunk = oldLinesLeft > 0 || newLinesLeft > 0;
            if (!isInsideHunk)
            {
                Ranges? ranges = ReadHeader(line, files);
                if (ranges is not null)
                {
                    oldNumber = ranges.OldStart;
                    newNumber = ranges.NewStart;
                    oldLinesLeft = ranges.OldCount;
                    newLinesLeft = ranges.NewCount;
                }
                continue;
            }

            List<DiffLine> lines = files[^1].Hunks[^1].Lines;
            // Files made on Windows have an extra character at the end of each line. It is not part of the text.
            string content = line.Length == 0 ? "" : line[1..].TrimEnd('\r');
            if (line.StartsWith('+'))
            {
                lines.Add(new DiffLine(lines.Count, DiffLineKind.Added, newNumber, content));
                newNumber += 1;
                newLinesLeft -= 1;
            }
            else if (line.StartsWith('-'))
            {
                lines.Add(new DiffLine(lines.Count, DiffLineKind.Removed, oldNumber, content));
                oldNumber += 1;
                oldLinesLeft -= 1;
            }
            else if (!line.StartsWith('\\'))
            {
                // "\ No newline at end of file" is a remark from git, not a line of code. All others are unchanged.
                lines.Add(new DiffLine(lines.Count, DiffLineKind.Same, newNumber, content));
                oldNumber += 1;
                newNumber += 1;
                oldLinesLeft -= 1;
                newLinesLeft -= 1;
            }
        }
        return files.Select(Finish).ToValueList();
    }

    /// <summary>
    /// Reads a line between the changes, which says what comes next.
    /// Returns the line numbers when a new hunk starts, and otherwise null.
    /// </summary>
    private static Ranges? ReadHeader(string line, List<OpenFile> files)
    {
        const string fileStart = "diff --git ";
        const string newPathStart = "+++ b/";
        const string oldPathStart = "--- a/";
        if (line.StartsWith(fileStart, StringComparison.Ordinal))
        {
            files.Add(new OpenFile(PathFromHeader(line)));
            return null;
        }
        if (files.Count == 0)
        {
            return null;
        }

        OpenFile file = files[^1];
        if (line.StartsWith("Binary files ", StringComparison.Ordinal))
        {
            file.IsBinary = true;
        }
        else if (line.StartsWith(newPathStart, StringComparison.Ordinal))
        {
            file.Path = CleanPath(line[newPathStart.Length..]);
        }
        else if (line.StartsWith(oldPathStart, StringComparison.Ordinal))
        {
            file.Path = CleanPath(line[oldPathStart.Length..]);
        }
        else if (line.StartsWith("@@ ", StringComparison.Ordinal) && ParseRanges(line) is { } ranges)
        {
            file.Hunks.Add(new OpenHunk($"{file.Path}#{file.Hunks.Count}", ranges.NewStart, ranges.NewCount));
            return ranges;
        }
        return null;
    }

    private static FileDiff Finish(OpenFile file)
    {
        List<Hunk> hunks = [];
        foreach (OpenHunk hunk in file.Hunks)
        {
            hunks.Add(new Hunk(hunk.Id, hunk.NewStart, hunk.NewCount, hunk.Lines.ToValueList()));
        }
        return new FileDiff(file.Path, hunks.ToValueList(), file.IsBinary);
    }

    /// <summary>Git adds a tab after a path that contains spaces.</summary>
    private static string CleanPath(string path) => path.EndsWith('\t') ? path[..^1] : path;

    /// <summary>
    /// Used for files with no "+++" line, such as pictures and empty files.
    /// Example: "diff --git a/logo.png b/logo.png"
    /// </summary>
    private static string PathFromHeader(string line)
    {
        const string marker = " b/";
        int markerStart = line.LastIndexOf(marker, StringComparison.Ordinal);
        return markerStart < 0 ? line : line[(markerStart + marker.Length)..];
    }

    /// <summary>Example: "@@ -48,3 +48,18 @@ func Track" gives 48, 3, 48 and 18.</summary>
    private static Ranges? ParseRanges(string line)
    {
        string[] parts = line.Split(' ');
        if (parts.Length < 3 || ParseRange(parts[1]) is not { } oldRange || ParseRange(parts[2]) is not { } newRange)
        {
            return null;
        }
        return new Ranges(oldRange.Start, oldRange.Count, newRange.Start, newRange.Count);
    }

    /// <summary>Example: "+48,18" gives 48 and 18. "+48" means a single line.</summary>
    private static (int Start, int Count)? ParseRange(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }
        string[] numbers = text[1..].Split(',');
        if (!int.TryParse(numbers[0], NumberStyles.None, CultureInfo.InvariantCulture, out int start))
        {
            return null;
        }
        if (numbers.Length == 1)
        {
            return (start, 1);
        }
        if (!int.TryParse(numbers[1], NumberStyles.None, CultureInfo.InvariantCulture, out int count))
        {
            return null;
        }
        return (start, count);
    }
}

namespace Crosscode.Core;

/// <summary>
/// Says in one line what an edit did, such as "Added loadTasks to main.js".
/// It only looks at the text before and after, so no agent has to be asked.
/// </summary>
internal static class EditSummary
{
    private const int MaxLineCharacters = 80;

    public static string Describe(string fileName, string oldText, string newText)
    {
        // These files hold passwords and keys, which should not show up in the conversation.
        bool hasSecrets = fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase);
        if (hasSecrets || oldText == newText)
        {
            return $"Edited {fileName}";
        }
        List<string> newLines = SplitLines(newText);
        if (oldText.Length == 0)
        {
            // Agents don't say if the file was there before, so this can't say "Created".
            string lineCount = newLines.Count == 1 ? "1 line" : $"{newLines.Count} lines";
            return $"Wrote {fileName}, {lineCount}";
        }

        List<string> oldLines = SplitLines(oldText);
        ChangedLines changedLines = ChangedLines.Find(oldLines, newLines);
        if (changedLines.Added.Count == 0 && changedLines.Removed.Count == 0)
        {
            return DescribeSameLines(fileName, oldLines, newLines);
        }
        return DescribeChangedNames(fileName, oldLines, newLines, changedLines)
            ?? DescribeFirstLine(fileName, oldLines, newLines, changedLines);
    }

    /// <summary>"a", "a and b" or "a and 2 more".</summary>
    public static string Join(IReadOnlyList<string> names)
    {
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => $"{names[0]} and {names.Count - 1} more"
        };
    }

    private static List<string> SplitLines(string text)
    {
        List<string> lines = [.. text.Replace("\r\n", "\n").Split('\n')];
        // The line break at the end of a file does not start another line.
        if (lines.Count > 1 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        return lines;
    }

    /// <summary>For an edit after which every line is still there.</summary>
    private static string DescribeSameLines(string fileName, List<string> oldLines, List<string> newLines)
    {
        IEnumerable<string> oldOrder = oldLines.Select(line => line.Trim()).Where(line => line.Length > 0);
        IEnumerable<string> newOrder = newLines.Select(line => line.Trim()).Where(line => line.Length > 0);
        return oldOrder.SequenceEqual(newOrder)
            ? $"Changed the spacing in {fileName}"
            : $"Moved lines in {fileName}";
    }

    /// <summary>For an edit that adds or removes whole functions or types. Null for other edits.</summary>
    private static string? DescribeChangedNames(
        string fileName, List<string> oldLines, List<string> newLines, ChangedLines changedLines)
    {
        List<string> added = NamesOn(changedLines.Added, newLines, oldLines, fileName);
        List<string> removed = NamesOn(changedLines.Removed, oldLines, newLines, fileName);
        if (added.Count == 0 && removed.Count == 0)
        {
            return null;
        }
        if (removed.Count == 0)
        {
            return $"Added {Join(added)} to {fileName}";
        }
        if (added.Count == 0)
        {
            return $"Removed {Join(removed)} from {fileName}";
        }
        return $"Replaced {Join(removed)} with {Join(added)} in {fileName}";
    }

    /// <summary>
    /// The functions and types that start on these lines, and that the other text does not have.
    /// Leaves out the ones inside another one: for a new class, its name says enough.
    /// </summary>
    private static List<string> NamesOn(
        List<int> lineIndexes, List<string> lines, List<string> otherLines, string fileName)
    {
        HashSet<string> otherNames = [];
        foreach (string line in otherLines)
        {
            if (CodeNames.DeclaredOn(line, fileName) is { } otherName)
            {
                otherNames.Add(otherName);
            }
        }

        List<string> foundNames = [];
        int smallestIndentation = int.MaxValue;
        foreach (int lineIndex in lineIndexes)
        {
            string line = lines[lineIndex];
            string? name = CodeNames.DeclaredOn(line, fileName);
            if (name is null || otherNames.Contains(name))
            {
                continue;
            }
            int indentation = Indentation.Leading(line).Length;
            if (indentation < smallestIndentation)
            {
                smallestIndentation = indentation;
                foundNames.Clear();
            }
            if (indentation == smallestIndentation && !foundNames.Contains(name))
            {
                foundNames.Add(name);
            }
        }
        return foundNames;
    }

    /// <summary>
    /// Shows the first line that is new, or that is gone, and says which function it is in when that is known.
    /// </summary>
    private static string DescribeFirstLine(
        string fileName, List<string> oldLines, List<string> newLines, ChangedLines changedLines)
    {
        bool onlyRemoves = changedLines.Added.Count == 0;
        List<string> lines = onlyRemoves ? oldLines : newLines;
        List<int> lineIndexes = onlyRemoves ? changedLines.Removed : changedLines.Added;
        int shownIndex = lineIndexes[0];
        foreach (int lineIndex in lineIndexes)
        {
            // A line with only a bracket says nothing.
            if (lines[lineIndex].Any(char.IsLetterOrDigit))
            {
                shownIndex = lineIndex;
                break;
            }
        }
        string shownLine = TextTools.Shorten(lines[shownIndex].Trim(), MaxLineCharacters);

        if (CodeNames.Around(shownIndex, lines, fileName) is { } place)
        {
            string placeAction = onlyRemoves ? "Removed from" : "Changed";
            return $"{placeAction} {place} in {fileName}: {shownLine}";
        }
        if (onlyRemoves)
        {
            return $"Removed from {fileName}: {shownLine}";
        }
        string action = changedLines.Removed.Count == 0 ? "Added to" : "Changed";
        return $"{action} {fileName}: {shownLine}";
    }
}

/// <summary>
/// Which lines an edit added and removed, as places in the new and in the old lines.
/// Lines that only moved to the left or right don't count, and neither do empty ones.
/// </summary>
internal sealed record ChangedLines(List<int> Added, List<int> Removed)
{
    public static ChangedLines Find(List<string> oldLines, List<string> newLines)
    {
        List<string> oldTexts = [.. oldLines.Select(line => line.Trim())];
        List<string> newTexts = [.. newLines.Select(line => line.Trim())];

        // Agents often send the whole file, so first skip what is the same at the start and at the end.
        int start = 0;
        while (start < oldTexts.Count && start < newTexts.Count && oldTexts[start] == newTexts[start])
        {
            start += 1;
        }
        int oldEnd = oldTexts.Count;
        int newEnd = newTexts.Count;
        while (oldEnd > start && newEnd > start && oldTexts[oldEnd - 1] == newTexts[newEnd - 1])
        {
            oldEnd -= 1;
            newEnd -= 1;
        }

        List<string> oldPart = oldTexts[start..oldEnd];
        List<string> newPart = newTexts[start..newEnd];
        return new ChangedLines(
            Added: FindMissing(newPart, oldPart, start),
            Removed: FindMissing(oldPart, newPart, start));
    }

    /// <summary>The places of the lines that the other text does not have.</summary>
    /// <param name="start">Where the first of these texts is in the whole text.</param>
    private static List<int> FindMissing(List<string> texts, List<string> otherTexts, int start)
    {
        // A line can be there several times, so count how many of them the other text has.
        Dictionary<string, int> countsLeft = [];
        foreach (string text in otherTexts)
        {
            countsLeft[text] = countsLeft.GetValueOrDefault(text) + 1;
        }
        List<int> foundLines = [];
        for (int i = 0; i < texts.Count; i++)
        {
            string text = texts[i];
            int countLeft = countsLeft.GetValueOrDefault(text);
            if (countLeft > 0)
            {
                countsLeft[text] = countLeft - 1;
            }
            else if (text.Length > 0)
            {
                foundLines.Add(start + i);
            }
        }
        return foundLines;
    }
}

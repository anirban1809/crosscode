namespace Crosscode.Core;

/// <summary>Everything to show beside one hunk.</summary>
public sealed record HunkNotes
{
    public ValueList<Explanation> Explanations { get; init; } = [];
    public ValueList<ReviewNote> ReviewNotes { get; init; } = [];
}

/// <summary>Decides which explanation belongs next to which hunk.</summary>
public static class NoteMatcher
{
    /// <summary>
    /// Returns the notes for each hunk, stored under the hunk's id.
    /// A hunk with no explanation is one the agent did not account for.
    /// </summary>
    public static ValueMap<string, HunkNotes> Match(Step step, IReadOnlyList<FileDiff> files)
    {
        var notes = new Dictionary<string, HunkNotes>();
        foreach (Hunk hunk in files.SelectMany(file => file.Hunks))
        {
            notes[hunk.Id] = new HunkNotes();
        }

        foreach (Explanation explanation in step.Explanations)
        {
            if (NearestHunk(explanation.File, explanation.Line, files) is { } hunk)
            {
                HunkNotes current = notes[hunk.Id];
                notes[hunk.Id] = current with { Explanations = current.Explanations.Adding(explanation) };
            }
        }
        foreach (ReviewNote note in step.ReviewNotes)
        {
            if (NearestHunk(note.File, note.Line, files) is { } hunk)
            {
                HunkNotes current = notes[hunk.Id];
                notes[hunk.Id] = current with { ReviewNotes = current.ReviewNotes.Adding(note) };
            }
        }
        return notes.ToValueMap();
    }

    public static bool HasUnexplainedChange(Step step, IReadOnlyList<FileDiff> files)
    {
        return Match(step, files).Values.Any(notes => notes.Explanations.IsEmpty);
    }

    /// <summary>
    /// Agents often give a line number that is slightly off, so this picks the
    /// closest hunk in the right file instead of needing an exact match.
    /// </summary>
    private static Hunk? NearestHunk(string file, int line, IReadOnlyList<FileDiff> files)
    {
        FileDiff? matchingFile = files.FirstOrDefault(diff => IsSamePath(file, diff.Path));
        return matchingFile?.Hunks.MinBy(hunk => hunk.DistanceToLine(line));
    }

    /// <summary>
    /// Agents may write "./a.go" or a full path instead of "a.go", and "\" instead of "/" on Windows.
    /// </summary>
    private static bool IsSamePath(string agentPath, string diffPath)
    {
        string path = OperatingSystem.IsWindows() ? agentPath.Replace('\\', '/') : agentPath;
        return string.Equals(path, diffPath, PathTools.Comparison)
            || path.EndsWith("/" + diffPath, PathTools.Comparison);
    }
}

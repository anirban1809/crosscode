namespace Crosscode.Core;

/// <summary>
/// A place in a text, the way language servers count it: lines and characters start at 0.
/// Characters are counted the way C# counts them, so an emoji counts as two.
/// </summary>
public sealed record TextPosition(int Line, int Character);

/// <summary>The end is the first place that is not part of the range.</summary>
public sealed record TextRange(TextPosition Start, TextPosition End);

/// <summary>A part of a text, counted in characters from the start of that text.</summary>
public sealed record TextSpan(int Start, int Length)
{
    /// <summary>The first place that is not part of the span.</summary>
    public int End => Start + Length;
}

/// <summary>Lines that belong together, such as 12 to 20. Both of them are included.</summary>
public sealed record LineRange(int First, int Last);

/// <summary>Knows where each line of a text starts, to go from a place in the whole text to a line and back.</summary>
public sealed record TextLines
{
    /// <summary>Where each line starts in the whole text. There is always at least one line.</summary>
    private readonly ValueList<int> starts;
    private readonly int textLength;

    public TextLines(string text)
    {
        List<int> foundStarts = [0];
        int newline = text.IndexOf('\n');
        while (newline >= 0)
        {
            int nextStart = newline + 1;
            foundStarts.Add(nextStart);
            newline = text.IndexOf('\n', nextStart);
        }
        starts = foundStarts.ToValueList();
        textLength = text.Length;
    }

    public int Count => starts.Count;

    /// <summary>Line numbers start at 1.</summary>
    public int StartOfLine(int lineNumber)
    {
        return starts[lineNumber - 1];
    }

    /// <summary>Where the line ends, without its line break.</summary>
    public int EndOfLine(int lineNumber)
    {
        return lineNumber == starts.Count ? textLength : starts[lineNumber] - 1;
    }

    /// <summary>The line with its line break. The last line has none.</summary>
    public TextSpan RangeOfLine(int lineNumber)
    {
        int start = starts[lineNumber - 1];
        int end = lineNumber == starts.Count ? textLength : starts[lineNumber];
        return new TextSpan(start, end - start);
    }

    /// <summary>Finds the last line that starts at or before this place, by halving the list each time.</summary>
    public int LineNumberAt(int place)
    {
        int low = 0;
        int high = starts.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (starts[middle] <= place)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }
        return low + 1;
    }

    public TextPosition PositionAt(int place)
    {
        int lineNumber = LineNumberAt(place);
        return new TextPosition(lineNumber - 1, place - starts[lineNumber - 1]);
    }

    /// <summary>
    /// A position after the end of its line, or after the end of the text, moves back to that end.
    /// A language server may answer about a version of the text that was a little longer.
    /// </summary>
    public int PlaceOf(TextPosition position)
    {
        if (position.Line < 0)
        {
            return 0;
        }
        if (position.Line >= starts.Count)
        {
            return textLength;
        }
        int lineNumber = position.Line + 1;
        int lineEnd = EndOfLine(lineNumber);
        int lineLength = lineEnd - StartOfLine(lineNumber);
        return StartOfLine(lineNumber) + Math.Clamp(position.Character, 0, lineLength);
    }

    public TextSpan RangeOf(TextRange range)
    {
        int start = PlaceOf(range.Start);
        int end = Math.Max(PlaceOf(range.End), start);
        return new TextSpan(start, end - start);
    }
}

/// <summary>The spaces or tabs at the start of lines.</summary>
public static class Indentation
{
    private const string Standard = "    ";

    /// <summary>The spaces or tabs at the start of this line.</summary>
    public static string Leading(string line)
    {
        int length = line.Length - line.TrimStart(' ', '\t').Length;
        return line[..length];
    }

    /// <summary>One level of indentation, the way this file already does it.</summary>
    public static string UnitIn(IReadOnlyList<string> lines, string path)
    {
        foreach (string line in lines)
        {
            if (line.StartsWith('\t'))
            {
                return "\t";
            }
            int spaceCount = Leading(line).Length;
            bool isComment = line[spaceCount..].StartsWith('*');
            // One space is most often a detail of the text, such as in a long comment.
            if (spaceCount >= 2 && !isComment)
            {
                return new string(' ', Math.Min(spaceCount, Standard.Length));
            }
        }
        // Go code and makefiles are always written with tabs.
        bool usesTabs = path.EndsWith(".go", StringComparison.Ordinal) || FileTree.NameOf(path) == "Makefile";
        return usesTabs ? "\t" : Standard;
    }

    /// <summary>What the next line starts with when the user presses Return after this text.</summary>
    public static string AfterReturn(string textBeforeCursor, string unit)
    {
        string current = Leading(textBeforeCursor);
        string text = textBeforeCursor.TrimEnd(' ');
        bool isAfterOpeningBracket = text.EndsWith('{') || text.EndsWith('(') || text.EndsWith('[');
        return isAfterOpeningBracket ? current + unit : current;
    }

    /// <summary>Moves a line one level to the left.</summary>
    public static string RemovingOneLevel(string line, string unit)
    {
        if (line.StartsWith('\t'))
        {
            return line[1..];
        }
        int spaceCount = line.Length - line.TrimStart(' ').Length;
        int spacesPerLevel = unit == "\t" ? Standard.Length : unit.Length;
        return line[Math.Min(spaceCount, spacesPerLevel)..];
    }
}

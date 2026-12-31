using System.Globalization;
using System.Text;

namespace Crosscode.Core;

/// <summary>
/// Reads the text of a skill file. It starts with a block of fields, and the instructions come after it.
/// The text of a field can go on in the lines below its name:
/// <code>
/// ---
/// name: release-notes
/// description: >-
///   Writes the release notes.
///   Use it before a release.
/// ---
/// Read the commits since the last release.
/// </code>
/// Files from Windows can be read as they are. The functions that change a text give back lines that end with "\n".
/// </summary>
internal static class SkillFile
{
    private const string Edge = "---";

    /// <summary>These marks say that the text of a field is in the lines below its name.</summary>
    private static readonly string[] MarksForLongText = [">", ">-", ">+", "|", "|-", "|+"];

    /// <summary>These words mean something else than text when they have no quotes.</summary>
    private static readonly string[] WordsWithMeaning = ["true", "false", "yes", "no", "on", "off", "null", "y", "n"];

    // Without the "true", reading damaged text would replace parts of it, and saving would lose them.
    private static readonly UTF8Encoding StrictEncoding =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Reads a file. Throws a DecoderFallbackException when it does not hold text.</summary>
    internal static string Read(string path) => File.ReadAllText(path, StrictEncoding);

    /// <summary>Reads a file. Null when it does not exist or can't be read.</summary>
    internal static string? ReadIfPossible(string path)
    {
        try
        {
            return Read(path);
        }
        catch (Exception error) when (IsReadingProblem(error))
        {
            return null;
        }
    }

    internal static bool IsReadingProblem(Exception error)
    {
        return error is IOException or UnauthorizedAccessException or DecoderFallbackException;
    }

    /// <summary>
    /// The number of lines in the block of fields, with both edges. 0 when there is no such block.
    /// </summary>
    private static int CountFieldLines(string[] lines)
    {
        if (!IsEdge(lines[0]))
        {
            return 0;
        }
        for (int i = 1; i < lines.Length; i++)
        {
            if (IsEdge(lines[i]))
            {
                return i + 1;
            }
        }
        return 0;
    }

    private static bool IsEdge(string line) => line.Trim() == Edge;

    internal static string Instructions(string text)
    {
        string[] lines = text.Lines();
        return string.Join("\n", lines.Skip(CountFieldLines(lines))).Trim();
    }

    /// <summary>The text after the fields, without the empty line that comes first.</summary>
    internal static string TextBelowFields(string text)
    {
        string[] lines = text.Lines();
        int firstLine = CountFieldLines(lines);
        if (firstLine == 0)
        {
            return text;
        }
        if (firstLine < lines.Length && lines[firstLine].Length == 0)
        {
            firstLine++;
        }
        return string.Join("\n", lines.Skip(firstLine));
    }

    internal static string ReplacingTextBelowFields(string text, string newText)
    {
        string[] lines = text.Lines();
        int fieldLineCount = CountFieldLines(lines);
        if (fieldLineCount == 0)
        {
            return newText;
        }
        string fields = string.Join("\n", lines.Take(fieldLineCount));
        return fields + "\n\n" + newText;
    }

    internal static Dictionary<string, string> Fields(string text)
    {
        string[] lines = text.Lines();
        var valueLines = new Dictionary<string, List<string>>();
        List<string>? currentLines = null;
        foreach (string line in lines.Take(CountFieldLines(lines)))
        {
            if (IsIndented(line))
            {
                currentLines?.Add(line.Trim());
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }
            currentLines = [line[(colon + 1)..].Trim()];
            valueLines[line[..colon]] = currentLines;
        }

        var fields = new Dictionary<string, string>();
        foreach ((string name, List<string> linesOfValue) in valueLines)
        {
            fields[name] = ReadValue(linesOfValue);
        }
        return fields;
    }

    private static bool IsIndented(string line) => line.StartsWith(' ') || line.StartsWith('\t');

    private static string ReadValue(List<string> lines)
    {
        if (MarksForLongText.Contains(lines[0]))
        {
            return string.Join(" ", lines.Skip(1));
        }
        string value = string.Join(" ", lines.Where(line => line.Length > 0));
        if (value.Length < 2)
        {
            return value;
        }
        string textInside = value[1..^1];
        if (value.StartsWith('\'') && value.EndsWith('\''))
        {
            return textInside.Replace("''", "'");
        }
        if (value.StartsWith('"') && value.EndsWith('"'))
        {
            return RemoveBackslashes(textInside);
        }
        return value;
    }

    // MARK: Changing a field

    /// <summary>Adds the field when the file does not have it yet.</summary>
    internal static string ReplacingField(string name, string text, string value)
    {
        string newLine = name + ": " + WriteValue(value);
        List<string> lines = text.Lines().ToList();
        int fieldLineCount = CountFieldLines(lines.ToArray());
        if (fieldLineCount == 0)
        {
            return string.Join("\n", Edge, newLine, Edge, "", text);
        }

        int endIndex = fieldLineCount - 1;
        int firstIndex = lines.FindIndex(0, endIndex, line => line.StartsWith(name + ":", StringComparison.Ordinal));
        if (firstIndex < 0)
        {
            lines.Insert(endIndex, newLine);
            return string.Join("\n", lines);
        }
        // The old text can go on in the lines below.
        int nextIndex = firstIndex + 1;
        while (nextIndex < endIndex && (IsIndented(lines[nextIndex]) || lines[nextIndex].Length == 0))
        {
            nextIndex++;
        }
        lines.RemoveRange(firstIndex, nextIndex - firstIndex);
        lines.Insert(firstIndex, newLine);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Puts quotes around the text when it could mean something else without them, such as "true" or "a: b".
    /// </summary>
    private static string WriteValue(string value)
    {
        bool hasOnlySafeCharacters = value.EnumerateRunes().All(IsSafe);
        bool startsWithLetter = value.Length > 0 && char.IsLetter(value[0]);
        bool hasSpaceAtEnd = value.EndsWith(' ');
        bool hasMeaning = WordsWithMeaning.Contains(value.ToLowerInvariant());
        if (hasOnlySafeCharacters && startsWithLetter && !hasSpaceAtEnd && !hasMeaning)
        {
            return value;
        }
        string markedValue = value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        return "\"" + markedValue + "\"";
    }

    private static bool IsSafe(Rune character)
    {
        if (Rune.IsLetter(character) || Rune.IsDigit(character))
        {
            return true;
        }
        // An accent can be a character of its own, after its letter.
        bool isAccent = Rune.GetUnicodeCategory(character)
            is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
        return isAccent || " -_.,()/".Contains(character.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Between double quotes, a backslash gives the next character another meaning:
    /// \n is a new line, and \" is a quote.
    /// </summary>
    private static string RemoveBackslashes(string text)
    {
        var result = new StringBuilder();
        bool isAfterBackslash = false;
        foreach (char character in text)
        {
            if (isAfterBackslash)
            {
                result.Append(MeaningAfterBackslash(character));
                isAfterBackslash = false;
            }
            else if (character == '\\')
            {
                isAfterBackslash = true;
            }
            else
            {
                result.Append(character);
            }
        }
        return result.ToString();
    }

    private static char MeaningAfterBackslash(char character) => character switch
    {
        'n' => '\n',
        't' => '\t',
        _ => character
    };
}

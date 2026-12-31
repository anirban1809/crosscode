using System.Text;

namespace Crosscode.Core;

/// <summary>
/// Reads the texts in a TOML file, the format of Codex's settings. Skips numbers and lists.
/// </summary>
internal static class SimpleToml
{
    /// <summary>All ways to write a text. The longer marks come first, because they start with a shorter one.</summary>
    private static readonly string[] AllQuotes = ["\"\"\"", "'''", "\"", "'"];

    /// <summary>A text of more than one line stands between three of these.</summary>
    private static readonly string[] LongTextQuotes = ["\"\"\"", "'''"];

    /// <param name="name">Empty for the lines above the first section.</param>
    internal sealed class Section(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, string> Values { get; } = [];
    }

    internal static List<Section> ReadSections(string text)
    {
        List<Section> sections = [new Section("")];
        var lines = new Queue<string>(text.Lines());
        while (lines.TryDequeue(out string? nextLine))
        {
            string line = nextLine.Trim();
            if (line.StartsWith('['))
            {
                // Both "[setup]" and "[[actions]]" start a section.
                sections.Add(new Section(line.Trim('[', ']', ' ')));
                continue;
            }
            int equalsSign = line.IndexOf('=');
            if (equalsSign < 0 || line.StartsWith('#'))
            {
                continue;
            }
            string name = line[..equalsSign].Trim();
            string value = AddLinesOfLongText(line[(equalsSign + 1)..].Trim(), lines);
            if (ReadText(value) is { } readableText)
            {
                sections[^1].Values[name] = readableText;
            }
        }
        return sections;
    }

    /// <summary>Takes more lines, until the quotes that end the text.</summary>
    private static string AddLinesOfLongText(string value, Queue<string> lines)
    {
        string? quotes = LongTextQuotes.FirstOrDefault(quotes => value.StartsWith(quotes, StringComparison.Ordinal));
        if (quotes is null)
        {
            return value;
        }
        string longText = value;
        while (longText.IndexOf(quotes, quotes.Length, StringComparison.Ordinal) < 0
            && lines.TryDequeue(out string? nextLine))
        {
            longText += "\n" + nextLine;
        }
        return longText;
    }

    /// <summary>Takes the quotes off a text. Null when it is not a text.</summary>
    internal static string? ReadText(string quoted)
    {
        string? quotes = AllQuotes.FirstOrDefault(quotes => quoted.StartsWith(quotes, StringComparison.Ordinal));
        if (quotes is null)
        {
            return null;
        }
        // Between single quotes, a backslash is only a backslash. That is handy for the paths of Windows.
        bool hasEscapes = quotes.StartsWith('"');
        var text = new StringBuilder();
        int position = quotes.Length;
        while (position < quoted.Length)
        {
            if (string.CompareOrdinal(quoted, position, quotes, 0, quotes.Length) == 0)
            {
                // A line break right after the opening quotes does not count.
                bool startsWithLineBreak = quotes.Length == 3 && text.Length > 0 && text[0] == '\n';
                return startsWithLineBreak ? text.ToString(1, text.Length - 1) : text.ToString();
            }
            bool isEscape = hasEscapes && quoted[position] == '\\' && position + 1 < quoted.Length;
            if (isEscape)
            {
                position++;
                text.Append(MeaningAfterBackslash(quoted[position]));
            }
            else
            {
                text.Append(quoted[position]);
            }
            position++;
        }
        return null;
    }

    private static char MeaningAfterBackslash(char character) => character switch
    {
        'n' => '\n',
        't' => '\t',
        _ => character
    };
}

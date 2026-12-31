using System.Net;
using System.Text.RegularExpressions;

namespace Crosscode.Core;

/// <summary>Reads the parts that links in a message are made of.</summary>
internal static partial class MarkdownLinks
{
    /// <summary>A tag such as &lt;a href="x"&gt;, with any number of settings in it.</summary>
    public const string OpeningTag =
        @"<[A-Za-z][A-Za-z0-9-]*(?:\s+[A-Za-z_:][A-Za-z0-9_.:-]*(?:\s*=\s*(?:[^\s""'=<>`]+|'[^']*'|""[^""]*""))?)*\s*/?>";
    public const string ClosingTag = @"</[A-Za-z][A-Za-z0-9-]*\s*>";

    private const int MaxLabelCharacters = 1_000;

    /// <summary>The address of a link, and where the text goes on after it.</summary>
    public sealed record Destination(string Address, int End);

    /// <summary>An address with a name, which other parts of the message can use. The length is that of its text.</summary>
    public sealed record Definition(string Label, string Address, int Length);

    // MARK: Definitions

    /// <summary>Reads "[name]: address 'title'" at the start of a text. Null when there is something else.</summary>
    public static Definition? ReadDefinition(string text)
    {
        int labelEnd = FindLabelEnd(text, start: 0);
        if (labelEnd < 0 || labelEnd >= text.Length || text[labelEnd] != ':')
        {
            return null;
        }
        string label = NormalizeLabel(text[1..(labelEnd - 1)]);
        Destination? destination = ReadDestination(text, SkipSpaces(text, labelEnd + 1));
        if (label.Length == 0 || destination is null)
        {
            return null;
        }

        int titleStart = SkipSpaces(text, destination.End);
        if (titleStart > destination.End && FindTitleEnd(text, titleStart) is { } titleEnd
            && FindLineEnd(text, titleEnd) is { } endWithTitle)
        {
            return new Definition(label, destination.Address, endWithTitle);
        }
        if (FindLineEnd(text, destination.End) is { } endWithoutTitle)
        {
            return new Definition(label, destination.Address, endWithoutTitle);
        }
        return null;
    }

    /// <summary>The start of the next line. Null when there is more text on this one.</summary>
    private static int? FindLineEnd(string text, int start)
    {
        int position = start;
        while (position < text.Length && text[position] is ' ' or '\t')
        {
            position += 1;
        }
        if (position == text.Length)
        {
            return position;
        }
        return text[position] == '\n' ? position + 1 : null;
    }

    // MARK: Labels

    /// <summary>The place after the "]" that belongs to the "[" at the start. -1 when this is not a label.</summary>
    public static int FindLabelEnd(string text, int start)
    {
        if (start >= text.Length || text[start] != '[')
        {
            return -1;
        }
        int lastPlace = Math.Min(text.Length, start + MaxLabelCharacters);
        for (int i = start + 1; i < lastPlace; i++)
        {
            switch (text[i])
            {
                case ']':
                    return i + 1;
                case '[':
                    return -1;
                case '\\':
                    i += 1;
                    break;
            }
        }
        return -1;
    }

    /// <summary>Names that differ only in their spaces are the same.</summary>
    public static string NormalizeLabel(string label) => SpacesPattern().Replace(label.Trim(), " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesPattern();

    // MARK: Addresses and titles

    /// <summary>Null when there is no address at this place.</summary>
    public static Destination? ReadDestination(string text, int start)
    {
        if (start >= text.Length)
        {
            return null;
        }
        return text[start] == '<' ? ReadBracketedDestination(text, start) : ReadPlainDestination(text, start);
    }

    /// <summary>An address in &lt; and &gt; can have spaces in it.</summary>
    private static Destination? ReadBracketedDestination(string text, int start)
    {
        for (int i = start + 1; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '>':
                    return new Destination(ReadAddress(text[(start + 1)..i]), i + 1);
                case '<' or '\n':
                    return null;
                case '\\':
                    i += 1;
                    break;
            }
        }
        return null;
    }

    private static Destination? ReadPlainDestination(string text, int start)
    {
        const int maxOpenBrackets = 32;
        int openBrackets = 0;
        int position = start;
        while (position < text.Length)
        {
            char character = text[position];
            bool isEscape = character == '\\' && position + 1 < text.Length && IsAsciiPunctuation(text[position + 1]);
            if (isEscape)
            {
                position += 2;
                continue;
            }
            if (character == ' ' || char.IsControl(character) || (character == ')' && openBrackets == 0))
            {
                break;
            }
            if (character == '(')
            {
                openBrackets += 1;
            }
            else if (character == ')')
            {
                openBrackets -= 1;
            }
            if (openBrackets > maxOpenBrackets)
            {
                return null;
            }
            position += 1;
        }
        bool isEmpty = position == start && !(position < text.Length && text[position] == ')');
        return isEmpty || openBrackets > 0 ? null : new Destination(ReadAddress(text[start..position]), position);
    }

    private static string ReadAddress(string text)
    {
        // The "\" in C:\work\.config separates folders. It does not protect the character after it.
        return FilePaths.StartsWithDrive(text) ? text : WithoutEscapes(text);
    }

    /// <summary>The place after a title in quotes or brackets. Null when there is no title at this place.</summary>
    public static int? FindTitleEnd(string text, int start)
    {
        if (start >= text.Length || text[start] is not ('"' or '\'' or '('))
        {
            return null;
        }
        char end = text[start] == '(' ? ')' : text[start];
        for (int i = start + 1; i < text.Length; i++)
        {
            if (text[i] == end)
            {
                return i + 1;
            }
            if (text[i] == '\\')
            {
                i += 1;
            }
        }
        return null;
    }

    /// <summary>Moves past spaces and at most one line break.</summary>
    public static int SkipSpaces(string text, int start)
    {
        int position = start;
        bool hasLineBreak = false;
        while (position < text.Length && text[position] is ' ' or '\t' or '\n')
        {
            if (text[position] == '\n')
            {
                if (hasLineBreak)
                {
                    break;
                }
                hasLineBreak = true;
            }
            position += 1;
        }
        return position;
    }

    // MARK: Special characters

    public static bool IsAsciiPunctuation(char character)
    {
        return char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character));
    }

    /// <summary>Reads "\*" as "*", and "&amp;amp;" as "&amp;".</summary>
    public static string WithoutEscapes(string text)
    {
        return EscapePattern().Replace(text, match =>
        {
            return match.Value[0] == '\\' ? match.Value[1..] : ReadNamedCharacter(match.Value);
        });
    }

    /// <summary>The same text when there is no character with this name.</summary>
    public static string ReadNamedCharacter(string name)
    {
        // The character with number 0 would end the text for some parts of Windows.
        return WebUtility.HtmlDecode(name).Replace('\0', '\uFFFD');
    }

    [GeneratedRegex(@"\\[!-/:-@\[-`{-~]|" + NamedCharacter)]
    private static partial Regex EscapePattern();

    /// <summary>Such as "&amp;copy;" or "&amp;#35;", the way web pages write special characters.</summary>
    public const string NamedCharacter = "&(?:#[xX][0-9a-fA-F]{1,6}|#[0-9]{1,7}|[A-Za-z][A-Za-z0-9]{1,31});";
}

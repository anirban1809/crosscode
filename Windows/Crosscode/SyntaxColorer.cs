using System.Globalization;

namespace Crosscode;

/// <summary>A few characters that have the same color.</summary>
public sealed record SyntaxPiece(string Text, ThemeColor Color);

/// <summary>
/// Colors one line of code. It knows words that are common to many languages,
/// which is enough to make a diff easy to scan.
/// </summary>
public static class SyntaxColorer
{
    private const string Quotes = "\"'`";
    private const string TabAsSpaces = "    ";

    private static readonly HashSet<string> Keywords =
    [
        "as", "async", "await", "bool", "break", "case", "catch", "class", "const", "continue", "def", "default",
        "defer", "do", "elif", "else", "enum", "error", "export", "extends", "extension", "False", "false", "final",
        "fn", "for", "from", "func", "function", "go", "guard", "if", "impl", "implements", "import", "in", "int",
        "interface", "is", "let", "map", "match", "mut", "new", "nil", "None", "not", "null", "or", "package",
        "pass", "private", "protocol", "public", "raise", "range", "return", "select", "self", "static", "string",
        "struct", "super", "switch", "this", "throw", "throws", "True", "true", "try", "type", "undefined", "use",
        "var", "void", "while", "with", "yield"
    ];

    private static readonly string[] EndingsWithHashComments = [".py", ".rb", ".sh", ".yml", ".yaml", ".toml"];

    /// <summary>The colors of a line on its own, for text that is not in an editor. Tabs become spaces.</summary>
    public static IReadOnlyList<SyntaxPiece> Color(string line, string fileName)
    {
        bool isInComment = false;
        return Pieces(line.Replace("\t", TabAsSpaces), fileName, ref isInComment);
    }

    /// <summary>
    /// `isInComment` says whether the line starts inside a comment that began on an earlier line.
    /// Afterwards it says the same about the next line.
    /// </summary>
    public static IReadOnlyList<SyntaxPiece> Pieces(string line, string fileName, ref bool isInComment)
    {
        bool usesHashComments = EndingsWithHashComments.Any(
            ending => fileName.EndsWith(ending, StringComparison.Ordinal));
        List<SyntaxPiece> pieces = [];
        // Neighbors with the same color become one piece, so that there is less to draw.
        int pieceStart = 0;
        ThemeColor pieceColor = Theme.Ink;
        int position = 0;

        while (position < line.Length)
        {
            int start = position;
            ThemeColor color;

            if (isInComment || (!usesHashComments && HasPair('/', '*', line, position)))
            {
                position = EndOfLongComment(line, position, ref isInComment);
                color = Theme.Soft;
            }
            else if (StartsComment(line, position, usesHashComments))
            {
                position = line.Length;
                color = Theme.Soft;
            }
            else if (Quotes.Contains(line[position]))
            {
                position = Math.Min(EndOfString(line, position), line.Length);
                color = Theme.String;
            }
            else if (IsWordCharacter(line, position))
            {
                while (position < line.Length && IsWordCharacter(line, position))
                {
                    position += LengthOfCharacter(line, position);
                }
                bool isCalled = position < line.Length && line[position] == '(';
                color = WordColor(line[start..position], isCalled);
            }
            else
            {
                position += LengthOfCharacter(line, position);
                color = Theme.Ink;
            }

            if (color != pieceColor && start > pieceStart)
            {
                pieces.Add(new SyntaxPiece(line[pieceStart..start], pieceColor));
                pieceStart = start;
            }
            pieceColor = color;
        }
        if (line.Length > pieceStart)
        {
            pieces.Add(new SyntaxPiece(line[pieceStart..], pieceColor));
        }
        return pieces;
    }

    /// <summary>Returns the position after the comment, or the end of the line when it goes on.</summary>
    private static int EndOfLongComment(string line, int start, ref bool isInComment)
    {
        // The star of the opening mark is not part of the closing mark.
        int searchStart = isInComment ? start : start + 2;
        int closingMark = line.IndexOf("*/", searchStart, StringComparison.Ordinal);
        isInComment = closingMark < 0;
        return isInComment ? line.Length : closingMark + 2;
    }

    private static bool HasPair(char first, char second, string line, int position)
    {
        return position + 1 < line.Length && line[position] == first && line[position + 1] == second;
    }

    private static ThemeColor WordColor(string word, bool isCalled)
    {
        if (Keywords.Contains(word))
        {
            return Theme.Keyword;
        }
        return isCalled ? Theme.Function : Theme.Ink;
    }

    internal static bool IsWordCharacter(string text, int position)
    {
        if (text[position] == '_' || char.IsLetter(text, position) || char.IsNumber(text, position))
        {
            return true;
        }
        // An accent can be a character of its own, after the letter that it belongs to.
        UnicodeCategory category = char.GetUnicodeCategory(text, position);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Characters such as emoji take two places in a text, and must not be cut in half.</summary>
    private static int LengthOfCharacter(string text, int position) => char.IsSurrogatePair(text, position) ? 2 : 1;

    private static bool StartsComment(string line, int position, bool usesHashComments)
    {
        return usesHashComments ? line[position] == '#' : HasPair('/', '/', line, position);
    }

    /// <summary>
    /// Returns the position just after the closing quote. An apostrophe with no
    /// partner on the line is treated as a single character.
    /// </summary>
    private static int EndOfString(string line, int start)
    {
        char quote = line[start];
        int position = start + 1;
        while (position < line.Length)
        {
            if (line[position] == '\\')
            {
                position += 2;
                continue;
            }
            if (line[position] == quote)
            {
                return position + 1;
            }
            position += 1;
        }
        return start + 1;
    }
}

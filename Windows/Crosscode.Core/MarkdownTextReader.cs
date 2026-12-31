using System.Text;
using System.Text.RegularExpressions;

namespace Crosscode.Core;

/// <summary>
/// Finds what is bold, italic, code or a link in the text of one paragraph. It follows the rules of
/// https://spec.commonmark.org, and those of GitHub for ~~crossed out~~ text and addresses without brackets.
/// </summary>
internal sealed class MarkdownTextReader(IReadOnlyDictionary<string, string> linkAddresses)
{
    public AttributedString Read(string text)
    {
        return text.Length == 0 ? AttributedString.Empty : new MarkdownTextParser(text.Trim(' ', '\t'), linkAddresses).Read();
    }
}

/// <summary>Reads one text from start to end.</summary>
internal sealed partial class MarkdownTextParser(string text, IReadOnlyDictionary<string, string> linkAddresses)
{
    private enum PieceKind
    {
        Text,
        /// <summary>Text that never has an address in it, such as a tag of HTML.</summary>
        Fixed,
        LineBreak
    }

    /// <summary>A part of the text. Its look can still change while the text after it is read.</summary>
    private sealed class Piece(PieceKind kind, TextRun run)
    {
        public PieceKind Kind { get; } = kind;
        public TextRun Run { get; set; } = run;
    }

    /// <summary>Signs such as "**" that can start or end bold text.</summary>
    private sealed class Marks(int pieceIndex, char sign, int count, bool canOpen, bool canClose)
    {
        public int PieceIndex { get; } = pieceIndex;
        public char Sign { get; } = sign;
        public int FullCount { get; } = count;
        /// <summary>The signs that were not used yet.</summary>
        public int Count { get; set; } = count;
        public bool CanOpen { get; } = canOpen;
        public bool CanClose { get; } = canClose;
    }

    /// <summary>A "[" or "![" that may turn out to be the start of a link or a picture.</summary>
    private sealed class OpenBracket(int pieceIndex, int textStart, int markCount, bool isPicture)
    {
        public int PieceIndex { get; } = pieceIndex;
        /// <summary>Where the text between the brackets starts.</summary>
        public int TextStart { get; } = textStart;
        /// <summary>How many marks were waiting for their end before this bracket.</summary>
        public int MarkCount { get; } = markCount;
        public bool IsPicture { get; } = isPicture;
        /// <summary>A link can't have another link in it.</summary>
        public bool CanBeLink { get; set; } = true;
    }

    private readonly List<Piece> pieces = [];
    private readonly StringBuilder plainText = new();
    private readonly List<Marks> openMarks = [];
    private readonly List<OpenBracket> openBrackets = [];
    /// <summary>
    /// The last place of each number of ` signs in a row. Without this, a text with many of them
    /// would be searched again and again. Null until it is needed.
    /// </summary>
    private Dictionary<int, int>? lastCodeMarks;
    private int position;

    public AttributedString Read()
    {
        while (position < text.Length)
        {
            ReadNext();
        }
        FinishPlainText();
        ApplyMarks(firstMark: 0);
        return new AttributedString(JoinPieces());
    }

    private void ReadNext()
    {
        char character = text[position];
        bool wasRead = character switch
        {
            '\n' => ReadLineBreak(),
            '\\' => ReadEscape(),
            '`' => ReadCode(),
            '*' or '_' or '~' => ReadMarks(),
            '[' or '!' => ReadOpeningBracket(),
            ']' => ReadClosingBracket(),
            '<' => ReadTag(),
            '&' => ReadNamedCharacter(),
            ':' or 'w' => ReadAddress(),
            _ => false
        };
        if (!wasRead)
        {
            plainText.Append(character);
            position += 1;
        }
    }

    // MARK: Pieces

    private void FinishPlainText()
    {
        if (plainText.Length > 0)
        {
            pieces.Add(new Piece(PieceKind.Text, new TextRun(plainText.ToString())));
            plainText.Clear();
        }
    }

    private void Add(PieceKind kind, TextRun run)
    {
        FinishPlainText();
        pieces.Add(new Piece(kind, run));
    }

    /// <summary>Changes the look of all pieces between two others.</summary>
    private void ChangePieces(int after, int before, Func<TextRun, TextRun> change)
    {
        for (int i = after + 1; i < before; i++)
        {
            // A line break looks the same everywhere.
            if (pieces[i].Kind != PieceKind.LineBreak)
            {
                pieces[i].Run = change(pieces[i].Run);
            }
        }
    }

    /// <summary>Makes one run of the pieces that look the same.</summary>
    private ValueList<TextRun> JoinPieces()
    {
        List<TextRun> runs = [];
        var joinedText = new StringBuilder();
        for (int i = 0; i < pieces.Count; i++)
        {
            Piece piece = pieces[i];
            joinedText.Append(piece.Run.Text);
            bool goesOn = i + 1 < pieces.Count && pieces[i + 1].Kind == piece.Kind
                && pieces[i + 1].Run with { Text = "" } == piece.Run with { Text = "" };
            if (goesOn)
            {
                continue;
            }
            if (joinedText.Length > 0)
            {
                TextRun run = piece.Run with { Text = joinedText.ToString() };
                bool canHaveAddress = piece.Kind == PieceKind.Text && !run.IsCode && run.Link is null;
                runs.AddRange(canHaveAddress ? MarkdownAddresses.SplitMailAddresses(run) : [run]);
            }
            joinedText.Clear();
        }
        return JoinRuns(runs);
    }

    private static ValueList<TextRun> JoinRuns(List<TextRun> runs)
    {
        List<TextRun> joinedRuns = [];
        foreach (TextRun run in runs)
        {
            bool looksTheSame = joinedRuns.Count > 0 && joinedRuns[^1] with { Text = run.Text } == run;
            // Two links next to each other stay two links.
            if (looksTheSame && run.Link is null)
            {
                joinedRuns[^1] = run with { Text = joinedRuns[^1].Text + run.Text };
            }
            else
            {
                joinedRuns.Add(run);
            }
        }
        return joinedRuns.ToValueList();
    }

    // MARK: Line breaks and special characters

    /// <summary>
    /// Agents and users mean something by a new line, so it stays one. By the rules of
    /// markdown it would turn into a space.
    /// </summary>
    private bool ReadLineBreak()
    {
        while (plainText.Length > 0 && plainText[^1] == ' ')
        {
            plainText.Length -= 1;
        }
        Add(PieceKind.LineBreak, new TextRun(MarkdownReader.LineBreak));
        position += 1;
        while (position < text.Length && text[position] is ' ' or '\t')
        {
            position += 1;
        }
        return true;
    }

    /// <summary>A "\" in front of a sign means that the sign is only a character.</summary>
    private bool ReadEscape()
    {
        if (position + 1 >= text.Length)
        {
            return false;
        }
        char next = text[position + 1];
        if (next == '\n')
        {
            position += 1;
            return ReadLineBreak();
        }
        if (!MarkdownLinks.IsAsciiPunctuation(next) || IsInWindowsPath())
        {
            return false;
        }
        plainText.Append(next);
        position += 2;
        return true;
    }

    /// <summary>
    /// True for the last "\" of C:\work\.config. Agents on Windows write such paths in their sentences,
    /// and without its "\" the path would be wrong.
    /// </summary>
    private bool IsInWindowsPath()
    {
        const int longestPath = 260;
        int start = position;
        int firstPlace = Math.Max(0, position - longestPath);
        while (start > firstPlace && !char.IsWhiteSpace(text[start - 1]) && !"\"'`(<*".Contains(text[start - 1]))
        {
            start -= 1;
        }
        return FilePaths.StartsWithDrive(text[start..(position + 1)]);
    }

    /// <summary>Such as "&amp;copy;", the way web pages write special characters.</summary>
    private bool ReadNamedCharacter()
    {
        Match match = NamedCharacterPattern().Match(text, position);
        if (!match.Success)
        {
            return false;
        }
        string character = MarkdownLinks.ReadNamedCharacter(match.Value);
        if (character == match.Value)
        {
            return false;
        }
        plainText.Append(character);
        position += match.Length;
        return true;
    }

    // MARK: Code and tags

    private bool ReadCode()
    {
        int markCount = CountSame(position);
        int codeStart = position + markCount;
        int codeEnd = FindCodeEnd(codeStart, markCount);
        if (codeEnd < 0)
        {
            plainText.Append('`', markCount);
            position = codeStart;
            return true;
        }
        string code = text[codeStart..codeEnd].Replace('\n', ' ');
        // One space on each side makes room for code that starts or ends with a ` itself.
        bool hasRoom = code.StartsWith(' ') && code.EndsWith(' ') && code.Trim(' ').Length > 0;
        Add(PieceKind.Text, new TextRun(hasRoom ? code[1..^1] : code) { IsCode = true });
        position = codeEnd + markCount;
        return true;
    }

    /// <summary>The place of the same number of ` signs. -1 when there is none.</summary>
    private int FindCodeEnd(int start, int markCount)
    {
        if (lastCodeMarks is null)
        {
            lastCodeMarks = [];
            for (int i = start; i < text.Length; i++)
            {
                if (text[i] == '`')
                {
                    int count = CountSame(i);
                    lastCodeMarks[count] = i;
                    i += count - 1;
                }
            }
        }
        if (!lastCodeMarks.TryGetValue(markCount, out int lastPlace) || lastPlace < start)
        {
            return -1;
        }
        int place = text.IndexOf('`', start);
        while (place >= 0)
        {
            int count = CountSame(place);
            if (count == markCount)
            {
                return place;
            }
            place = text.IndexOf('`', place + count);
        }
        return -1;
    }

    /// <summary>How many times the character at this place is there in a row.</summary>
    private int CountSame(int start)
    {
        int end = start + 1;
        while (end < text.Length && text[end] == text[start])
        {
            end += 1;
        }
        return end - start;
    }

    private bool ReadTag()
    {
        Match address = BracketedAddressPattern().Match(text, position);
        if (address.Success)
        {
            string target = address.Groups["address"].Value;
            bool isMail = address.Groups["mail"].Success;
            Add(PieceKind.Text, new TextRun(target) { Link = isMail ? "mailto:" + target : target });
            position += address.Length;
            return true;
        }
        Match tag = TagPattern().Match(text, position);
        if (!tag.Success)
        {
            return false;
        }
        // The only way to write a new line inside a table is with this tag.
        bool isLineBreak = LineBreakTagPattern().IsMatch(tag.Value);
        if (isLineBreak)
        {
            Add(PieceKind.LineBreak, new TextRun(MarkdownReader.LineBreak));
        }
        else
        {
            Add(PieceKind.Fixed, new TextRun(tag.Value));
        }
        position += tag.Length;
        return true;
    }

    /// <summary>An address without brackets, such as https://example.com or www.example.com.</summary>
    private bool ReadAddress()
    {
        // The text of a link does not get links of its own.
        if (openBrackets.Exists(bracket => bracket.CanBeLink))
        {
            return false;
        }
        if (MarkdownAddresses.FindWebAddress(text, position) is not { } address)
        {
            return false;
        }
        // The start of the address, such as "https", was already read as normal text.
        plainText.Length -= position - address.Start;
        string visibleText = text[address.Start..address.End];
        Add(PieceKind.Text, new TextRun(visibleText) { Link = address.NeedsScheme ? "http://" + visibleText : visibleText });
        position = address.End;
        return true;
    }

    // MARK: Bold, italic and crossed out

    private bool ReadMarks()
    {
        char sign = text[position];
        int count = CountSame(position);
        int end = position + count;
        char before = position == 0 ? ' ' : text[position - 1];
        char after = end == text.Length ? ' ' : text[end];
        bool isBeforeText = IsNextToText(after, before);
        bool isAfterText = IsNextToText(before, after);
        bool canOpen = isBeforeText;
        bool canClose = isAfterText;
        if (sign == '_')
        {
            // The "_" in a name such as some_long_name is a part of the name.
            canOpen = isBeforeText && (!isAfterText || IsPunctuation(before));
            canClose = isAfterText && (!isBeforeText || IsPunctuation(after));
        }

        Add(PieceKind.Text, new TextRun(text[position..end]));
        bool isTooLong = sign == '~' && count > 2;
        if ((canOpen || canClose) && !isTooLong)
        {
            openMarks.Add(new Marks(pieces.Count - 1, sign, count, canOpen, canClose));
        }
        position = end;
        return true;
    }

    /// <summary>True when the marks touch text on one side. `other` is the character on their other side.</summary>
    private static bool IsNextToText(char character, char other)
    {
        if (char.IsWhiteSpace(character))
        {
            return false;
        }
        return !IsPunctuation(character) || char.IsWhiteSpace(other) || IsPunctuation(other);
    }

    private static bool IsPunctuation(char character)
    {
        return char.IsPunctuation(character) || MarkdownLinks.IsAsciiPunctuation(character);
    }

    /// <summary>Finds which marks belong together, from this mark on. The ones left over stay normal text.</summary>
    private void ApplyMarks(int firstMark)
    {
        int closerIndex = firstMark;
        while (closerIndex < openMarks.Count)
        {
            Marks closer = openMarks[closerIndex];
            int openerIndex = closer.CanClose ? FindOpener(closerIndex, firstMark) : -1;
            if (openerIndex < 0)
            {
                if (closer.CanOpen)
                {
                    closerIndex += 1;
                }
                else
                {
                    openMarks.RemoveAt(closerIndex);
                }
                continue;
            }

            Marks opener = openMarks[openerIndex];
            // Marks in between did not find a partner, and now it is too late for them.
            openMarks.RemoveRange(openerIndex + 1, closerIndex - openerIndex - 1);
            closerIndex = openerIndex + 1;
            if (closer.Sign == '~')
            {
                if (opener.Count == closer.Count)
                {
                    ChangePieces(opener.PieceIndex, closer.PieceIndex, run => run with { IsStruckThrough = true });
                    Use(opener, opener.Count);
                    Use(closer, closer.Count);
                }
                openMarks.RemoveRange(openerIndex, 2);
                closerIndex = openerIndex;
                continue;
            }

            bool isBold = opener.Count >= 2 && closer.Count >= 2;
            ChangePieces(
                opener.PieceIndex, closer.PieceIndex,
                run => isBold ? run with { IsBold = true } : run with { IsItalic = true });
            int usedCount = isBold ? 2 : 1;
            Use(opener, usedCount);
            Use(closer, usedCount);
            if (closer.Count == 0)
            {
                openMarks.RemoveAt(closerIndex);
            }
            if (opener.Count == 0)
            {
                openMarks.RemoveAt(openerIndex);
                closerIndex -= 1;
            }
        }
        openMarks.RemoveRange(firstMark, openMarks.Count - firstMark);
    }

    private int FindOpener(int closerIndex, int firstMark)
    {
        Marks closer = openMarks[closerIndex];
        for (int i = closerIndex - 1; i >= firstMark; i--)
        {
            Marks opener = openMarks[i];
            if (opener.Sign != closer.Sign || !opener.CanOpen)
            {
                continue;
            }
            // In "*a**b*", the marks in the middle belong to neither side.
            bool isUnclear = (closer.CanOpen || opener.CanClose)
                && closer.FullCount % 3 != 0 && (opener.FullCount + closer.FullCount) % 3 == 0;
            if (!isUnclear)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Marks that did their work are not shown.</summary>
    private void Use(Marks marks, int count)
    {
        marks.Count -= count;
        Piece piece = pieces[marks.PieceIndex];
        piece.Run = piece.Run with { Text = new string(marks.Sign, marks.Count) };
    }

    // MARK: Links and pictures

    private bool ReadOpeningBracket()
    {
        bool isPicture = text[position] == '!';
        if (isPicture && (position + 1 >= text.Length || text[position + 1] != '['))
        {
            return false;
        }
        string sign = isPicture ? "![" : "[";
        Add(PieceKind.Text, new TextRun(sign));
        position += sign.Length;
        openBrackets.Add(new OpenBracket(pieces.Count - 1, position, openMarks.Count, isPicture));
        return true;
    }

    private bool ReadClosingBracket()
    {
        if (openBrackets.Count == 0)
        {
            return false;
        }
        OpenBracket opener = openBrackets[^1];
        openBrackets.RemoveAt(openBrackets.Count - 1);
        if (!opener.CanBeLink || FindTarget(opener) is not { } target)
        {
            return false;
        }

        FinishPlainText();
        ApplyMarks(opener.MarkCount);
        pieces[opener.PieceIndex].Run = new TextRun("");
        if (opener.IsPicture)
        {
            // Only the description of a picture is shown, without any look of its own.
            ChangePieces(opener.PieceIndex, pieces.Count, run => new TextRun(run.Text));
        }
        else
        {
            // While an agent is still writing, the address can be empty.
            string? link = target.Address.Length > 0 ? target.Address : null;
            ChangePieces(opener.PieceIndex, pieces.Count, run => run with { Link = link });
            foreach (OpenBracket bracket in openBrackets)
            {
                bracket.CanBeLink = bracket.CanBeLink && bracket.IsPicture;
            }
        }
        position = target.End;
        return true;
    }

    /// <summary>
    /// What comes after the "]": an address as in [text](address), or the name of one as in [text][name].
    /// Null when the brackets are just brackets.
    /// </summary>
    private MarkdownLinks.Destination? FindTarget(OpenBracket opener)
    {
        int afterBracket = position + 1;
        if (afterBracket < text.Length && text[afterBracket] == '(' && ReadAddressInBrackets(afterBracket) is { } target)
        {
            return target;
        }
        string label = text[opener.TextStart..position];
        int end = afterBracket;
        int labelEnd = MarkdownLinks.FindLabelEnd(text, afterBracket);
        if (labelEnd >= 0)
        {
            string otherLabel = text[(afterBracket + 1)..(labelEnd - 1)];
            // With empty brackets, as in [name][], the text itself is the name.
            label = otherLabel.Length > 0 ? otherLabel : label;
            end = labelEnd;
        }
        bool isKnown = linkAddresses.TryGetValue(MarkdownLinks.NormalizeLabel(label), out string? address);
        return isKnown ? new MarkdownLinks.Destination(address!, end) : null;
    }

    private MarkdownLinks.Destination? ReadAddressInBrackets(int start)
    {
        int addressStart = MarkdownLinks.SkipSpaces(text, start + 1);
        if (MarkdownLinks.ReadDestination(text, addressStart) is not { } destination)
        {
            return null;
        }
        int end = MarkdownLinks.SkipSpaces(text, destination.End);
        if (end > destination.End && MarkdownLinks.FindTitleEnd(text, end) is { } titleEnd)
        {
            end = MarkdownLinks.SkipSpaces(text, titleEnd);
        }
        bool isComplete = end < text.Length && text[end] == ')';
        return isComplete ? new MarkdownLinks.Destination(destination.Address, end + 1) : null;
    }

    // MARK: Patterns. \G means that the match has to start at the current place.

    [GeneratedRegex(@"\G" + MarkdownLinks.NamedCharacter)]
    private static partial Regex NamedCharacterPattern();

    [GeneratedRegex(
        @"\G<(?:(?<address>[A-Za-z][A-Za-z0-9.+-]{1,31}:[^\s<>]*)|"
        + @"(?<address>(?<mail>[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)))>")]
    private static partial Regex BracketedAddressPattern();

    /// <summary>A tag, a comment, or one of the rarer things that a web page can have between brackets.</summary>
    [GeneratedRegex(
        @"\G(?:" + MarkdownLinks.OpeningTag + "|" + MarkdownLinks.ClosingTag
        + @"|<!-->|<!--->|<!--[\s\S]*?-->|<\?[\s\S]*?\?>|<![A-Za-z][^>]*>|<!\[CDATA\[[\s\S]*?\]\]>)")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^<[ /]*br[ /]*>$", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTagPattern();
}

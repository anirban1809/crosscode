using System.Globalization;
using System.Text.RegularExpressions;

namespace Crosscode.Core;

internal enum MarkdownNodeKind
{
    Document,
    Quote,
    List,
    ListItem,
    Paragraph,
    Heading,
    Code,
    Html,
    Table,
    Line
}

/// <summary>A part of a message. Lists and quotes have other parts inside them.</summary>
internal sealed class MarkdownNode(MarkdownNodeKind kind)
{
    /// <summary>A paragraph becomes a heading when a line of "===" follows it.</summary>
    public MarkdownNodeKind Kind { get; set; } = kind;
    /// <summary>Null for the document itself.</summary>
    public MarkdownNode? Parent { get; set; }
    public List<MarkdownNode> Children { get; } = [];
    public List<string> Lines { get; } = [];

    /// <summary>The number of a quote.</summary>
    public int Id { get; init; }
    public int HeadingLevel { get; set; }

    // Only for code.

    /// <summary>What comes after the opening marks, such as "swift". Empty when there is nothing.</summary>
    public string Language { get; init; } = "";
    /// <summary>The marks around the code, such as "```". Empty for code that is only moved to the right.</summary>
    public string Fence { get; init; } = "";
    /// <summary>How far the opening marks are from the left. The code starts there too.</summary>
    public int FenceIndent { get; init; }

    /// <summary>Only for HTML: the text that ends it. Null when an empty line does.</summary>
    public Regex? HtmlEnd { get; init; }

    /// <summary>Only for tables.</summary>
    public ValueList<MarkdownTableAlignment> Alignments { get; init; } = [];

    // Only for lists and their items.

    public bool IsNumbered { get; init; }
    /// <summary>The sign of a dot, or the one after a number. Another sign starts another list.</summary>
    public char ListSign { get; init; }
    public int Number { get; set; }
    /// <summary>Lines that start at least this far from the left belong to the item.</summary>
    public int ContentIndent { get; init; }
    /// <summary>True when a block of this item was shown. Only the first block gets the marker.</summary>
    public bool IsStarted { get; set; }
}

/// <summary>
/// The rest of a line that is being read. A tab moves to the next column that is a multiple of four,
/// so how wide it is depends on its place in the whole line.
/// </summary>
internal sealed class MarkdownLine(string text)
{
    private const int TabWidth = 4;
    private string text = text;
    private int position;
    private int column;

    public string Rest => text[position..];
    public string RestAfterIndent => text[(position + IndentCharacterCount)..];
    public bool IsBlank => position + IndentCharacterCount == text.Length;

    /// <summary>How wide the spaces and tabs at the start of the rest are.</summary>
    public int Indent
    {
        get
        {
            int currentColumn = column;
            for (int i = position; i < position + IndentCharacterCount; i++)
            {
                currentColumn += WidthAt(i, currentColumn);
            }
            return currentColumn - column;
        }
    }

    private int IndentCharacterCount
    {
        get
        {
            int end = position;
            while (end < text.Length && text[end] is ' ' or '\t')
            {
                end += 1;
            }
            return end - position;
        }
    }

    private int WidthAt(int place, int currentColumn)
    {
        return text[place] == '\t' ? TabWidth - currentColumn % TabWidth : 1;
    }

    /// <summary>Moves past characters that are not tabs.</summary>
    public void Skip(int characterCount)
    {
        position += characterCount;
        column += characterCount;
    }

    /// <summary>Moves past spaces and tabs, but not further than this width.</summary>
    public void SkipIndent(int width)
    {
        int endColumn = column + width;
        while (column < endColumn && position < text.Length && text[position] is ' ' or '\t')
        {
            int nextColumn = column + WidthAt(position, column);
            position += 1;
            if (nextColumn > endColumn)
            {
                // Only a part of the tab is used up. Spaces take the place of the rest.
                text = new string(' ', nextColumn - endColumn) + text[position..];
                position = 0;
                nextColumn = endColumn;
            }
            column = nextColumn;
        }
    }
}

/// <summary>
/// Finds the paragraphs, lists, tables and so on of a message, one line at a time. It follows the
/// rules of https://spec.commonmark.org, and those of GitHub for tables.
/// </summary>
internal sealed partial class MarkdownStructure
{
    /// <summary>A line that starts this far to the right is code.</summary>
    private const int CodeIndent = 4;
    /// <summary>Every open part takes work for each new line. Nobody writes more parts inside each other.</summary>
    private const int MaxDepth = 100;

    /// <summary>
    /// The parts that the next line can still belong to, from the outside in. The first one is the document.
    /// </summary>
    private readonly List<MarkdownNode> openNodes = [new MarkdownNode(MarkdownNodeKind.Document)];
    private int quoteCount;

    public MarkdownNode Document => openNodes[0];

    /// <summary>
    /// The addresses at the end of some messages, such as "[1]: https://example.com". The text can
    /// then link to them with [1].
    /// </summary>
    public Dictionary<string, string> LinkAddresses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Finish() => CloseAfter(1);

    public void AddLine(string text)
    {
        var line = new MarkdownLine(text);

        // First: which of the open parts does this line belong to?
        int matchedCount = 1;
        while (matchedCount < openNodes.Count)
        {
            MarkdownNode node = openNodes[matchedCount];
            if (IsEndOfCode(node, line))
            {
                CloseAfter(matchedCount);
                return;
            }
            if (!Continues(node, line))
            {
                break;
            }
            matchedCount += 1;
        }

        // Second: does it start new parts? There can be several, such as a list in a quote.
        while (StartNode(line, matchedCount) is { } newNode)
        {
            if (openNodes[^1] != newNode)
            {
                // A heading or a line across the page has no more text after it.
                return;
            }
            matchedCount = openNodes.Count;
            if (newNode.Kind is MarkdownNodeKind.Table || newNode.Fence.Length > 0)
            {
                // The line was only the start of a table or of code.
                return;
            }
        }

        // Third: what is left is text.
        AddText(line, matchedCount);
    }

    private void AddText(MarkdownLine line, int matchedCount)
    {
        MarkdownNode lastNode = openNodes[^1];
        bool isUnmatched = matchedCount < openNodes.Count;
        if (isUnmatched && lastNode.Kind == MarkdownNodeKind.Paragraph && !line.IsBlank)
        {
            // A paragraph in a quote goes on, also when the next line has no ">".
            lastNode.Lines.Add(line.RestAfterIndent);
            return;
        }

        CloseAfter(matchedCount);
        MarkdownNode node = openNodes[^1];
        switch (node.Kind)
        {
            case MarkdownNodeKind.Code:
                node.Lines.Add(line.Rest);
                break;
            case MarkdownNodeKind.Html:
                string html = line.Rest;
                node.Lines.Add(html);
                if (node.HtmlEnd is not null && node.HtmlEnd.IsMatch(html))
                {
                    CloseAfter(matchedCount - 1);
                }
                break;
            case MarkdownNodeKind.Paragraph or MarkdownNodeKind.Table:
                node.Lines.Add(line.RestAfterIndent);
                break;
            default:
                if (!line.IsBlank)
                {
                    Add(new MarkdownNode(MarkdownNodeKind.Paragraph), matchedCount).Lines.Add(line.RestAfterIndent);
                }
                break;
        }
    }

    // MARK: Open parts

    /// <summary>True when the line belongs to this part. Moves past what the part has at the start of each line.</summary>
    private static bool Continues(MarkdownNode node, MarkdownLine line)
    {
        switch (node.Kind)
        {
            case MarkdownNodeKind.List:
                return true;
            case MarkdownNodeKind.Quote:
                return SkipQuoteMark(line);
            case MarkdownNodeKind.ListItem:
                // An item can start with one empty line, but not with two.
                bool canSkipLine = line.IsBlank && node.Children.Count > 0;
                bool isInItem = canSkipLine || line.Indent >= node.ContentIndent;
                line.SkipIndent(isInItem ? node.ContentIndent : 0);
                return isInItem;
            case MarkdownNodeKind.Code when node.Fence.Length > 0:
                line.SkipIndent(node.FenceIndent);
                return true;
            case MarkdownNodeKind.Code:
                bool isCode = line.Indent >= CodeIndent || line.IsBlank;
                line.SkipIndent(CodeIndent);
                return isCode;
            case MarkdownNodeKind.Html:
                return node.HtmlEnd is not null || !line.IsBlank;
            default:
                return !line.IsBlank;
        }
    }

    private static bool SkipQuoteMark(MarkdownLine line)
    {
        if (line.Indent >= CodeIndent || !line.RestAfterIndent.StartsWith('>'))
        {
            return false;
        }
        line.SkipIndent(CodeIndent);
        line.Skip(1);
        line.SkipIndent(1);
        return true;
    }

    private static bool IsEndOfCode(MarkdownNode node, MarkdownLine line)
    {
        if (node.Fence.Length == 0 || line.Indent >= CodeIndent)
        {
            return false;
        }
        string text = line.RestAfterIndent.TrimEnd();
        return text.Length >= node.Fence.Length && text.Trim(node.Fence[0]).Length == 0;
    }

    /// <summary>Closes the parts that the line does not belong to, and opens a new one.</summary>
    private MarkdownNode Add(MarkdownNode node, int matchedCount)
    {
        CloseAfter(matchedCount);
        while (!CanContain(openNodes[^1], node))
        {
            CloseAfter(openNodes.Count - 1);
        }
        node.Parent = openNodes[^1];
        node.Parent.Children.Add(node);
        openNodes.Add(node);
        return node;
    }

    private static bool CanContain(MarkdownNode parent, MarkdownNode child)
    {
        if (parent.Kind == MarkdownNodeKind.List)
        {
            return child.Kind == MarkdownNodeKind.ListItem;
        }
        return parent.Kind is MarkdownNodeKind.Document or MarkdownNodeKind.Quote or MarkdownNodeKind.ListItem;
    }

    private void CloseAfter(int count)
    {
        while (openNodes.Count > count)
        {
            MarkdownNode node = openNodes[^1];
            openNodes.RemoveAt(openNodes.Count - 1);
            if (node.Kind == MarkdownNodeKind.Paragraph)
            {
                TakeLinkAddresses(node);
                if (node.Lines.Count == 0)
                {
                    node.Parent!.Children.Remove(node);
                }
            }
            bool isIndentedCode = node.Kind == MarkdownNodeKind.Code && node.Fence.Length == 0;
            while (isIndentedCode && string.IsNullOrWhiteSpace(node.Lines[^1]))
            {
                node.Lines.RemoveAt(node.Lines.Count - 1);
            }
        }
    }

    /// <summary>Lines such as "[1]: https://example.com" at the start of a paragraph are not text.</summary>
    private void TakeLinkAddresses(MarkdownNode paragraph)
    {
        if (paragraph.Lines.Count == 0 || !paragraph.Lines[0].StartsWith('['))
        {
            return;
        }
        string text = string.Join('\n', paragraph.Lines);
        while (MarkdownLinks.ReadDefinition(text) is { } definition)
        {
            // When there are two with the same name, the first one counts.
            LinkAddresses.TryAdd(definition.Label, definition.Address);
            text = text[definition.Length..];
        }
        paragraph.Lines.Clear();
        if (text.Length > 0)
        {
            paragraph.Lines.AddRange(text.Split('\n'));
        }
    }

    // MARK: New parts

    /// <summary>Null when the rest of the line does not start a new part.</summary>
    private MarkdownNode? StartNode(MarkdownLine line, int matchedCount)
    {
        MarkdownNode container = openNodes[matchedCount - 1];
        if (container.Kind is MarkdownNodeKind.Code or MarkdownNodeKind.Html || line.IsBlank)
        {
            return null;
        }
        if (line.Indent >= CodeIndent)
        {
            // Inside a paragraph, these are only spaces at the start of a line.
            if (openNodes[^1].Kind == MarkdownNodeKind.Paragraph)
            {
                return null;
            }
            line.SkipIndent(CodeIndent);
            return Add(new MarkdownNode(MarkdownNodeKind.Code), matchedCount);
        }

        string text = line.RestAfterIndent;
        bool canGoDeeper = matchedCount < MaxDepth;
        if (canGoDeeper && SkipQuoteMark(line))
        {
            quoteCount += 1;
            return Add(new MarkdownNode(MarkdownNodeKind.Quote) { Id = quoteCount }, matchedCount);
        }
        return StartHeading(text, matchedCount)
            ?? StartFencedCode(text, line.Indent, matchedCount)
            ?? StartHtml(text, matchedCount)
            ?? MakeUnderlinedHeading(text, matchedCount)
            ?? StartLine(text, matchedCount)
            ?? (canGoDeeper ? StartListItem(line, text, matchedCount) : null)
            ?? StartTable(text, matchedCount);
    }

    private MarkdownNode? StartHeading(string text, int matchedCount)
    {
        Match match = HeadingPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }
        MarkdownNode heading = Add(new MarkdownNode(MarkdownNodeKind.Heading), matchedCount);
        heading.HeadingLevel = match.Groups["marks"].Length;
        heading.Lines.Add(match.Groups["text"].Value);
        CloseAfter(openNodes.Count - 1);
        return heading;
    }

    private MarkdownNode? StartFencedCode(string text, int indent, int matchedCount)
    {
        Match match = FencePattern().Match(text);
        if (!match.Success)
        {
            return null;
        }
        var code = new MarkdownNode(MarkdownNodeKind.Code)
        {
            Fence = match.Groups["fence"].Value,
            FenceIndent = indent,
            Language = MarkdownLinks.WithoutEscapes(match.Groups["language"].Value.Trim())
        };
        return Add(code, matchedCount);
    }

    private MarkdownNode? StartHtml(string text, int matchedCount)
    {
        if (!text.StartsWith('<'))
        {
            return null;
        }
        foreach ((Regex start, Regex end) in HtmlWithOwnEnd)
        {
            if (start.IsMatch(text))
            {
                return Add(new MarkdownNode(MarkdownNodeKind.Html) { HtmlEnd = end }, matchedCount);
            }
        }
        bool isInParagraph = openNodes[^1].Kind == MarkdownNodeKind.Paragraph;
        bool isOnlyTag = !isInParagraph && HtmlTagOnlyPattern().IsMatch(text);
        if (isOnlyTag || HtmlBlockTagPattern().IsMatch(text))
        {
            return Add(new MarkdownNode(MarkdownNodeKind.Html), matchedCount);
        }
        return null;
    }

    /// <summary>A line of "===" or "---" under a paragraph makes it a heading.</summary>
    private MarkdownNode? MakeUnderlinedHeading(string text, int matchedCount)
    {
        MarkdownNode paragraph = openNodes[matchedCount - 1];
        if (paragraph.Kind != MarkdownNodeKind.Paragraph || !UnderlinePattern().IsMatch(text))
        {
            return null;
        }
        TakeLinkAddresses(paragraph);
        if (paragraph.Lines.Count == 0)
        {
            // It had only addresses, so there is no text for a heading.
            return null;
        }
        paragraph.Kind = MarkdownNodeKind.Heading;
        paragraph.HeadingLevel = text[0] == '=' ? 1 : 2;
        CloseAfter(matchedCount - 1);
        return paragraph;
    }

    private MarkdownNode? StartLine(string text, int matchedCount)
    {
        if (!LinePattern().IsMatch(text))
        {
            return null;
        }
        MarkdownNode line = Add(new MarkdownNode(MarkdownNodeKind.Line), matchedCount);
        CloseAfter(openNodes.Count - 1);
        return line;
    }

    private MarkdownNode? StartListItem(MarkdownLine line, string text, int matchedCount)
    {
        Match match = ListMarkerPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }
        string digits = match.Groups["number"].Value;
        bool isNumbered = digits.Length > 0;
        int number = isNumbered ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
        bool isInParagraph = openNodes[matchedCount - 1].Kind == MarkdownNodeKind.Paragraph;
        bool isEmpty = string.IsNullOrWhiteSpace(text[match.Length..]);
        // In the middle of a paragraph, "1986. What a year" is most likely just a sentence.
        if (isInParagraph && (isEmpty || (isNumbered && number != 1)))
        {
            return null;
        }

        int markerIndent = line.Indent;
        line.SkipIndent(markerIndent);
        line.Skip(match.Length);
        int spacesAfterMarker = line.Indent;
        if (isEmpty || spacesAfterMarker > CodeIndent)
        {
            // With this much space, the item starts with code. One space belongs to the marker.
            spacesAfterMarker = 1;
        }
        line.SkipIndent(spacesAfterMarker);

        char sign = text[match.Length - 1];
        CloseAfter(matchedCount);
        if (openNodes[^1].Kind == MarkdownNodeKind.Paragraph)
        {
            CloseAfter(openNodes.Count - 1);
        }
        MarkdownNode? list = openNodes[^1].Kind == MarkdownNodeKind.List ? openNodes[^1] : null;
        if (list is null || list.IsNumbered != isNumbered || list.ListSign != sign)
        {
            list = new MarkdownNode(MarkdownNodeKind.List) { IsNumbered = isNumbered, ListSign = sign, Number = number };
            Add(list, openNodes.Count);
        }
        var item = new MarkdownNode(MarkdownNodeKind.ListItem)
        {
            IsNumbered = isNumbered,
            // Only the first number of a list counts. The others follow from it.
            Number = list.Number + list.Children.Count,
            ContentIndent = markerIndent + match.Length + spacesAfterMarker
        };
        return Add(item, openNodes.Count);
    }

    // MARK: Tables

    /// <summary>The names of the columns are the last line of a paragraph. Below it is a line such as |---|:-:|.</summary>
    private MarkdownNode? StartTable(string text, int matchedCount)
    {
        MarkdownNode paragraph = openNodes[matchedCount - 1];
        bool isBelowText = paragraph.Kind == MarkdownNodeKind.Paragraph && paragraph.Lines.Count > 0;
        if (!isBelowText || !TableLinePattern().IsMatch(text))
        {
            return null;
        }
        List<string> columns = SplitCells(text);
        string header = paragraph.Lines[^1];
        if (SplitCells(header).Count != columns.Count)
        {
            return null;
        }

        paragraph.Lines.RemoveAt(paragraph.Lines.Count - 1);
        CloseAfter(matchedCount - 1);
        var table = new MarkdownNode(MarkdownNodeKind.Table) { Alignments = ReadAlignments(columns) };
        table.Lines.Add(header);
        return Add(table, openNodes.Count);
    }

    private static ValueList<MarkdownTableAlignment> ReadAlignments(List<string> columns)
    {
        List<MarkdownTableAlignment> alignments = [];
        foreach (string column in columns)
        {
            if (!column.EndsWith(':'))
            {
                alignments.Add(MarkdownTableAlignment.Left);
            }
            else
            {
                alignments.Add(column.StartsWith(':') ? MarkdownTableAlignment.Center : MarkdownTableAlignment.Right);
            }
        }
        return alignments.ToValueList();
    }

    /// <summary>Splits a row of a table. The sign "\|" is a normal character in a cell.</summary>
    internal static List<string> SplitCells(string row)
    {
        string text = row.Trim();
        List<string> cells = [];
        var cell = new System.Text.StringBuilder();
        // The row can start with a sign, but does not have to.
        int position = text.StartsWith('|') ? 1 : 0;
        while (position < text.Length)
        {
            char character = text[position];
            position += 1;
            if (character == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                continue;
            }
            bool isEscape = character == '\\' && position < text.Length;
            if (!isEscape)
            {
                cell.Append(character);
                continue;
            }
            char escapedCharacter = text[position];
            position += 1;
            // Other escapes stay, because they are read together with the rest of the cell.
            cell.Append(escapedCharacter == '|' ? "|" : $"\\{escapedCharacter}");
        }
        string lastCell = cell.ToString().Trim();
        if (lastCell.Length > 0)
        {
            cells.Add(lastCell);
        }
        return cells;
    }

    // MARK: Patterns

    /// <summary>Example: "## Next steps". There can be more "#" signs at the end.</summary>
    [GeneratedRegex(@"^(?<marks>#{1,6})(?:[ \t]+(?<text>.*?))??(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex HeadingPattern();

    /// <summary>With `, the language can't have another ` in it. That would be code inside a line.</summary>
    [GeneratedRegex(@"^(?:(?<fence>`{3,})(?<language>[^`]*)|(?<fence>~{3,})(?<language>.*))$")]
    private static partial Regex FencePattern();

    [GeneratedRegex(@"^(?:=+|-+)[ \t]*$")]
    private static partial Regex UnderlinePattern();

    /// <summary>At least three of the same signs, with any spaces between them.</summary>
    [GeneratedRegex(@"^(?:(?:\*[ \t]*){3,}|(?:_[ \t]*){3,}|(?:-[ \t]*){3,})$")]
    private static partial Regex LinePattern();

    [GeneratedRegex(@"^(?:[-+*]|(?<number>[0-9]{1,9})[.)])(?=[ \t]|$)")]
    private static partial Regex ListMarkerPattern();

    [GeneratedRegex(@"^\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex TableLinePattern();

    /// <summary>HTML that goes on until its own end, also across empty lines.</summary>
    private static readonly (Regex Start, Regex End)[] HtmlWithOwnEnd = [
        (ScriptStart(), ScriptEnd()),
        (new Regex("^<!--"), new Regex("-->")),
        (new Regex(@"^<\?"), new Regex(@"\?>")),
        (new Regex("^<![A-Za-z]"), new Regex(">")),
        (new Regex(@"^<!\[CDATA\["), new Regex(@"\]\]>"))
    ];

    [GeneratedRegex(@"^<(?:script|pre|style|textarea)(?:\s|>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStart();

    [GeneratedRegex("</(?:script|pre|style|textarea)>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptEnd();

    /// <summary>Tags that are always a part of their own on a page.</summary>
    [GeneratedRegex(
        @"^</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|"
        + @"dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|"
        + @"legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|section|source|summary|table|"
        + @"tbody|td|tfoot|th|thead|title|tr|track|ul)(?:\s|/?>|$)",
        RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockTagPattern();

    /// <summary>Any other tag, when nothing else is on its line.</summary>
    [GeneratedRegex("^(?:" + MarkdownLinks.OpeningTag + "|" + MarkdownLinks.ClosingTag + @")\s*$")]
    private static partial Regex HtmlTagOnlyPattern();
}

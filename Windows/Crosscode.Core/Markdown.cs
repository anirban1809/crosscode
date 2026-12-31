namespace Crosscode.Core;

/// <summary>What kind of part of a message a block is.</summary>
public abstract record MarkdownBlockKind
{
    private MarkdownBlockKind()
    {
    }

    public sealed record Paragraph : MarkdownBlockKind;
    /// <summary>Level 1 is the largest heading, and level 6 the smallest.</summary>
    public sealed record Heading(int Level) : MarkdownBlockKind;
    public sealed record Code(string Language) : MarkdownBlockKind;
    public sealed record Table(MarkdownTable Content) : MarkdownBlockKind;
    /// <summary>A line across the page, written as "---".</summary>
    public sealed record Line : MarkdownBlockKind;
}

/// <summary>One part of a message, such as a paragraph, a heading or a table.</summary>
public sealed record MarkdownBlock(MarkdownBlockKind Kind, AttributedString Text)
{
    /// <summary>Still says which characters are bold, a link and so on. Empty for tables and lines.</summary>
    public AttributedString Text { get; init; } = Text;

    /// <summary>0 outside lists, 1 in a list, 2 in a list inside a list, and so on.</summary>
    public int ListDepth { get; init; }

    /// <summary>Such as "2." or a dot. Only the first block of a list item has one. Null for all others.</summary>
    public string? ListMarker { get; init; }

    /// <summary>The quotes around this block, from the outside in. Blocks in the same quote share a number.</summary>
    public ValueList<int> QuoteIds { get; init; } = [];
}

public enum MarkdownTableAlignment
{
    Left,
    Center,
    Right
}

/// <summary>
/// There is one alignment for each column. The first row has the names of the columns.
/// Every row has a cell for each column.
/// </summary>
public sealed record MarkdownTable(
    ValueList<MarkdownTableAlignment> Alignments, ValueList<ValueList<AttributedString>> Rows);

/// <summary>
/// Splits a message into blocks. MarkdownStructure finds the parts of the message, and
/// MarkdownTextReader finds what is bold, a link and so on inside each of them.
/// </summary>
public static class MarkdownReader
{
    /// <summary>Starts a new line without starting a new paragraph.</summary>
    public const string LineBreak = "\u2028";
    private const string Dot = "\u2022";
    private const string EmptyCheckbox = "\u2610";
    private const string CheckedCheckbox = "\u2611";

    public static ValueList<MarkdownBlock> BlocksIn(string text)
    {
        var structure = new MarkdownStructure();
        string plainText = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (plainText.EndsWith('\n'))
        {
            // The last line ends here. There is not one more after it.
            plainText = plainText[..^1];
        }
        foreach (string line in plainText.Split('\n'))
        {
            structure.AddLine(line);
        }
        structure.Finish();

        List<MarkdownBlock> blocks = [];
        AddBlocks(structure.Document, new Place(), new MarkdownTextReader(structure.LinkAddresses), blocks);
        return blocks.ToValueList();
    }

    /// <summary>Which lists and quotes a block is in.</summary>
    private sealed record Place
    {
        public int ListDepth { get; init; }
        public ValueList<int> QuoteIds { get; init; } = [];
        /// <summary>The list item right around the block. Null outside lists.</summary>
        public MarkdownNode? ListItem { get; init; }
    }

    private static void AddBlocks(
        MarkdownNode parent, Place place, MarkdownTextReader textReader, List<MarkdownBlock> blocks)
    {
        foreach (MarkdownNode node in parent.Children)
        {
            switch (node.Kind)
            {
                case MarkdownNodeKind.List:
                    AddBlocks(node, place, textReader, blocks);
                    break;
                case MarkdownNodeKind.ListItem:
                    AddBlocks(
                        node, place with { ListDepth = place.ListDepth + 1, ListItem = node }, textReader, blocks);
                    break;
                case MarkdownNodeKind.Quote:
                    AddBlocks(
                        node, place with { QuoteIds = place.QuoteIds.Adding(node.Id) }, textReader, blocks);
                    break;
                default:
                    if (MakeBlock(node, textReader) is { } block)
                    {
                        blocks.Add(PutInPlace(block, place));
                    }
                    break;
            }
        }
    }

    /// <summary>Null when there is nothing to show, such as for a heading without text.</summary>
    private static MarkdownBlock? MakeBlock(MarkdownNode node, MarkdownTextReader textReader)
    {
        switch (node.Kind)
        {
            case MarkdownNodeKind.Line:
                return new MarkdownBlock(new MarkdownBlockKind.Line(), AttributedString.Empty);
            case MarkdownNodeKind.Code when node.Lines.Count == 0:
                return null;
            case MarkdownNodeKind.Code:
                AttributedString code = PlainText(string.Join('\n', node.Lines));
                return new MarkdownBlock(new MarkdownBlockKind.Code(node.Language), code);
            case MarkdownNodeKind.Html:
                // Text such as <div> is shown as it is, because there is no web page to put it in.
                string html = string.Join('\n', node.Lines) + "\n";
                return new MarkdownBlock(new MarkdownBlockKind.Paragraph(), PlainText(html));
            case MarkdownNodeKind.Table:
                MarkdownTable table = MakeTable(node, textReader);
                return new MarkdownBlock(new MarkdownBlockKind.Table(table), AttributedString.Empty);
            default:
                AttributedString text = textReader.Read(string.Join('\n', node.Lines));
                MarkdownBlockKind kind = node.Kind == MarkdownNodeKind.Heading
                    ? new MarkdownBlockKind.Heading(node.HeadingLevel)
                    : new MarkdownBlockKind.Paragraph();
                return text.Runs.IsEmpty ? null : new MarkdownBlock(kind, text);
        }
    }

    private static AttributedString PlainText(string text)
    {
        return text.Length == 0 ? AttributedString.Empty : new AttributedString([new TextRun(text)]);
    }

    private static MarkdownTable MakeTable(MarkdownNode node, MarkdownTextReader textReader)
    {
        List<ValueList<AttributedString>> rows = [];
        foreach (string line in node.Lines)
        {
            List<string> cells = MarkdownStructure.SplitCells(line);
            List<AttributedString> row = [];
            for (int i = 0; i < node.Alignments.Count; i++)
            {
                // A row can have fewer cells than the first one. Cells after the last column are left out.
                row.Add(i < cells.Count ? textReader.Read(cells[i]) : AttributedString.Empty);
            }
            rows.Add(row.ToValueList());
        }
        return new MarkdownTable(node.Alignments, rows.ToValueList());
    }

    // MARK: Lists and quotes

    private static MarkdownBlock PutInPlace(MarkdownBlock block, Place place)
    {
        MarkdownBlock placedBlock = block with { ListDepth = place.ListDepth, QuoteIds = place.QuoteIds };
        for (MarkdownNode? node = place.ListItem; node is not null; node = node.Parent)
        {
            bool isNewItem = node.Kind == MarkdownNodeKind.ListItem && !node.IsStarted;
            if (!isNewItem)
            {
                continue;
            }
            // The items around this one have started now too, so their marker does not come later.
            node.IsStarted = true;
            if (node == place.ListItem)
            {
                placedBlock = placedBlock with { ListMarker = node.IsNumbered ? $"{node.Number}." : Dot };
            }
        }
        return ReadCheckbox(placedBlock);
    }

    /// <summary>Shows "[ ] Write tests" as a list item with a checkbox.</summary>
    private static MarkdownBlock ReadCheckbox(MarkdownBlock block)
    {
        if (block.ListMarker != Dot || block.Kind is not MarkdownBlockKind.Paragraph)
        {
            return block;
        }
        TextRun firstRun = block.Text.Runs[0];
        const int checkboxLength = 4;
        string? checkbox = firstRun.Text.First(checkboxLength) switch
        {
            "[ ] " => EmptyCheckbox,
            "[x] " or "[X] " => CheckedCheckbox,
            _ => null
        };
        if (checkbox is null)
        {
            return block;
        }
        ValueList<TextRun> otherRuns = block.Text.Runs.RemovingAt(0);
        string rest = firstRun.Text[checkboxLength..];
        ValueList<TextRun> runs = rest.Length == 0 ? otherRuns : otherRuns.Inserting(0, firstRun with { Text = rest });
        return block with { ListMarker = checkbox, Text = new AttributedString(runs) };
    }
}

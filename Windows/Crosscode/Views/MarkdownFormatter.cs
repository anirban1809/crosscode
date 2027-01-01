using System.Text;

namespace Crosscode;

/// <summary>
/// Turns a message into parts with fonts, colors and spacing. MarkdownLayout puts them on screen.
/// All parts together are one long text, so the user can select across paragraphs, lists, tables and code.
///
/// It remembers the parts it made. While an agent is writing, only the blocks that changed are made again.
/// </summary>
public sealed class MarkdownFormatter
{
    /// <summary>Between a line of code and the text next to it. It never starts a new line by itself.</summary>
    private const string NoBreakSpace = "\u00A0";
    private const double DotWidth = 22;
    /// <summary>Leaves room for numbers with two digits.</summary>
    private const double NumberWidth = 30;

    private readonly double textSize;
    /// <summary>The files that the message can link to. Null when it should not link to any.</summary>
    private readonly FileNames? fileNames;
    private List<FormattedBlock> formattedBlocks = [];
    private Dictionary<CodeLine, ColoredLine> coloredLines = [];
    /// <summary>The lines of code in the newest version of the message. Older ones are forgotten.</summary>
    private Dictionary<CodeLine, ColoredLine> newColoredLines = [];

    /// <summary>
    /// A part, and everything that it depends on. The indents say how far the text starts from the left,
    /// outside lists and then for each level of the current list.
    /// </summary>
    private sealed record FormattedBlock(
        MarkdownBlock Block, MarkdownBlock? Previous, ValueList<double> IndentsBefore,
        MarkdownPart Part, ValueList<double> IndentsAfter);

    private sealed record CodeLine(string Text, string FileName, bool StartsInComment);
    private sealed record ColoredLine(ValueList<TextPiece> Pieces, bool EndsInComment);

    public MarkdownFormatter(double textSize, FileNames? fileNames)
    {
        this.textSize = textSize;
        this.fileNames = fileNames;
    }

    /// <summary>For a message that is only formatted once.</summary>
    public static FormattedMarkdown Format(string text, double textSize, FileNames? fileNames = null)
    {
        return new MarkdownFormatter(textSize, fileNames).Update(text);
    }

    /// <summary>Formats the newest version of the message.</summary>
    public FormattedMarkdown Update(string text)
    {
        ValueList<MarkdownBlock> blocks = MarkdownReader.BlocksIn(text);
        List<FormattedBlock> newBlocks = [];
        newColoredLines = [];
        ValueList<double> indents = [0];
        for (int i = 0; i < blocks.Count; i++)
        {
            MarkdownBlock? previous = i > 0 ? blocks[i - 1] : null;
            FormattedBlock? earlier = i < formattedBlocks.Count ? formattedBlocks[i] : null;
            bool isSame = earlier is not null && earlier.Block == blocks[i]
                && earlier.Previous == previous && earlier.IndentsBefore == indents;
            FormattedBlock formatted = isSame ? earlier! : FormatBlock(blocks[i], previous, indents);
            newBlocks.Add(formatted);
            indents = formatted.IndentsAfter;
        }
        formattedBlocks = newBlocks;
        coloredLines = newColoredLines;
        return new FormattedMarkdown(newBlocks.Select(block => block.Part).ToValueList());
    }

    private FormattedBlock FormatBlock(MarkdownBlock block, MarkdownBlock? previous, ValueList<double> indents)
    {
        ValueList<double> newIndents = indents;
        MarkdownPart part;
        switch (block.Kind)
        {
            case MarkdownBlockKind.Heading heading:
                (part, newIndents) = MakeText(block, HeadingLook(heading.Level), indents);
                break;
            case MarkdownBlockKind.Code code:
                part = MakeCode(block.Text.PlainText, code.Language);
                break;
            case MarkdownBlockKind.Table table:
                part = MakeTable(table.Content);
                break;
            case MarkdownBlockKind.Line:
                var invisible = new MarkdownParagraph([MakeInvisibleCharacter(NormalLook, copiedAs: "---")]);
                part = new MarkdownPart.Line(invisible);
                break;
            default:
                (part, newIndents) = MakeText(block, NormalLook, indents);
                break;
        }
        int indentIndex = Math.Min(block.ListDepth, newIndents.Count - 1);
        MarkdownPart placedPart = part with
        {
            SpaceAbove = SpaceAbove(block, previous),
            Indent = newIndents[indentIndex],
            QuoteIds = block.QuoteIds,
            CopiedBefore = previous is not null && IsSameList(previous, block) ? "\n" : "\n\n"
        };
        return new FormattedBlock(block, previous, indents, placedPart, newIndents);
    }

    /// <summary>The lines of a list stay close together. Everything else gets more room.</summary>
    private static double SpaceAbove(MarkdownBlock block, MarkdownBlock? previous)
    {
        if (previous is null)
        {
            return 0;
        }
        if (block.Kind is MarkdownBlockKind.Heading)
        {
            return 24;
        }
        return IsSameList(previous, block) ? 9 : 16;
    }

    private static bool IsSameList(MarkdownBlock first, MarkdownBlock second)
    {
        return first.ListDepth > 0 && second.ListDepth > 0;
    }

    // MARK: Paragraphs

    private TextLook NormalLook => new(textSize);

    private TextLook HeadingLook(int level)
    {
        double extraSize = level switch
        {
            1 => 6,
            2 => 3.5,
            3 => 1.5,
            _ => 0
        };
        return new TextLook(textSize + extraSize) { Weight = FontWeights.SemiBold };
    }

    private (MarkdownPart Part, ValueList<double> Indents) MakeText(
        MarkdownBlock block, TextLook look, ValueList<double> indents)
    {
        ValueList<MarkdownParagraph> lines = SplitLines(MakePieces(block.Text, look));
        var part = new MarkdownPart.Text(lines, look.Size);
        if (block.ListMarker is not { } marker)
        {
            return (part, indents);
        }

        bool isNumber = marker.EndsWith('.');
        double standardWidth = isNumber ? NumberWidth : DotWidth;
        double neededWidth = Math.Ceiling(TextLooks.WidthOf(marker, look)) + MarkdownPart.SpaceAfterMarker;
        // A list inside a list starts where the text of the outer one starts.
        ValueList<double> outerIndents = indents.Take(block.ListDepth).ToValueList();
        double listStart = outerIndents[outerIndents.Count - 1];
        ValueList<double> newIndents = outerIndents.Adding(listStart + Math.Max(standardWidth, neededWidth));

        string indentation = new(' ', 2 * (block.ListDepth - 1));
        var piece = new TextPiece(marker, look with { Color = Theme.Soft })
        {
            CopiedText = indentation + TypedMarker(marker) + " "
        };
        return (part with { Marker = new MarkdownParagraph([piece]) }, newIndents);
    }

    /// <summary>Copied text uses the characters that people type.</summary>
    private static string TypedMarker(string marker) => marker switch
    {
        "\u2022" => "-",
        "\u2610" => "- [ ]",
        "\u2611" => "- [x]",
        _ => marker
    };

    /// <summary>Bold, italics, links and `code` inside a line.</summary>
    private List<TextPiece> MakePieces(AttributedString text, TextLook look)
    {
        List<TextPiece> pieces = [];
        foreach (TextRun run in text.Runs)
        {
            TextLook runLook = LookOf(run, look);
            if (!run.IsCode)
            {
                pieces.AddRange(MakeLinks(run, runLook));
                continue;
            }
            // Room for the background, which is a bit wider than the code.
            if (pieces.Count > 0)
            {
                pieces.Add(MakeSpaceBesideCode());
            }
            pieces.AddRange(MakeLinks(run, runLook));
            pieces.Add(MakeSpaceBesideCode());
        }
        return pieces;
    }

    private static TextLook LookOf(TextRun run, TextLook look)
    {
        if (run.IsCode)
        {
            const double smallerBy = 1.5;
            return new TextLook(look.Size - smallerBy)
            {
                UsesCodeFont = true, IsInlineCode = true, IsStruckThrough = run.IsStruckThrough
            };
        }
        return look with
        {
            Weight = run.IsBold ? FontWeights.SemiBold : look.Weight,
            IsItalic = run.IsItalic,
            IsStruckThrough = run.IsStruckThrough
        };
    }

    private static TextPiece MakeSpaceBesideCode()
    {
        // The space of the normal font of Windows is this much of the text size.
        const double spaceShare = 0.274;
        var look = new TextLook(MarkdownLayout.SpaceBesideCode / spaceShare);
        return new TextPiece(NoBreakSpace, look) { CopiedText = "" };
    }

    /// <summary>The text of a run, with its links and the names of files in it.</summary>
    private List<TextPiece> MakeLinks(TextRun run, TextLook look)
    {
        TextLook linkLook = look with { Color = Theme.Link };
        if (run.Link is { } address)
        {
            // Links that the agent made itself can go to a website or to a file.
            FileLink? linkedFile = fileNames?.LinkForAddress(address);
            string? website = linkedFile is null ? address : null;
            // Only links that leave the app are underlined. Names of files look the same everywhere in a chat.
            linkLook = linkLook with { IsUnderlined = website is not null };
            return [new TextPiece(run.Text, linkLook) { FileLink = linkedFile, Address = website }];
        }
        if (fileNames is null)
        {
            return [new TextPiece(run.Text, look)];
        }
        // Code is often just the name of a file, which may have spaces in it.
        if (run.IsCode && fileNames.LinkFor(run.Text) is { } file)
        {
            return [new TextPiece(run.Text, linkLook) { FileLink = file }];
        }

        List<TextPiece> pieces = [];
        int end = 0;
        foreach (FileNamesMatch match in fileNames.LinksIn(run.Text))
        {
            if (match.Range.Start > end)
            {
                pieces.Add(new TextPiece(run.Text[end..match.Range.Start], look));
            }
            pieces.Add(new TextPiece(run.Text[match.Range.Start..match.Range.End], linkLook) { FileLink = match.Link });
            end = match.Range.End;
        }
        if (end < run.Text.Length)
        {
            pieces.Add(new TextPiece(run.Text[end..], look));
        }
        return pieces;
    }

    /// <summary>Starts a new paragraph at each line break in the text.</summary>
    private static ValueList<MarkdownParagraph> SplitLines(List<TextPiece> pieces, string? lastEnding = null)
    {
        List<MarkdownParagraph> paragraphs = [];
        List<TextPiece> current = [];
        foreach (TextPiece piece in pieces)
        {
            string[] lines = piece.Text.Replace(MarkdownReader.LineBreak, "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    paragraphs.Add(new MarkdownParagraph(current.ToValueList(), "\n"));
                    current = [];
                }
                if (lines[i].Length > 0)
                {
                    current.Add(piece with { Text = lines[i] });
                }
            }
        }
        // A block of HTML ends with a line break. There is nothing after it to show.
        bool endsWithEmptyLine = current.Count == 0 && paragraphs.Count > 0;
        if (endsWithEmptyLine)
        {
            paragraphs[^1] = paragraphs[^1] with { Ending = lastEnding };
        }
        else
        {
            paragraphs.Add(new MarkdownParagraph(current.ToValueList(), lastEnding));
        }
        return paragraphs.ToValueList();
    }

    // MARK: Code

    private MarkdownPart.Code MakeCode(string code, string language)
    {
        const double smallerBy = 2;
        var look = new TextLook(textSize - smallerBy) { UsesCodeFont = true };
        string fileName = "." + FileEnding(language);
        string[] codeLines = code.Split('\n');
        List<MarkdownParagraph> lines = [];
        bool isInComment = false;
        for (int i = 0; i < codeLines.Length; i++)
        {
            ValueList<TextPiece> pieces = codeLines[i].Length == 0 ? [] : [new TextPiece(codeLines[i], look)];
            if (language.Length > 0)
            {
                ColoredLine colored = ColorLine(new CodeLine(codeLines[i], fileName, isInComment), look);
                pieces = colored.Pieces;
                isInComment = colored.EndsInComment;
            }
            bool isLast = i == codeLines.Length - 1;
            lines.Add(new MarkdownParagraph(pieces, isLast ? null : "\n"));
        }
        return new MarkdownPart.Code(lines.ToValueList(), look.Size);
    }

    private ColoredLine ColorLine(CodeLine line, TextLook look)
    {
        if (newColoredLines.TryGetValue(line, out ColoredLine? known) || coloredLines.TryGetValue(line, out known))
        {
            newColoredLines[line] = known;
            return known;
        }
        bool isInComment = line.StartsInComment;
        List<TextPiece> pieces = [];
        foreach (var part in SyntaxColorer.Pieces(line.Text, line.FileName, ref isInComment))
        {
            // Fewer and longer pieces are faster to draw.
            if (pieces.Count > 0 && pieces[^1].Look.Color == part.Color)
            {
                pieces[^1] = pieces[^1] with { Text = pieces[^1].Text + part.Text };
            }
            else
            {
                pieces.Add(new TextPiece(part.Text, look with { Color = part.Color }));
            }
        }
        var colored = new ColoredLine(pieces.ToValueList(), isInComment);
        newColoredLines[line] = colored;
        return colored;
    }

    /// <summary>Agents write the full name of some languages, but the colors depend on how a file name ends.</summary>
    private static string FileEnding(string language) => language.ToLowerInvariant() switch
    {
        "python" => "py",
        "ruby" => "rb",
        "bash" or "shell" or "zsh" or "console" => "sh",
        var other => other
    };

    // MARK: Tables

    private MarkdownPart.Table MakeTable(MarkdownTable table)
    {
        List<ValueList<TableCell>> rows = [];
        for (int rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            ValueList<AttributedString> row = table.Rows[rowIndex];
            var look = new TextLook(CellTextSize)
            {
                Weight = rowIndex == 0 ? FontWeights.SemiBold : FontWeights.Normal
            };
            bool isLastRow = rowIndex == table.Rows.Count - 1;
            List<TableCell> cells = [];
            for (int columnIndex = 0; columnIndex < row.Count; columnIndex++)
            {
                bool isLastColumn = columnIndex == row.Count - 1;
                string? ending = isLastColumn ? "\n" : "\t";
                if (isLastColumn && isLastRow)
                {
                    ending = null;
                }
                cells.Add(MakeCell(row[columnIndex], look, ending));
            }
            rows.Add(cells.ToValueList());
        }
        return new MarkdownPart.Table(table.Alignments, rows.ToValueList(), CellTextSize);
    }

    private double CellTextSize => textSize - 0.5;

    private TableCell MakeCell(AttributedString text, TextLook look, string? ending)
    {
        List<TextPiece> pieces = MakePieces(text, look);
        if (pieces.Count == 0)
        {
            pieces.Add(MakeInvisibleCharacter(look, copiedAs: ""));
        }
        return new TableCell(SplitLines(pieces, ending));
    }

    /// <summary>Empty cells and lines need at least one character, so that they can be selected.</summary>
    private static TextPiece MakeInvisibleCharacter(TextLook look, string copiedAs)
    {
        return new TextPiece("\u200B", look) { CopiedText = copiedAs };
    }
}

/// <summary>How characters look. A record, so that equal looks can share one font.</summary>
public sealed record TextLook(double Size)
{
    public bool UsesCodeFont { get; init; }
    public FontWeight Weight { get; init; } = FontWeights.Normal;
    public bool IsItalic { get; init; }
    public ThemeColor Color { get; init; } = Theme.Ink;
    public bool IsStruckThrough { get; init; }
    public bool IsUnderlined { get; init; }
    /// <summary>Marks `code` inside a line, which gets a rounded background.</summary>
    public bool IsInlineCode { get; init; }
}

/// <summary>Characters next to each other that look the same and do the same.</summary>
public sealed record TextPiece(string Text, TextLook Look)
{
    /// <summary>
    /// What to copy instead of the characters on screen, such as "- " for the dot of a list.
    /// Null means the characters themselves.
    /// </summary>
    public string? CopiedText { get; init; }
    /// <summary>The website that a click on the text opens. Null when it is not a link to one.</summary>
    public string? Address { get; init; }
    /// <summary>The file that a click on the text opens.</summary>
    public FileLink? FileLink { get; init; }

    public bool IsLink => Address is not null || FileLink is not null;

    /// <summary>Tells where a link goes before the user clicks it.</summary>
    public string LinkTip => FileLink is null ? Address ?? "" : string.Join("\n", FileLink.Paths);
}

/// <summary>Text without a line break in it. It can still take several lines on screen.</summary>
/// <param name="Ending">
/// What to copy for the line break after it. Null when nothing comes after it in the same part,
/// or when the next text is on the same line.
/// </param>
public sealed record MarkdownParagraph(ValueList<TextPiece> Pieces, string? Ending = null)
{
    public int Length { get; } = Pieces.Sum(piece => piece.Text.Length);
}

public sealed record TableCell(ValueList<MarkdownParagraph> Lines);

/// <summary>One block of a message, with everything that is needed to draw it.</summary>
public abstract record MarkdownPart
{
    public const double SpaceAfterMarker = 8;

    public double SpaceAbove { get; init; }
    /// <summary>How far the block starts from the left.</summary>
    public double Indent { get; init; }
    /// <summary>The quotes around the block, from the outside in. Blocks in the same quote share one bar.</summary>
    public ValueList<int> QuoteIds { get; init; } = [];
    /// <summary>What to copy for the empty space above it. The first part of a message has none.</summary>
    public string CopiedBefore { get; init; } = "";

    private MarkdownPart()
    {
    }

    /// <summary>All text of the part, in the order in which it is read and copied.</summary>
    public abstract IEnumerable<MarkdownParagraph> Paragraphs { get; }

    /// <param name="TextSize">Decides how high the lines are.</param>
    public sealed record Text(ValueList<MarkdownParagraph> Lines, double TextSize) : MarkdownPart
    {
        /// <summary>The dot or number in front of a list item. Null for all other text.</summary>
        public MarkdownParagraph? Marker { get; init; }

        public override IEnumerable<MarkdownParagraph> Paragraphs => Marker is null ? Lines : Lines.Prepend(Marker);
    }

    public sealed record Code(ValueList<MarkdownParagraph> Lines, double TextSize) : MarkdownPart
    {
        public override IEnumerable<MarkdownParagraph> Paragraphs => Lines;
    }

    public sealed record Table(
        ValueList<MarkdownTableAlignment> Alignments, ValueList<ValueList<TableCell>> Rows, double TextSize) : MarkdownPart
    {
        public override IEnumerable<MarkdownParagraph> Paragraphs =>
            Rows.SelectMany(row => row).SelectMany(cell => cell.Lines);
    }

    /// <summary>A line across the page.</summary>
    public sealed record Line(MarkdownParagraph Invisible) : MarkdownPart
    {
        public override IEnumerable<MarkdownParagraph> Paragraphs => [Invisible];
    }
}

/// <summary>A whole message as one text. Places in it count all characters on screen, and one for each line break.</summary>
public sealed class FormattedMarkdown
{
    private sealed record PlacedPiece(int Start, TextPiece Piece);

    private readonly Lazy<List<PlacedPiece>> pieces;
    private readonly Lazy<string> text;

    public ValueList<MarkdownPart> Parts { get; }
    public int Length { get; }

    public FormattedMarkdown(ValueList<MarkdownPart> parts)
    {
        Parts = parts;
        Length = Math.Max(parts.Count - 1, 0);
        foreach (MarkdownPart part in parts)
        {
            foreach (MarkdownParagraph paragraph in part.Paragraphs)
            {
                Length += paragraph.Length + (paragraph.Ending is null ? 0 : 1);
            }
        }
        // Most messages are never selected or clicked, so this waits until someone asks.
        pieces = new Lazy<List<PlacedPiece>>(PlacePieces);
        text = new Lazy<string>(JoinPieces);
    }

    /// <summary>The characters that are on screen.</summary>
    public string Text => text.Value;

    private List<PlacedPiece> PlacePieces()
    {
        List<PlacedPiece> placedPieces = [];
        int start = 0;
        void Add(TextPiece piece)
        {
            placedPieces.Add(new PlacedPiece(start, piece));
            start += piece.Text.Length;
        }
        void AddLineBreak(string copiedAs) => Add(new TextPiece("\n", new TextLook(1)) { CopiedText = copiedAs });

        for (int i = 0; i < Parts.Count; i++)
        {
            if (i > 0)
            {
                AddLineBreak(Parts[i].CopiedBefore);
            }
            foreach (MarkdownParagraph paragraph in Parts[i].Paragraphs)
            {
                foreach (TextPiece piece in paragraph.Pieces)
                {
                    Add(piece);
                }
                if (paragraph.Ending is { } ending)
                {
                    AddLineBreak(ending);
                }
            }
        }
        return placedPieces;
    }

    private string JoinPieces()
    {
        var result = new StringBuilder();
        foreach (PlacedPiece placed in pieces.Value)
        {
            result.Append(placed.Piece.Text);
        }
        return result.ToString();
    }

    /// <summary>The text of a selection, the way people would type it.</summary>
    public string CopiedTextOf(TextSpan span)
    {
        var result = new StringBuilder();
        foreach (PlacedPiece placed in pieces.Value)
        {
            int start = Math.Max(span.Start, placed.Start);
            int end = Math.Min(span.End, placed.Start + placed.Piece.Text.Length);
            if (start >= end)
            {
                continue;
            }
            string selectedText = placed.Piece.Text[(start - placed.Start)..(end - placed.Start)];
            result.Append(placed.Piece.CopiedText ?? selectedText);
        }
        return result.ToString();
    }

    /// <summary>The link at this place, and all of its characters. Null when there is no link.</summary>
    public (TextPiece Piece, TextSpan Span)? LinkAt(int character)
    {
        foreach (PlacedPiece placed in pieces.Value)
        {
            int end = placed.Start + placed.Piece.Text.Length;
            if (character >= placed.Start && character < end)
            {
                var span = new TextSpan(placed.Start, placed.Piece.Text.Length);
                return placed.Piece.IsLink ? (placed.Piece, span) : null;
            }
        }
        return null;
    }

    /// <summary>True for a character that only makes room, and that the keyboard should skip.</summary>
    public bool IsOnlySpace(int character)
    {
        foreach (PlacedPiece placed in pieces.Value)
        {
            if (character >= placed.Start && character < placed.Start + placed.Piece.Text.Length)
            {
                return placed.Piece.CopiedText?.Length == 0;
            }
        }
        return false;
    }

    /// <summary>The word around a character. Spaces next to each other count as a word, and other signs stand alone.</summary>
    public TextSpan WordAt(int character)
    {
        if (Text.Length == 0)
        {
            return new TextSpan(0, 0);
        }
        int position = Math.Clamp(character, 0, Text.Length - 1);
        if (!IsPartOfWord(position) && !IsSpace(position))
        {
            return new TextSpan(position, 1);
        }
        bool isWord = IsPartOfWord(position);
        bool IsSameKind(int other) => isWord ? IsPartOfWord(other) : IsSpace(other);
        int start = position;
        while (start > 0 && IsSameKind(start - 1))
        {
            start -= 1;
        }
        int end = position + 1;
        while (end < Text.Length && IsSameKind(end))
        {
            end += 1;
        }
        return new TextSpan(start, end - start);
    }

    private bool IsSpace(int position) => char.IsWhiteSpace(Text[position]) && Text[position] != '\n';

    private bool IsPartOfWord(int position)
    {
        char character = Text[position];
        // Half of a character that takes two places, such as an emoji.
        if (char.IsLetterOrDigit(character) || character == '_' || char.IsSurrogate(character))
        {
            return true;
        }
        // The sign in "don't" is a part of the word.
        bool isApostrophe = character is '\'' or '\u2019';
        bool isInside = position > 0 && position + 1 < Text.Length;
        return isApostrophe && isInside && char.IsLetter(Text[position - 1]) && char.IsLetter(Text[position + 1]);
    }

    /// <summary>All text until the line breaks around a character.</summary>
    public TextSpan LineAt(int character)
    {
        int position = Math.Clamp(character, 0, Text.Length);
        int start = position == 0 ? 0 : Text.LastIndexOf('\n', position - 1) + 1;
        int newline = Text.IndexOf('\n', position);
        int end = newline < 0 ? Text.Length : newline;
        return new TextSpan(start, end - start);
    }
}

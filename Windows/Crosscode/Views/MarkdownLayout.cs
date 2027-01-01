namespace Crosscode;

/// <summary>
/// Decides where each line of a message goes, and draws the text and everything behind it:
/// the boxes of code, the bars of quotes and the lines of tables.
///
/// A new version of the message only makes the lines again that are different.
/// </summary>
internal sealed class MarkdownLayout
{
    /// <summary>How much wider the background is than the code, on each side.</summary>
    public const double SpaceBesideCode = 3;
    private const double LineSpacing = 5;
    private const double CodeLineSpacing = 4;
    private const double CodeMarginAbove = 12;
    private const double CodeMarginBeside = Layout.CardMargin;
    private const double QuoteIndent = 16;
    private const double QuoteBarWidth = 3;
    private const double CellSpaceAbove = 8;
    private const double CellSpaceBelow = 8;
    private const double CellSpaceBefore = 4;
    private const double CellSpaceAfter = 20;
    private const double RuleHeight = 1;
    /// <summary>Longer words, such as web addresses, may be broken.</summary>
    private const double LongestUnbrokenWord = 160;

    private sealed record BackgroundShape(Rect Area, double CornerRadius, ThemeColor Fill, ThemeColor? Border = null);
    private sealed record QuoteBar(double Left, double Top)
    {
        public double Bottom { get; set; } = Top;
    }

    /// <summary>What was made for one part, to use again in the next version of the message.</summary>
    private sealed class PlacedPart
    {
        public List<WrappedParagraph> Paragraphs { get; } = [];
        /// <summary>Only for tables. The widths belong to the text of each cell.</summary>
        public Dictionary<MarkdownParagraph, (double Full, double LongestWord)> CellWidths { get; } = [];
    }

    /// <summary>Room for the background of `code` at the start of a line.</summary>
    private readonly double sideSpace;
    private double width = -1;
    private List<PlacedPart> placedParts = [];
    private readonly List<BackgroundShape> shapes = [];
    /// <summary>The pieces of `code`, with the line that each of them is in.</summary>
    private readonly List<(MarkdownLine Line, TextSpan Span)> inlineCode = [];
    private readonly HashSet<WrappedParagraph> usedParagraphs = [];

    // Where the next part goes.
    private double top;
    private int nextCharacter;

    public MarkdownLayout(double sideSpace)
    {
        this.sideSpace = sideSpace;
    }

    /// <summary>Lies behind the text and the selection.</summary>
    public DrawingVisual Background { get; } = new();
    public ContainerVisual Text { get; } = new();

    public FormattedMarkdown? Message { get; private set; }
    public List<MarkdownLine> Lines { get; } = [];
    public double Height { get; private set; }
    /// <summary>What the text needs without starting more new lines.</summary>
    public double NeededWidth { get; private set; }

    /// <summary>Makes all lines again the next time, for example because the colors have changed.</summary>
    public void ForgetLines()
    {
        foreach (WrappedParagraph paragraph in placedParts.SelectMany(part => part.Paragraphs))
        {
            Remove(paragraph);
        }
        placedParts = [];
        Lines.Clear();
        Message = null;
    }

    /// <summary>False when nothing had to change.</summary>
    public bool Update(FormattedMarkdown message, double newWidth)
    {
        if (ReferenceEquals(Message, message) && width == newWidth)
        {
            return false;
        }
        List<PlacedPart> earlierParts = placedParts;
        Message = message;
        width = newWidth;
        placedParts = [];
        shapes.Clear();
        inlineCode.Clear();
        usedParagraphs.Clear();
        Lines.Clear();
        top = 0;
        nextCharacter = 0;
        NeededWidth = 0;

        Dictionary<int, QuoteBar> bars = [];
        for (int i = 0; i < message.Parts.Count; i++)
        {
            MarkdownPart part = message.Parts[i];
            PlacedPart earlier = i < earlierParts.Count ? earlierParts[i] : new PlacedPart();
            var placed = new PlacedPart();
            placedParts.Add(placed);
            // The line break between two parts is a character too.
            nextCharacter += i > 0 ? 1 : 0;
            top += part.SpaceAbove;
            List<QuoteBar> quotes = StartQuotes(part, bars);

            bool isLast = i == message.Parts.Count - 1;
            Place(part, earlier, placed, isLast);
            if (!isLast && Lines.Count > 0)
            {
                Lines[^1].AddBreakAfter();
            }
            foreach (QuoteBar bar in quotes)
            {
                bar.Bottom = top;
            }
        }
        foreach (QuoteBar bar in bars.Values)
        {
            var area = new Rect(bar.Left, bar.Top, QuoteBarWidth, bar.Bottom - bar.Top);
            shapes.Add(new BackgroundShape(area, QuoteBarWidth / 2, Theme.Border));
        }
        Height = top;

        foreach (WrappedParagraph paragraph in earlierParts.SelectMany(part => part.Paragraphs))
        {
            if (!usedParagraphs.Contains(paragraph))
            {
                Remove(paragraph);
            }
        }
        return true;
    }

    /// <summary>A quote starts below the empty space above its first part.</summary>
    private List<QuoteBar> StartQuotes(MarkdownPart part, Dictionary<int, QuoteBar> bars)
    {
        List<QuoteBar> quotes = [];
        double left = sideSpace;
        foreach (int quoteId in part.QuoteIds)
        {
            if (!bars.TryGetValue(quoteId, out QuoteBar? bar))
            {
                bar = new QuoteBar(left, top);
                bars[quoteId] = bar;
            }
            quotes.Add(bar);
            left += QuoteIndent;
        }
        return quotes;
    }

    private void Place(MarkdownPart part, PlacedPart earlier, PlacedPart placed, bool isLast)
    {
        double left = sideSpace + part.QuoteIds.Count * QuoteIndent;
        double right = width - sideSpace;
        switch (part)
        {
            case MarkdownPart.Text text:
                PlaceText(text, earlier, placed, left, right, isLast);
                break;
            case MarkdownPart.Code code:
                PlaceCode(code, earlier, placed, left + code.Indent, right, isLast);
                break;
            case MarkdownPart.Table table:
                PlaceTable(table, earlier, placed, left + table.Indent, right);
                break;
            case MarkdownPart.Line line:
                // One point for its invisible text, and then the line itself.
                var area = new Rect(left, top + 1, Math.Max(right - left, 0), RuleHeight);
                shapes.Add(new BackgroundShape(area, 0, Theme.Line));
                top += 1 + RuleHeight;
                nextCharacter += line.Invisible.Length;
                NeededWidth = width;
                break;
        }
    }

    // MARK: Text and code

    private void PlaceText(
        MarkdownPart.Text part, PlacedPart earlier, PlacedPart placed, double left, double right, bool isLast)
    {
        var height = new LineHeight(part.TextSize, LineSpacing);
        double textLeft = left + part.Indent;
        if (part.Marker is { } marker)
        {
            WrappedParagraph wrapped = Wrap(marker, part.TextSize, width, earlier, placed);
            // Markers line up on their right side.
            double markerLeft = textLeft - MarkdownPart.SpaceAfterMarker - wrapped.TextWidth;
            var clickArea = new Rect(0, top, textLeft, height.WithSpace);
            PlaceLines(wrapped, marker, markerLeft, top, height, clickArea);
        }
        foreach (MarkdownParagraph paragraph in part.Lines)
        {
            WrappedParagraph wrapped = Wrap(paragraph, part.TextSize, right - textLeft, earlier, placed);
            var clickArea = new Rect(textLeft, top, Math.Max(right - textLeft, 1), height.WithSpace);
            top = PlaceLines(wrapped, paragraph, textLeft, top, height, clickArea);
            NeededWidth = Math.Max(NeededWidth, WithSideSpace(textLeft + wrapped.TextWidth));
        }
        if (isLast)
        {
            RemoveLastSpace(height);
        }
    }

    private void PlaceCode(
        MarkdownPart.Code part, PlacedPart earlier, PlacedPart placed, double left, double right, bool isLast)
    {
        var height = new LineHeight(part.TextSize, CodeLineSpacing);
        double boxTop = top;
        double textLeft = left + CodeMarginBeside;
        double textWidth = Math.Max(right - CodeMarginBeside - textLeft, 1);
        top += CodeMarginAbove;
        foreach (MarkdownParagraph line in part.Lines)
        {
            WrappedParagraph wrapped = Wrap(line, part.TextSize, textWidth, earlier, placed);
            var clickArea = new Rect(left, top, Math.Max(right - left, 1), height.WithSpace);
            top = PlaceLines(wrapped, line, textLeft, top, height, clickArea);
        }
        if (isLast)
        {
            RemoveLastSpace(height);
        }
        top += CodeMarginAbove;
        // Also for a short message, because the box is as wide as the page.
        NeededWidth = width;

        var box = new Rect(left, boxTop, Math.Max(right - left, 1), top - boxTop);
        shapes.Add(new BackgroundShape(box, Layout.CardCorner, Theme.CodeBlock, Theme.Line));
    }

    private void RemoveLastSpace(LineHeight height)
    {
        Lines[^1].RemoveSpaceBelow(height.SpaceBelow);
        top -= height.SpaceBelow;
    }

    /// <summary>One extra point, because rounding could otherwise push the last word to a new line.</summary>
    private double WithSideSpace(double textRight) => Math.Ceiling(textRight) + 1 + sideSpace;

    /// <summary>Splits a paragraph into lines, or takes the lines from the version of the message before this one.</summary>
    private WrappedParagraph Wrap(
        MarkdownParagraph paragraph, double textSize, double textWidth, PlacedPart earlier, PlacedPart placed)
    {
        int index = placed.Paragraphs.Count;
        WrappedParagraph? wrapped = index < earlier.Paragraphs.Count ? earlier.Paragraphs[index] : null;
        if (wrapped is null || !wrapped.Fits(paragraph, textSize, textWidth))
        {
            wrapped = new WrappedParagraph(paragraph, textSize, textWidth);
            foreach (MarkdownLine line in wrapped.Lines)
            {
                Text.Children.Add(line.Visual);
            }
        }
        usedParagraphs.Add(wrapped);
        placed.Paragraphs.Add(wrapped);
        return wrapped;
    }

    private void Remove(WrappedParagraph paragraph)
    {
        foreach (MarkdownLine line in paragraph.Lines)
        {
            Text.Children.Remove(line.Visual);
            line.Dispose();
        }
    }

    /// <summary>Gives back the place below the last line. The click area is that of the first line.</summary>
    private double PlaceLines(
        WrappedParagraph wrapped, MarkdownParagraph paragraph, double left, double firstTop, LineHeight height,
        Rect clickArea)
    {
        int paragraphStart = nextCharacter;
        double lineTop = firstTop;
        for (int i = 0; i < wrapped.Lines.Count; i++)
        {
            MarkdownLine line = wrapped.Lines[i];
            bool endsWithBreak = i == wrapped.Lines.Count - 1 && paragraph.Ending is not null;
            line.Place(nextCharacter, endsWithBreak, left, lineTop, height, clickArea);
            Lines.Add(line);
            nextCharacter += line.Length;
            lineTop += height.WithSpace;
            clickArea.Offset(0, height.WithSpace);
        }
        FindInlineCode(paragraph, paragraphStart, wrapped.Lines);
        nextCharacter = paragraphStart + paragraph.Length + (paragraph.Ending is null ? 0 : 1);
        return lineTop;
    }

    /// <summary>Code can continue on the next line. Each line gets its own background.</summary>
    private void FindInlineCode(MarkdownParagraph paragraph, int paragraphStart, List<MarkdownLine> lines)
    {
        int pieceStart = paragraphStart;
        TextSpan? code = null;
        void Finish()
        {
            foreach (MarkdownLine line in lines)
            {
                if (code is not null && code.Start < line.End && code.End > line.Start)
                {
                    inlineCode.Add((line, code));
                }
            }
            code = null;
        }
        foreach (TextPiece piece in paragraph.Pieces)
        {
            if (piece.Look.IsInlineCode)
            {
                // The name of a file inside code is a piece of its own, but it shares the background.
                int start = code?.Start ?? pieceStart;
                code = new TextSpan(start, pieceStart + piece.Text.Length - start);
            }
            else
            {
                Finish();
            }
            pieceStart += piece.Text.Length;
        }
        Finish();
    }

    // MARK: Tables

    private void PlaceTable(MarkdownPart.Table part, PlacedPart earlier, PlacedPart placed, double left, double right)
    {
        var height = new LineHeight(part.TextSize, LineSpacing);
        double[] columnWidths = ColumnWidths(part, earlier, placed, right - left);
        double tableWidth = columnWidths.Sum();
        for (int rowIndex = 0; rowIndex < part.Rows.Count; rowIndex++)
        {
            double rowTop = top;
            double rowHeight = height.WithoutSpace;
            double cellLeft = left;
            for (int column = 0; column < part.Rows[rowIndex].Count; column++)
            {
                double textWidth = Math.Max(columnWidths[column] - CellSpaceBefore - CellSpaceAfter, 1);
                double textTop = rowTop + CellSpaceAbove;
                foreach (MarkdownParagraph paragraph in part.Rows[rowIndex][column].Lines)
                {
                    WrappedParagraph wrapped = Wrap(paragraph, part.TextSize, textWidth, earlier, placed);
                    double textLeft = cellLeft + CellSpaceBefore;
                    var clickArea = new Rect(cellLeft, textTop, columnWidths[column], height.WithSpace);
                    textTop = PlaceLines(wrapped, paragraph, textLeft, textTop, height, clickArea);
                    AlignLines(wrapped, part.Alignments[column], textWidth, height);
                }
                rowHeight = Math.Max(rowHeight, textTop - height.SpaceBelow - rowTop - CellSpaceAbove);
                cellLeft += columnWidths[column];
            }
            top = rowTop + CellSpaceAbove + rowHeight + CellSpaceBelow;
            shapes.Add(new BackgroundShape(
                new Rect(left, top, tableWidth, RuleHeight), 0, rowIndex == 0 ? Theme.Border : Theme.Line));
            top += RuleHeight;
        }
        NeededWidth = Math.Max(NeededWidth, WithSideSpace(left + tableWidth));
    }

    private static void AlignLines(
        WrappedParagraph wrapped, MarkdownTableAlignment alignment, double textWidth, LineHeight height)
    {
        if (alignment == MarkdownTableAlignment.Left)
        {
            return;
        }
        foreach (MarkdownLine line in wrapped.Lines)
        {
            double emptyWidth = Math.Max(textWidth - line.TextWidth, 0);
            double shift = alignment == MarkdownTableAlignment.Right ? emptyWidth : emptyWidth / 2;
            line.Place(line.Start, line.EndsWithBreak, line.Left + shift, line.Top, height, line.ClickArea);
        }
    }

    /// <summary>
    /// Gives each column the width that its text needs. When the table is too wide, each column gives
    /// up a part of what it has above its smallest width.
    /// </summary>
    private static double[] ColumnWidths(
        MarkdownPart.Table part, PlacedPart earlier, PlacedPart placed, double availableWidth)
    {
        var fullWidths = new double[part.Alignments.Count];
        var smallestWidths = new double[part.Alignments.Count];
        const double spaceAround = CellSpaceBefore + CellSpaceAfter;
        foreach (ValueList<TableCell> row in part.Rows)
        {
            for (int column = 0; column < row.Count; column++)
            {
                foreach (MarkdownParagraph paragraph in row[column].Lines)
                {
                    if (!earlier.CellWidths.TryGetValue(paragraph, out (double Full, double LongestWord) widths))
                    {
                        widths = WrappedParagraph.Measure(paragraph, part.TextSize);
                    }
                    placed.CellWidths[paragraph] = widths;
                    // One extra point, because rounding could otherwise push the last word to a new line.
                    double full = Math.Ceiling(widths.Full) + 1 + spaceAround;
                    double smallest = Math.Ceiling(Math.Min(widths.LongestWord, LongestUnbrokenWord)) + 1 + spaceAround;
                    fullWidths[column] = Math.Max(fullWidths[column], full);
                    smallestWidths[column] = Math.Max(smallestWidths[column], Math.Min(smallest, full));
                }
            }
        }

        double fullWidth = fullWidths.Sum();
        double smallestWidth = smallestWidths.Sum();
        if (fullWidth <= availableWidth)
        {
            return fullWidths;
        }
        var result = new double[fullWidths.Length];
        bool isTooNarrow = smallestWidth >= availableWidth;
        double share = isTooNarrow ? 0 : (availableWidth - smallestWidth) / (fullWidth - smallestWidth);
        double shrinking = isTooNarrow ? Math.Max(availableWidth, 1) / smallestWidth : 1;
        for (int column = 0; column < result.Length; column++)
        {
            double extraWidth = (fullWidths[column] - smallestWidths[column]) * share;
            result[column] = (smallestWidths[column] + extraWidth) * shrinking;
        }
        return result;
    }

    // MARK: Drawing

    /// <summary>Draws the text that is visible so far. Null means that all of it is.</summary>
    public void Draw(ValueList<TextRevealPart>? visibleParts)
    {
        int visibleEnd = visibleParts is null ? int.MaxValue : visibleParts[visibleParts.Count - 1].Characters.End;
        foreach (MarkdownLine line in Lines)
        {
            line.Draw(visibleParts);
        }

        using DrawingContext drawing = Background.RenderOpen();
        foreach (BackgroundShape shape in shapes)
        {
            Draw(shape, drawing);
        }
        foreach ((MarkdownLine line, TextSpan span) in inlineCode)
        {
            int end = Math.Min(span.End, visibleEnd);
            if (end > span.Start)
            {
                DrawInlineCode(line, new TextSpan(span.Start, end - span.Start), drawing);
            }
        }
    }

    private static void DrawInlineCode(MarkdownLine line, TextSpan span, DrawingContext drawing)
    {
        // How far the code font reaches above and below the line that the letters stand on, and a bit more.
        double heightAbove = line.Baseline + 0.5;
        double heightBelow = line.Baseline * 0.36;
        const double cornerRadius = 5;
        foreach (Rect area in line.AreasOf(span))
        {
            double top = line.Top + line.Baseline - heightAbove;
            var background = new Rect(
                area.X - SpaceBesideCode, top, area.Width + 2 * SpaceBesideCode, heightAbove + heightBelow);
            Draw(new BackgroundShape(background, cornerRadius, Theme.Bubble), drawing);
        }
    }

    private static void Draw(BackgroundShape shape, DrawingContext drawing)
    {
        Rect area = shape.Area;
        // Keeps thin lines sharp on screens where one point is not a whole number of pixels.
        var guidelines = new GuidelineSet([area.Left, area.Right], [area.Top, area.Bottom]);
        drawing.PushGuidelineSet(guidelines);
        Pen? border = null;
        if (shape.Border is not null)
        {
            border = new Pen(Theme.Brush(shape.Border), 1);
            // A border is drawn half inside and half outside its shape.
            area.Inflate(-0.5, -0.5);
        }
        drawing.DrawRoundedRectangle(Theme.Brush(shape.Fill), border, area, shape.CornerRadius, shape.CornerRadius);
        drawing.Pop();
    }

    /// <summary>The height of the lines that are visible so far. There is always room for the first line.</summary>
    public double HeightUpTo(int visibleLength)
    {
        if (Message is null || visibleLength >= Message.Length)
        {
            return Height;
        }
        double height = 0;
        foreach (MarkdownLine line in Lines)
        {
            if (line.Start < Math.Max(visibleLength, 1))
            {
                height = Math.Max(height, line.Bottom);
            }
        }
        return Math.Min(height, Height);
    }

    // MARK: Finding places

    /// <summary>The line at a point, or else the closest one. Null when there is no text at all.</summary>
    public MarkdownLine? LineAt(Point point)
    {
        MarkdownLine? closest = null;
        double closestVertical = double.PositiveInfinity;
        double closestHorizontal = double.PositiveInfinity;
        foreach (MarkdownLine line in Lines)
        {
            double vertical = Distance(point.Y, line.ClickArea.Top, line.ClickArea.Bottom);
            double horizontal = Distance(point.X, line.ClickArea.Left, line.ClickArea.Right);
            bool isCloser = vertical < closestVertical || (vertical == closestVertical && horizontal < closestHorizontal);
            if (isCloser)
            {
                closest = line;
                closestVertical = vertical;
                closestHorizontal = horizontal;
            }
        }
        return closest;
    }

    private static double Distance(double position, double start, double end)
    {
        if (position < start)
        {
            return start - position;
        }
        return Math.Max(position - end, 0);
    }

    /// <summary>The place between two characters that a click at this point means.</summary>
    public int PlaceAt(Point point)
    {
        if (point.Y < 0)
        {
            return 0;
        }
        if (point.Y > Height)
        {
            return Message?.Length ?? 0;
        }
        return LineAt(point)?.PlaceAt(point.X) ?? 0;
    }

    public int CharacterAt(Point point) => LineAt(point)?.CharacterAt(point.X) ?? 0;

    /// <summary>The line that a place is in. A place between two lines counts for the second one.</summary>
    public MarkdownLine? LineWith(int place)
    {
        MarkdownLine? result = null;
        foreach (MarkdownLine line in Lines)
        {
            if (place >= line.Start && place <= line.End)
            {
                result = line;
            }
        }
        return result;
    }

    /// <summary>The place straight above or below another one, for the arrow keys.</summary>
    public int PlaceNextTo(int place, bool isBelow)
    {
        if (LineWith(place) is not { } current)
        {
            return place;
        }
        double x = current.DistanceTo(place);
        MarkdownLine? closest = null;
        double closestVertical = double.PositiveInfinity;
        double closestHorizontal = double.PositiveInfinity;
        foreach (MarkdownLine line in Lines)
        {
            double vertical = isBelow ? line.Top - current.Bottom : current.Top - line.Bottom;
            // Line heights are not whole numbers for every text size.
            const double tolerance = 0.5;
            if (vertical < -tolerance)
            {
                continue;
            }
            double horizontal = Distance(x, line.ClickArea.Left, line.ClickArea.Right);
            if (vertical < closestVertical || (vertical == closestVertical && horizontal < closestHorizontal))
            {
                closest = line;
                closestVertical = vertical;
                closestHorizontal = horizontal;
            }
        }
        if (closest is null)
        {
            return isBelow ? Message?.Length ?? 0 : 0;
        }
        return closest.PlaceAt(x);
    }

    /// <summary>What to color for a selection.</summary>
    public Geometry SelectionShape(TextSpan selection)
    {
        // Shows that the line break is selected too.
        const double lineBreakWidth = 5;
        var shape = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (MarkdownLine line in Lines)
        {
            foreach (Rect area in line.AreasOf(selection))
            {
                shape.Children.Add(new RectangleGeometry(area));
            }
            bool hasLineBreak = line.EndsWithBreak && selection.Start <= line.End && selection.End > line.End;
            if (hasLineBreak)
            {
                double textEnd = line.DistanceTo(line.End);
                shape.Children.Add(new RectangleGeometry(new Rect(textEnd, line.Top, lineBreakWidth, line.Height)));
            }
        }
        return shape;
    }

    /// <summary>The selected part of the first or last line of a selection. Null when nothing of it is on screen.</summary>
    public Rect? SelectedEdge(TextSpan selection, bool isFirst)
    {
        Rect? result = null;
        foreach (MarkdownLine line in Lines)
        {
            Rect area = Rect.Empty;
            foreach (Rect part in line.AreasOf(selection))
            {
                area.Union(part);
            }
            if (area.IsEmpty)
            {
                continue;
            }
            if (isFirst)
            {
                return area;
            }
            result = area;
        }
        return result;
    }
}

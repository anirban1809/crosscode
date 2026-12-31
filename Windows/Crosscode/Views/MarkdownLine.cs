using System.Windows.Media.TextFormatting;

namespace Crosscode;

/// <summary>One line of a message on screen. It has a drawing of its own, so that other lines can stay as they are.</summary>
internal sealed class MarkdownLine
{
    private enum DrawnPart
    {
        Nothing,
        Some,
        All
    }

    private readonly TextLine text;
    /// <summary>Where the line starts in its own paragraph. WPF counts from there.</summary>
    private readonly int startInParagraph;
    private DrawnPart drawnPart = DrawnPart.Nothing;

    public MarkdownLine(TextLine text, int startInParagraph, int length)
    {
        this.text = text;
        this.startInParagraph = startInParagraph;
        Length = length;
    }

    public DrawingVisual Visual { get; } = new();
    public int Length { get; }
    /// <summary>Without the space at its end.</summary>
    public double TextWidth => text.Width;

    // The layout decides these.

    /// <summary>Where the line starts in the whole message.</summary>
    public int Start { get; private set; }
    /// <summary>The first place after the characters of the line.</summary>
    public int End => Start + Length;
    /// <summary>True when the character after the line is a line break.</summary>
    public bool EndsWithBreak { get; private set; }
    public double Left { get; private set; }
    public double Top { get; private set; }
    /// <summary>With the space below it.</summary>
    public double Height { get; private set; }
    public double Bottom => Top + Height;
    /// <summary>The distance from the top to the line that the letters stand on.</summary>
    public double Baseline { get; private set; }
    /// <summary>A click in this area belongs to the line. In a table, it is as wide as the column.</summary>
    public Rect ClickArea { get; private set; }

    public void Place(int start, bool endsWithBreak, double left, double top, LineHeight height, Rect clickArea)
    {
        Start = start;
        EndsWithBreak = endsWithBreak;
        Left = left;
        Top = top;
        Height = height.WithSpace;
        ClickArea = clickArea;
        if (Baseline != height.Baseline)
        {
            Baseline = height.Baseline;
            // The letters are at another place in the drawing now.
            drawnPart = DrawnPart.Nothing;
        }
        Visual.Offset = new Vector(left, top);
    }

    /// <summary>The next part of the message starts after this line.</summary>
    public void AddBreakAfter() => EndsWithBreak = true;

    /// <summary>The last line of a message has no space below it.</summary>
    public void RemoveSpaceBelow(double space) => Height -= space;

    // MARK: Drawing

    /// <summary>Draws the characters that are visible so far. Null means that all of them are.</summary>
    public void Draw(ValueList<TextRevealPart>? visibleParts)
    {
        if (visibleParts is null || End <= visibleParts[0].Characters.End)
        {
            if (drawnPart != DrawnPart.All)
            {
                using DrawingContext drawing = Visual.RenderOpen();
                DrawText(drawing);
                drawnPart = DrawnPart.All;
            }
            return;
        }
        int visibleEnd = visibleParts[visibleParts.Count - 1].Characters.End;
        if (Start >= visibleEnd)
        {
            if (drawnPart != DrawnPart.Nothing)
            {
                // Opening a drawing without drawing anything makes it empty.
                using DrawingContext drawing = Visual.RenderOpen();
                drawnPart = DrawnPart.Nothing;
            }
            return;
        }
        DrawParts(visibleParts);
        drawnPart = DrawnPart.Some;
    }

    private void DrawParts(ValueList<TextRevealPart> visibleParts)
    {
        // Slanted letters stick out a little at the top and bottom.
        const double room = 4;
        using DrawingContext drawing = Visual.RenderOpen();
        foreach (TextRevealPart part in visibleParts)
        {
            foreach (Rect area in AreasOf(part.Characters))
            {
                var visibleArea = new Rect(area.X - Left, -room, area.Width, Height + 2 * room);
                drawing.PushClip(new RectangleGeometry(visibleArea));
                drawing.PushOpacity(Math.Clamp(part.Opacity, 0, 1));
                DrawText(drawing);
                drawing.Pop();
                drawing.Pop();
            }
        }
    }

    private void DrawText(DrawingContext drawing)
    {
        text.Draw(drawing, new Point(0, Baseline - text.Baseline), InvertAxes.None);
    }

    // MARK: Places

    /// <summary>Where characters are in the message. More than one area when the line has text in both directions.</summary>
    public List<Rect> AreasOf(TextSpan span)
    {
        int start = Math.Max(span.Start, Start);
        int end = Math.Min(span.End, End);
        List<Rect> areas = [];
        if (start >= end)
        {
            return areas;
        }
        foreach (TextBounds bounds in text.GetTextBounds(startInParagraph + start - Start, end - start))
        {
            areas.Add(new Rect(Left + bounds.Rectangle.X, Top, bounds.Rectangle.Width, Height));
        }
        return areas;
    }

    /// <summary>The place between two characters that is closest to a point.</summary>
    public int PlaceAt(double x)
    {
        CharacterHit hit = text.GetCharacterHitFromDistance(Math.Max(x - Left, 0));
        return PlaceInMessage(hit.FirstCharacterIndex + hit.TrailingLength);
    }

    /// <summary>The character under a point.</summary>
    public int CharacterAt(double x)
    {
        CharacterHit hit = text.GetCharacterHitFromDistance(Math.Max(x - Left, 0));
        return PlaceInMessage(hit.FirstCharacterIndex);
    }

    private int PlaceInMessage(int placeInParagraph)
    {
        return Start + Math.Clamp(placeInParagraph - startInParagraph, 0, Length);
    }

    public double DistanceTo(int place)
    {
        int placeInLine = Math.Clamp(place - Start, 0, Length);
        if (placeInLine == Length)
        {
            return Left + text.WidthIncludingTrailingWhitespace;
        }
        return Left + text.GetDistanceFromCharacterHit(new CharacterHit(startInParagraph + placeInLine, 0));
    }

    public void Dispose() => text.Dispose();
}

/// <summary>The height of the lines of a text. WPF would make lines with another font in them higher.</summary>
internal sealed record LineHeight(double TextSize, double SpaceBelow)
{
    // These make lines as high as on the Mac.
    private const double HeightShare = 1.193;
    private const double BaselineShare = 0.952;

    public double WithoutSpace { get; } = Math.Round(TextSize * HeightShare);
    public double Baseline { get; } = Math.Round(TextSize * BaselineShare);
    public double WithSpace => WithoutSpace + SpaceBelow;
}

/// <summary>
/// A paragraph that is split into lines for one width. Splitting takes a while, so it is
/// kept as long as the text and the width allow.
/// </summary>
internal sealed class WrappedParagraph
{
    private const double UnlimitedWidth = 1_000_000;
    private const double SmallestWidth = 1;
    private static readonly TextFormatter Formatter = TextFormatter.Create(TextFormattingMode.Ideal);

    private readonly ValueList<TextPiece> pieces;
    private readonly double textSize;
    private readonly double width;

    public List<MarkdownLine> Lines { get; } = [];
    /// <summary>The width of its longest line.</summary>
    public double TextWidth { get; }

    public WrappedParagraph(MarkdownParagraph paragraph, double textSize, double width)
    {
        pieces = paragraph.Pieces;
        this.textSize = textSize;
        this.width = width;
        var source = new ParagraphSource(paragraph);
        var properties = new ParagraphProperties(textSize, TextWrapping.Wrap);
        TextLineBreak? lineBreak = null;
        int position = 0;
        do
        {
            TextLine line = Formatter.FormatLine(
                source, position, Math.Max(width, SmallestWidth), properties, lineBreak);
            // The end of the paragraph counts as a character too, but it is not in the text.
            int length = Math.Min(line.Length, paragraph.Length - position);
            Lines.Add(new MarkdownLine(line, position, length));
            TextWidth = Math.Max(TextWidth, line.Width);
            lineBreak = line.GetTextLineBreak();
            position += Math.Max(line.Length, 1);
        }
        while (position < paragraph.Length);
    }

    /// <summary>True when this can be used for another version of the message, or for another width.</summary>
    public bool Fits(MarkdownParagraph paragraph, double newTextSize, double newWidth)
    {
        if (textSize != newTextSize || pieces != paragraph.Pieces)
        {
            return false;
        }
        return width == newWidth || (Lines.Count == 1 && TextWidth <= newWidth);
    }

    /// <summary>
    /// What a text needs on one line, and what it needs to keep all of its words in one piece.
    /// </summary>
    public static (double Full, double LongestWord) Measure(MarkdownParagraph paragraph, double textSize)
    {
        var source = new ParagraphSource(paragraph);
        var properties = new ParagraphProperties(textSize, TextWrapping.NoWrap);
        using TextLine line = Formatter.FormatLine(source, 0, UnlimitedWidth, properties, null);
        double fullWidth = line.WidthIncludingTrailingWhitespace;
        double DistanceTo(int place)
        {
            bool isEnd = place >= source.Text.Length;
            return isEnd ? fullWidth : line.GetDistanceFromCharacterHit(new CharacterHit(place, 0));
        }

        double longestWord = 0;
        int wordStart = 0;
        for (int i = 0; i <= source.Text.Length; i++)
        {
            bool isWordEnd = i == source.Text.Length || source.Text[i] is ' ' or '\t';
            if (isWordEnd)
            {
                longestWord = Math.Max(longestWord, DistanceTo(i) - DistanceTo(wordStart));
                wordStart = i + 1;
            }
        }
        return (fullWidth, longestWord);
    }

    /// <summary>Gives the text to WPF, piece by piece.</summary>
    private sealed class ParagraphSource(MarkdownParagraph paragraph) : TextSource
    {
        public string Text { get; } = string.Concat(paragraph.Pieces.Select(piece => piece.Text));

        public override System.Windows.Media.TextFormatting.TextRun GetTextRun(int position)
        {
            int pieceStart = 0;
            foreach (TextPiece piece in paragraph.Pieces)
            {
                int pieceEnd = pieceStart + piece.Text.Length;
                if (position < pieceEnd)
                {
                    return new TextCharacters(
                        Text, position, pieceEnd - position, TextLooks.PropertiesOf(piece.Look));
                }
                pieceStart = pieceEnd;
            }
            return new TextEndOfParagraph(1);
        }

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int position)
        {
            int length = Math.Min(position, Text.Length);
            var characters = new CharacterBufferRange(Text, 0, length);
            return new TextSpan<CultureSpecificCharacterBufferRange>(
                length, new CultureSpecificCharacterBufferRange(TextLooks.Culture, characters));
        }

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int position) => position;
    }

    private sealed class ParagraphProperties(double textSize, TextWrapping wrapping) : TextParagraphProperties
    {
        /// <summary>The tab stops of the Mac are this far apart.</summary>
        private const double TabWidth = 28;

        public override FlowDirection FlowDirection => FlowDirection.LeftToRight;
        public override TextAlignment TextAlignment => TextAlignment.Left;
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => false;
        public override TextRunProperties DefaultTextRunProperties { get; } =
            TextLooks.PropertiesOf(new TextLook(textSize));
        public override TextWrapping TextWrapping { get; } = wrapping;
        public override TextMarkerProperties? TextMarkerProperties => null;
        public override double Indent => 0;
        public override double DefaultIncrementalTab => TabWidth;
    }
}

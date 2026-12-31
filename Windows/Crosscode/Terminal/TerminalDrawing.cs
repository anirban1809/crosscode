using System.Globalization;

namespace Crosscode;

/// <summary>
/// Draws the terminal's screen. Each row has its own picture, and only the rows that changed
/// are drawn again. That keeps it fast when a program prints without a pause.
///
/// Everything inside is measured in whole pixels of the screen, also when Windows or the app is
/// zoomed. Anything between two pixels would make the letters blurry and leave gaps between blocks.
/// </summary>
internal sealed class TerminalDrawing : FrameworkElement
{
    /// <summary>The empty space around the text, in points of the layout.</summary>
    public static readonly Size TextMargin = new(14, 8);

    private const double FaintOpacity = 0.55;
    private const double BarWidth = 2;
    private const int LargestBrushCount = 5_000;

    /// <summary>The pictures of one row, and the row that they show.</summary>
    private sealed class RowPicture
    {
        public readonly DrawingVisual Background = new();
        public readonly DrawingVisual Text = new();
        public TerminalRow? ShownRow;
    }

    // From back to front. The backgrounds of all rows come first, because some letters
    // reach a little into the row above or below.
    private readonly ContainerVisual picture = new();
    private readonly ContainerVisual backgrounds = new();
    private readonly ContainerVisual texts = new();
    private readonly DrawingVisual cursorPicture = new();
    private readonly DrawingVisual unfinishedTextPicture = new();
    private readonly DrawingVisual scrollBar = new();

    private readonly List<RowPicture> rowPictures = [];
    private readonly Dictionary<TerminalColor, SolidColorBrush> brushes = [];
    private TerminalFonts? fonts;
    private TerminalColor background;
    /// <summary>Where the first letter goes, in points of the layout.</summary>
    private Point textStart;
    /// <summary>The same place in pixels, counted from the corner of the window.</summary>
    private Point textStartInWindow;

    public TerminalDrawing()
    {
        ClipToBounds = true;
        // The view around it handles the mouse. Asking each letter whether it was hit would be slow.
        IsHitTestVisible = false;
        AddVisualChild(picture);
        picture.Children.Add(backgrounds);
        picture.Children.Add(texts);
        picture.Children.Add(cursorPicture);
        picture.Children.Add(unfinishedTextPicture);
        picture.Children.Add(scrollBar);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => picture;

    /// <summary>How many pixels one point of the layout has. Zero until the view is in a window.</summary>
    public double PixelScale { get; private set; }

    /// <summary>For blinking, which must not draw anything again.</summary>
    public bool IsCursorLit
    {
        set => cursorPicture.Opacity = value ? 1 : 0;
    }

    // MARK: Size and place

    /// <summary>
    /// Lines the picture up with the pixels of the screen. Needed each time that the view may have moved.
    /// Returns true when the scale has changed, so that everything needs another size.
    /// </summary>
    public bool AlignWithPixels()
    {
        if (PresentationSource.FromVisual(this)?.RootVisual is not { } window)
        {
            return false;
        }
        const int decimals = 4;
        double screenScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        GeneralTransform toWindow = TransformToAncestor(window);
        Point corner = toWindow.Transform(new Point(0, 0));
        Point nextPoint = toWindow.Transform(new Point(1, 0));
        double newScale = Math.Round((nextPoint.X - corner.X) * screenScale, decimals);
        if (newScale <= 0)
        {
            return false;
        }

        var newStartInWindow = new Point(
            Math.Round(corner.X * screenScale + TextMargin.Width * newScale),
            Math.Round(corner.Y * screenScale + TextMargin.Height * newScale));
        var newStart = new Point(
            (newStartInWindow.X - corner.X * screenScale) / newScale,
            (newStartInWindow.Y - corner.Y * screenScale) / newScale);
        bool hasNewScale = newScale != PixelScale;
        if (hasNewScale || newStart != textStart)
        {
            picture.Transform = new MatrixTransform(1 / newScale, 0, 0, 1 / newScale, newStart.X, newStart.Y);
        }
        PixelScale = newScale;
        textStart = newStart;
        textStartInWindow = newStartInWindow;
        return hasNewScale;
    }

    /// <summary>How many letters fit in the view.</summary>
    public TerminalGeometry GeometryFor(TerminalFonts newFonts)
    {
        const int fewestColumns = 10;
        const int fewestRows = 2;
        double width = (ActualWidth - 2 * TextMargin.Width) * PixelScale;
        double height = (ActualHeight - 2 * TextMargin.Height) * PixelScale;
        return new TerminalGeometry(
            Math.Max((int)(width / newFonts.CellWidth), fewestColumns),
            Math.Max((int)(height / newFonts.CellHeight), fewestRows),
            (int)newFonts.CellWidth,
            (int)newFonts.CellHeight);
    }

    /// <summary>The place of the mouse as the terminal counts it.</summary>
    public TerminalPoint PointAt(MouseEventArgs mouse)
    {
        Point place = mouse.GetPosition(this);
        return new TerminalPoint((place.X - textStart.X) * PixelScale, (place.Y - textStart.Y) * PixelScale);
    }

    /// <summary>The place of a cell in pixels, counted from the corner of the window. Windows needs it in this form.</summary>
    public Rect PlaceInWindow(int column, int row)
    {
        if (fonts is null)
        {
            return new Rect(textStartInWindow, new Size(0, 0));
        }
        return new Rect(
            textStartInWindow.X + column * fonts.CellWidth, textStartInWindow.Y + row * fonts.CellHeight,
            fonts.CellWidth, fonts.CellHeight);
    }

    // MARK: Drawing

    /// <summary>For when the font or the colors have changed. The next drawing then makes everything again.</summary>
    public void Forget()
    {
        foreach (RowPicture rowPicture in rowPictures)
        {
            rowPicture.ShownRow = null;
        }
    }

    /// <summary>The unfinished text is what the user is still typing in a language such as Japanese.</summary>
    public void Draw(TerminalScreen screen, TerminalFonts newFonts, bool hasKeyboard, string unfinishedText)
    {
        fonts = newFonts;
        background = TerminalTheme.ColorOf(Theme.Window);
        SetRowCount(screen.Rows.Count);
        for (int rowNumber = 0; rowNumber < screen.Rows.Count; rowNumber++)
        {
            RowPicture rowPicture = rowPictures[rowNumber];
            TerminalRow row = screen.Rows[rowNumber];
            // The engine keeps the same object for a row that has not changed.
            if (ReferenceEquals(rowPicture.ShownRow, row))
            {
                continue;
            }
            rowPicture.ShownRow = row;
            Draw(row, rowPicture, rowNumber, newFonts);
        }
        DrawCursor(screen, newFonts, hasKeyboard);
        DrawUnfinishedText(unfinishedText, screen, newFonts);
        DrawScrollBar(screen, newFonts);
    }

    private void SetRowCount(int count)
    {
        while (rowPictures.Count < count)
        {
            var rowPicture = new RowPicture();
            rowPictures.Add(rowPicture);
            backgrounds.Children.Add(rowPicture.Background);
            texts.Children.Add(rowPicture.Text);
        }
        while (rowPictures.Count > count)
        {
            RowPicture last = rowPictures[^1];
            rowPictures.RemoveAt(rowPictures.Count - 1);
            backgrounds.Children.Remove(last.Background);
            texts.Children.Remove(last.Text);
        }
    }

    /// <summary>In a row's own picture, the row is at the top.</summary>
    private void Draw(TerminalRow row, RowPicture rowPicture, int rowNumber, TerminalFonts fonts)
    {
        var place = new Vector(0, rowNumber * fonts.CellHeight);
        rowPicture.Background.Offset = place;
        rowPicture.Text.Offset = place;
        using (DrawingContext context = rowPicture.Background.RenderOpen())
        {
            DrawBackgrounds(row, fonts, context);
        }
        using (DrawingContext context = rowPicture.Text.RenderOpen())
        {
            DrawText(row, fonts, context);
        }
    }

    private void DrawBackgrounds(TerminalRow row, TerminalFonts fonts, DrawingContext context)
    {
        ValueList<TerminalCell> cells = row.Cells;
        int index = 0;
        while (index < cells.Count)
        {
            TerminalCell first = cells[index];
            index += 1;
            if (first.Style.Background is not { } color)
            {
                continue;
            }
            // Neighbors with the same color become one box.
            int endColumn = first.Column + first.ColumnCount;
            while (index < cells.Count && cells[index].Column == endColumn && cells[index].Style.Background == color)
            {
                endColumn += cells[index].ColumnCount;
                index += 1;
            }
            context.DrawRectangle(BrushFor(color), null, PlaceInRow(first.Column, endColumn - first.Column, fonts));
        }
        if (row.SelectedColumns is { } selected)
        {
            int columnCount = selected.Last - selected.First + 1;
            context.DrawRectangle(Theme.Brush(Theme.SelectedCode), null, PlaceInRow(selected.First, columnCount, fonts));
        }
    }

    /// <summary>Neighbors with the same style are drawn together, which is much faster than one by one.</summary>
    private void DrawText(TerminalRow row, TerminalFonts fonts, DrawingContext context)
    {
        ValueList<TerminalCell> cells = row.Cells;
        int start = 0;
        while (start < cells.Count)
        {
            TerminalTextStyle style = cells[start].Style;
            int end = start + 1;
            while (end < cells.Count && cells[end].Style == style)
            {
                end += 1;
            }
            DrawCells(cells, start, end, style, fonts, context);
            start = end;
        }
    }

    /// <summary>Draws the cells from the start up to, but not including, the end.</summary>
    private void DrawCells(
        ValueList<TerminalCell> cells, int start, int end, TerminalTextStyle style, TerminalFonts fonts,
        DrawingContext context)
    {
        TerminalColor color = style.Color;
        if (style.IsFaint)
        {
            // Mixed instead of see-through, because the lines in a box character lie over each other.
            color = TerminalTheme.Mix(style.Color, style.Background ?? background, FaintOpacity);
        }
        SolidColorBrush brush = BrushFor(color);
        TerminalFont font = fonts.FontFor(style);
        var line = new GlyphLine(brush, fonts.Baseline, context);
        for (int i = start; i < end; i++)
        {
            TerminalCell cell = cells[i];
            if (cell.Text.Length == 0)
            {
                continue;
            }
            Rect place = PlaceInRow(cell.Column, cell.ColumnCount, fonts);
            if (BlockShapes.Draw(cell.Text, place, brush, fonts.LineThickness, context))
            {
                continue;
            }
            switch (font.GlyphFor(cell.Text, place.Width))
            {
                case TerminalGlyph.Single single:
                    line.Add(single, place);
                    break;
                case TerminalGlyph.Several several:
                    DrawSeveral(several, place, brush, fonts, context);
                    break;
            }
        }
        line.Finish();
        DrawLines(cells, start, end, style, brush, fonts, context);
    }

    private static void DrawSeveral(
        TerminalGlyph.Several glyph, Rect place, Brush brush, TerminalFonts fonts, DrawingContext context)
    {
        double top = fonts.Baseline - glyph.Baseline * glyph.Scale;
        context.PushTransform(new MatrixTransform(glyph.Scale, 0, 0, glyph.Scale, place.Left, top));
        foreach (GlyphRun part in glyph.Parts)
        {
            context.DrawGlyphRun(brush, part);
        }
        context.Pop();
    }

    private static void DrawLines(
        ValueList<TerminalCell> cells, int start, int end, TerminalTextStyle style, Brush brush, TerminalFonts fonts,
        DrawingContext context)
    {
        if (!style.IsUnderlined && !style.IsStruckThrough)
        {
            return;
        }
        double thickness = fonts.LineThickness;
        double lowestTop = fonts.CellHeight - thickness;
        double underlineTop = Math.Min(fonts.Baseline + thickness, lowestTop);
        double strikeTop = Math.Round(fonts.Baseline - fonts.HeightOfSmallLetters / 2);
        for (int i = start; i < end; i++)
        {
            Rect place = PlaceInRow(cells[i].Column, cells[i].ColumnCount, fonts);
            if (style.IsUnderlined)
            {
                context.DrawRectangle(brush, null, new Rect(place.Left, underlineTop, place.Width, thickness));
            }
            if (style.IsStruckThrough)
            {
                context.DrawRectangle(brush, null, new Rect(place.Left, strikeTop, place.Width, thickness));
            }
        }
    }

    private static Rect PlaceInRow(int column, int columnCount, TerminalFonts fonts)
    {
        return new Rect(column * fonts.CellWidth, 0, columnCount * fonts.CellWidth, fonts.CellHeight);
    }

    private SolidColorBrush BrushFor(TerminalColor color)
    {
        if (brushes.TryGetValue(color, out SolidColorBrush? knownBrush))
        {
            return knownBrush;
        }
        if (brushes.Count >= LargestBrushCount)
        {
            // A program can use millions of colors.
            brushes.Clear();
        }
        var brush = new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));
        brush.Freeze();
        brushes[color] = brush;
        return brush;
    }

    // MARK: Cursor, unfinished text and scroll bar

    private void DrawCursor(TerminalScreen screen, TerminalFonts fonts, bool hasKeyboard)
    {
        using DrawingContext context = cursorPicture.RenderOpen();
        if (screen.Cursor is not { } cursor)
        {
            return;
        }
        ValueList<TerminalCell> cells = cursor.Row < screen.Rows.Count ? screen.Rows[cursor.Row].Cells : [];
        TerminalCell? cell = null;
        foreach (TerminalCell candidate in cells)
        {
            if (candidate.Column == cursor.Column)
            {
                cell = candidate;
                break;
            }
        }
        cursorPicture.Offset = new Vector(0, cursor.Row * fonts.CellHeight);
        Rect place = PlaceInRow(cursor.Column, cell?.ColumnCount ?? 1, fonts);
        SolidColorBrush brush = Theme.Brush(Theme.Ink);

        if (!hasKeyboard)
        {
            // An empty box shows that typing goes somewhere else.
            double halfLine = fonts.LineThickness / 2;
            place.Inflate(-halfLine, -halfLine);
            context.DrawRectangle(null, new Pen(brush, fonts.LineThickness), place);
            return;
        }
        double barWidth = fonts.Pixels(BarWidth);
        switch (cursor.Shape)
        {
            case TerminalCursorShape.Bar:
                context.DrawRectangle(brush, null, new Rect(place.Left, 0, barWidth, place.Height));
                break;
            case TerminalCursorShape.Underline:
                context.DrawRectangle(brush, null, new Rect(place.Left, place.Height - barWidth, place.Width, barWidth));
                break;
            default:
                context.DrawRectangle(brush, null, place);
                if (cell is { } coveredCell)
                {
                    // The letter under the cursor has to stay readable.
                    TerminalTextStyle style = coveredCell.Style with { Color = background, IsFaint = false };
                    DrawCells([coveredCell], 0, 1, style, fonts, context);
                }
                break;
        }
    }

    private void DrawUnfinishedText(string text, TerminalScreen screen, TerminalFonts fonts)
    {
        using DrawingContext context = unfinishedTextPicture.RenderOpen();
        if (text.Length == 0 || screen.Cursor is not { } cursor)
        {
            return;
        }
        const double onePixelPerUnit = 1;
        var line = new FormattedText(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Theme.CodeFont.Source),
            fonts.TextSize * fonts.PixelScale, Theme.Brush(Theme.Ink), onePixelPerUnit);
        // Near the right edge it moves to the left, so that the user still sees what they type.
        double visibleWidth = (ActualWidth - textStart.X) * PixelScale;
        double width = Math.Ceiling(line.WidthIncludingTrailingWhitespace);
        double left = Math.Max(Math.Min(cursor.Column * fonts.CellWidth, Math.Floor(visibleWidth - width)), 0);
        double top = cursor.Row * fonts.CellHeight;

        context.DrawRectangle(Theme.Brush(Theme.Selected), null, new Rect(left, top, width, fonts.CellHeight));
        context.DrawText(line, new Point(left, top + fonts.Baseline - line.Baseline));
        double underlineTop = top + fonts.CellHeight - fonts.LineThickness;
        context.DrawRectangle(
            Theme.Brush(Theme.Ink), null, new Rect(left, underlineTop, width, fonts.LineThickness));
    }

    /// <summary>A thin bar that shows how far the user scrolled back. It is gone at the newest line.</summary>
    private void DrawScrollBar(TerminalScreen screen, TerminalFonts fonts)
    {
        using DrawingContext context = scrollBar.RenderOpen();
        bool isAtBottom = screen.RowsAbove + screen.Rows.Count >= screen.TotalRowCount;
        if (isAtBottom)
        {
            return;
        }
        double barWidth = fonts.Pixels(5);
        double distanceFromEdge = fonts.Pixels(3);
        double shortestBar = fonts.Pixels(24);
        double height = (ActualHeight - 2 * TextMargin.Height) * PixelScale;
        double shareOnScreen = (double)screen.Rows.Count / screen.TotalRowCount;
        double barHeight = Math.Max(height * shareOnScreen, shortestBar);
        double shareAbove = (double)screen.RowsAbove / (screen.TotalRowCount - screen.Rows.Count);
        double rightEdge = (ActualWidth - textStart.X) * PixelScale;
        var bar = new Rect(
            Math.Round(rightEdge - barWidth - distanceFromEdge), (height - barHeight) * shareAbove, barWidth, barHeight);
        context.DrawRoundedRectangle(Theme.Brush(Theme.Border), null, bar, barWidth / 2, barWidth / 2);
    }

    /// <summary>
    /// Collects letters that stand next to each other, and draws them in one go. It starts again
    /// when a letter comes from another font.
    /// </summary>
    private sealed class GlyphLine(Brush brush, double baseline, DrawingContext context)
    {
        private readonly List<ushort> numbers = [];
        private readonly List<double> places = [];
        private GlyphTypeface? font;
        private double size;
        private double end;

        public void Add(TerminalGlyph.Single glyph, Rect place)
        {
            if (!ReferenceEquals(font, glyph.Font) || size != glyph.Size)
            {
                Finish();
                font = glyph.Font;
                size = glyph.Size;
            }
            numbers.Add(glyph.Number);
            places.Add(place.Left);
            end = place.Right;
        }

        public void Finish()
        {
            if (font is null || numbers.Count == 0)
            {
                return;
            }
            // The distance to the next letter comes from the columns and not from the font.
            double[] widths = new double[places.Count];
            for (int i = 0; i < places.Count; i++)
            {
                double nextPlace = i + 1 < places.Count ? places[i + 1] : end;
                widths[i] = nextPlace - places[i];
            }
            const float onePixelPerUnit = 1;
            var glyphs = new GlyphRun(
                font, bidiLevel: 0, isSideways: false, size, onePixelPerUnit, numbers.ToArray(),
                new Point(places[0], baseline), widths, glyphOffsets: null, characters: null, deviceFontName: null,
                clusterMap: null, caretStops: null, language: null);
            context.DrawGlyphRun(brush, glyphs);
            numbers.Clear();
            places.Clear();
        }
    }
}

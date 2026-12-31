using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>
/// Shows code with colors and line numbers. All lines have the same height. It marks the lines that
/// the user selected, and underlines what is wrong.
/// </summary>
public abstract class LinesTextView : EditorBox
{
    private const double ExtraLineHeight = 8;
    private static readonly Thickness SpaceAround = new(0, 14, 0, 14);

    private readonly LineNumberMargin lineNumbers;
    private readonly SyntaxColors colors;

    /// <summary>The selection that was last worked with, to skip messages about nothing new.</summary>
    private TextSpan knownSelection = new(0, 0);
    private bool isChangingSelection;

    protected LinesTextView() : base("Code", SpaceAround, wrapsLines: false, usesCodeColors: true)
    {
        lineNumbers = new LineNumberMargin(this);
        TextArea.LeftMargins.Add(lineNumbers);
        colors = new SyntaxColors(this);
        TextView.LineTransformers.Add(colors);
        TextView.BackgroundRenderers.Add(new SelectedRows(this));
        TextView.BackgroundRenderers.Add(new ProblemLines(this));
        TextArea.SelectionChanged += (_, _) => UseSelectionIfNew();
        TextArea.Caret.PositionChanged += (_, _) => UseSelectionIfNew();
    }

    internal string FilePath { get; private set; } = "";
    internal TextLines TextLines { get; private set; } = new("");
    internal double TextSize { get; private set; }
    internal LineRange? SelectedLines { get; private set; }
    internal ValueList<CodeProblem> Problems { get; private set; } = [];

    // MARK: Text

    internal void UseSize(double textSize)
    {
        if (textSize == TextSize)
        {
            return;
        }
        TextSize = textSize;
        UseTextSize(textSize, Math.Round(textSize + ExtraLineHeight, MidpointRounding.AwayFromZero));
        lineNumbers.InvalidateMeasure();
    }

    internal void Show(string text, string filePath)
    {
        bool isOtherFile = filePath != FilePath;
        int cursor = isOtherFile ? 0 : SelectedSpan.Start;
        double height = isOtherFile ? 0 : ScrollArea.VerticalOffset;
        FilePath = filePath;
        TextLines = new TextLines(text);
        colors.Restart();
        // The marks were part of the old text.
        SelectedLines = null;
        Problems = [];

        isChangingSelection = true;
        ReplaceDocument(text);
        TextArea.Caret.Offset = Math.Min(cursor, text.Length);
        isChangingSelection = false;
        knownSelection = SelectedSpan;
        ScrollArea.ScrollTo(height);
    }

    protected override void TextPartChanged(DocumentChangeEventArgs change) => colors.TextPartChanged(change);

    protected override void TextChanged()
    {
        TextLines = new TextLines(WholeText);
        UseSelection();
    }

    // MARK: Problems

    /// <summary>Underlines what is wrong.</summary>
    internal void Mark(ValueList<CodeProblem> newProblems)
    {
        if (newProblems == Problems)
        {
            return;
        }
        Problems = newProblems;
        RedrawMarks();
    }

    /// <summary>
    /// Some problems are between two characters, such as a missing bracket. Those get one character to underline.
    /// </summary>
    private TextSpan VisibleSpanOf(CodeProblem problem)
    {
        int textLength = Document.TextLength;
        TextSpan span = TextLines.RangeOf(problem.Range);
        // The text can be a little newer than the problem.
        int start = Math.Min(span.Start, textLength);
        int end = Math.Min(span.End, textLength);
        if (start < end || textLength == 0)
        {
            return new TextSpan(start, end - start);
        }
        // At the end of a line there is nothing to the right.
        int lineStart = Document.GetLineByOffset(start).Offset;
        start = Math.Max(start - 1, lineStart);
        return new TextSpan(start, Math.Min(1, textLength - start));
    }

    protected ValueList<CodeProblem> ProblemsAt(int place)
    {
        return Problems.Where(problem =>
        {
            TextSpan span = VisibleSpanOf(problem);
            return place >= span.Start && place < span.End;
        }).ToValueList();
    }

    // MARK: Selecting

    /// <summary>Called when other text or other lines are selected.</summary>
    /// <param name="isByUser">False for lines that the app points out.</param>
    protected abstract void SelectionChanged(bool isByUser);

    /// <summary>Selects whole lines, for the user.</summary>
    internal void SelectLines(LineRange lines)
    {
        int start = TextLines.StartOfLine(lines.First);
        TextSpan lastLine = TextLines.RangeOfLine(lines.Last);
        isChangingSelection = true;
        Select(new TextSpan(start, lastLine.End - start));
        isChangingSelection = false;
        // An empty line at the end has no characters to select, but the line itself is selected.
        ShowSelected(lines);
        SelectionChanged(isByUser: true);
    }

    /// <summary>
    /// Marks lines, such as a search result. Their text is not selected, because then the
    /// next typed letter would replace all of it. Null takes the marks away.
    /// </summary>
    internal void PointOut(LineRange? lines)
    {
        bool isInText = lines is not null && lines.Last <= TextLines.Count;
        LineRange? shownLines = isInText ? lines : null;
        int cursor = shownLines is null ? SelectedSpan.Start : TextLines.StartOfLine(shownLines.First);
        isChangingSelection = true;
        Select(new TextSpan(cursor, 0));
        isChangingSelection = false;
        ShowSelected(shownLines);
        SelectionChanged(isByUser: false);
    }

    private void ShowSelected(LineRange? lines)
    {
        knownSelection = SelectedSpan;
        SelectedLines = lines;
        RedrawMarks();
    }

    private void UseSelectionIfNew()
    {
        if (!isChangingSelection && SelectedSpan != knownSelection)
        {
            UseSelection();
        }
    }

    /// <summary>Works out which lines the selected text is in.</summary>
    protected void UseSelection()
    {
        TextSpan selection = SelectedSpan;
        LineRange? lines = null;
        if (selection.Length > 0)
        {
            // A selection that ends at the very start of a line does not include that line.
            int firstLine = Document.GetLineByOffset(selection.Start).LineNumber;
            int lastLine = Document.GetLineByOffset(selection.End - 1).LineNumber;
            lines = new LineRange(firstLine, lastLine);
        }
        ShowSelected(lines);
        SelectionChanged(isByUser: true);
    }

    private void RedrawMarks()
    {
        TextView.InvalidateLayer(KnownLayer.Background);
        lineNumbers.InvalidateVisual();
    }

    // MARK: Places

    /// <param name="height">Measured from the top of the first line.</param>
    internal int LineNumberAtHeight(double height)
    {
        return TextView.GetDocumentLineByVisualTop(Math.Max(height, 0)).LineNumber;
    }

    internal void ShowInMiddle(LineRange lines)
    {
        double lineHeight = TextView.DefaultLineHeight;
        double selectionHeight = (lines.Last - lines.First + 1) * lineHeight;
        // A selection that is taller than the window starts near its top.
        double spaceAbove = Math.Max((ScrollArea.VisibleHeight - selectionHeight) / 2, lineHeight * 2);
        ScrollArea.ScrollTo(ScrollArea.HeightOfLine(lines.First) - spaceAbove);
        ScrollArea.ScrollToLeft();
    }

    /// <summary>Scrolls no further than needed.</summary>
    internal void KeepVisible(int lineNumber)
    {
        double top = ScrollArea.HeightOfLine(lineNumber);
        double bottom = top + TextView.DefaultLineHeight;
        if (top < ScrollArea.VerticalOffset)
        {
            ScrollArea.ScrollTo(top);
        }
        else if (bottom > ScrollArea.VerticalOffset + ScrollArea.VisibleHeight)
        {
            ScrollArea.ScrollTo(bottom - ScrollArea.VisibleHeight);
        }
    }

    // MARK: Drawing

    /// <summary>Gives the code its colors, one line at a time and only for lines on screen.</summary>
    private sealed class SyntaxColors(LinesTextView owner) : DocumentColorizingTransformer
    {
        /// <summary>Such a line comes from a program. Its colors help nobody, and take long to work out.</summary>
        private const int LongestColoredLine = 5_000;

        /// <summary>
        /// Says for each line whether it starts inside a comment that began on an earlier line.
        /// It ends at the last line that has been looked at.
        /// </summary>
        private readonly List<bool> startsInComment = [false];

        public void Restart()
        {
            startsInComment.Clear();
            startsInComment.Add(false);
        }

        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length > LongestColoredLine)
            {
                return;
            }
            bool isInComment = StartsInComment(line.LineNumber);
            string text = owner.Document.GetText(line);
            int start = line.Offset;
            foreach (SyntaxPiece piece in SyntaxColorer.Pieces(text, owner.FilePath, ref isInComment))
            {
                Brush brush = Theme.Brush(piece.Color);
                int end = start + piece.Text.Length;
                ChangeLinePart(start, end, part => part.TextRunProperties.SetForegroundBrush(brush));
                start = end;
            }
        }

        private bool StartsInComment(int lineNumber)
        {
            while (startsInComment.Count < lineNumber)
            {
                int lastKnownLine = startsInComment.Count;
                bool isInComment = startsInComment[^1];
                DocumentLine line = owner.Document.GetLineByNumber(lastKnownLine);
                if (line.Length <= LongestColoredLine)
                {
                    string text = owner.Document.GetText(line);
                    bool canChange = text.Contains("/*", StringComparison.Ordinal)
                        || text.Contains("*/", StringComparison.Ordinal);
                    if (canChange)
                    {
                        SyntaxColorer.Pieces(text, owner.FilePath, ref isInComment);
                    }
                }
                startsInComment.Add(isInComment);
            }
            return startsInComment[lineNumber - 1];
        }

        /// <summary>When an edit started or ended a long comment, the lines below also need other colors.</summary>
        public void TextPartChanged(DocumentChangeEventArgs change)
        {
            TextDocument document = owner.Document;
            int firstLine = document.GetLineByOffset(change.Offset).LineNumber;
            int lastLine = document.GetLineByOffset(change.Offset + change.InsertionLength).LineNumber;
            int removedLineCount = change.RemovedText.Text.Count(character => character == '\n');
            // The list starts at 0 and line numbers at 1, so this is the line below the old text.
            int indexBelow = firstLine + removedLineCount;
            // Null when no line below has been on screen yet.
            bool? stateBefore = startsInComment.Count > indexBelow ? startsInComment[indexBelow] : null;
            if (startsInComment.Count > firstLine)
            {
                startsInComment.RemoveRange(firstLine, startsInComment.Count - firstLine);
            }
            bool hasLineBelow = lastLine < document.LineCount;
            if (stateBefore is not null && hasLineBelow && StartsInComment(lastLine + 1) != stateBefore)
            {
                owner.TextView.Redraw();
            }
        }
    }

    /// <summary>Colors the selected lines over the whole width.</summary>
    private sealed class SelectedRows(LinesTextView owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawing)
        {
            if (owner.SelectedLines is not { } lines || lines.Last > owner.Document.LineCount)
            {
                return;
            }
            double top = textView.GetVisualTopByDocumentLine(lines.First) - textView.VerticalOffset;
            double bottom = textView.GetVisualTopByDocumentLine(lines.Last) + textView.DefaultLineHeight
                - textView.VerticalOffset;
            var rows = new Rect(0, top, textView.ActualWidth, bottom - top);
            // Very large areas are drawn with gaps, so this only draws what is on screen.
            rows.Intersect(new Rect(0, 0, textView.ActualWidth, textView.ActualHeight));
            if (!rows.IsEmpty)
            {
                drawing.DrawRectangle(Theme.Brush(Theme.SelectedCode), null, rows);
            }
        }
    }

    /// <summary>Draws dots under the code that has a problem.</summary>
    private sealed class ProblemLines(LinesTextView owner) : IBackgroundRenderer
    {
        private const double Thickness = 2;
        private const double SpaceBelowLetters = 3;
        private const double SmallestWidth = 4;

        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawing)
        {
            if (owner.Problems.IsEmpty || !textView.VisualLinesValid)
            {
                return;
            }
            // The worst ones last, so that their color stays visible.
            foreach (CodeProblem problem in owner.Problems.OrderByDescending(problem => problem.Severity))
            {
                TextSpan span = owner.VisibleSpanOf(problem);
                var segment = new TextSegment { StartOffset = span.Start, Length = span.Length };
                var pen = new Pen(Theme.Brush(problem.Severity.Color()), Thickness)
                {
                    // One dot, and then a gap of the same size.
                    DashStyle = new DashStyle([1, 1], 0), DashCap = PenLineCap.Flat
                };
                foreach (Rect area in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                {
                    double height = area.Top + textView.DefaultBaseline + SpaceBelowLetters;
                    double right = area.Left + Math.Max(area.Width, SmallestWidth);
                    drawing.DrawLine(pen, new Point(area.Left, height), new Point(right, height));
                }
            }
        }
    }
}

internal static class CodeProblemColors
{
    public static ThemeColor Color(this CodeProblemSeverity severity) => severity switch
    {
        CodeProblemSeverity.Error => Theme.Bad,
        CodeProblemSeverity.Warning => Theme.OrangeIcon,
        _ => Theme.BlueIcon
    };
}

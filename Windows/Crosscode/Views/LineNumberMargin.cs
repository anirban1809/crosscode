using System.Globalization;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>The line numbers. Clicking one selects its line, and dragging selects more lines.</summary>
internal sealed class LineNumberMargin : AbstractMargin
{
    private const double MarginLeft = 18;
    private const double MarginRight = 14;
    /// <summary>The space between this column and the code. A click there belongs to the code.</summary>
    private const double SpaceBeforeCode = 11;
    private const int SmallestDigitCount = 3;

    private readonly LinesTextView owner;
    /// <summary>Where a drag started.</summary>
    private int firstLine = 1;
    private double measuredWidth;

    public LineNumberMargin(LinesTextView owner)
    {
        this.owner = owner;
        Cursor = Cursors.Arrow;
    }

    /// <summary>Longer files need more room for their line numbers.</summary>
    private double NeededWidth
    {
        get
        {
            int digitCount = owner.TextLines.Count.ToString(CultureInfo.InvariantCulture).Length;
            double digitWidth = MakeText("0", Theme.LineNumber).WidthIncludingTrailingWhitespace;
            double numberWidth = Math.Max(digitCount, SmallestDigitCount) * digitWidth;
            return Math.Ceiling(MarginLeft + numberWidth + MarginRight) + SpaceBeforeCode;
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        measuredWidth = NeededWidth;
        return new Size(measuredWidth, 0);
    }

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= LinesChanged;
            oldTextView.ScrollOffsetChanged -= Scrolled;
        }
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += LinesChanged;
            newTextView.ScrollOffsetChanged += Scrolled;
        }
    }

    private void LinesChanged(object? sender, EventArgs change)
    {
        if (NeededWidth != measuredWidth)
        {
            InvalidateMeasure();
        }
        InvalidateVisual();
    }

    private void Scrolled(object? sender, EventArgs change) => InvalidateVisual();

    private FormattedText MakeText(string text, ThemeColor color)
    {
        var typeface = new Typeface(Theme.CodeFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        // Before the first text is shown, there is no size yet.
        double size = Math.Max(owner.TextSize, 1);
        double pixelsPerUnit = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return new FormattedText(
            text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size,
            Theme.Brush(color), pixelsPerUnit);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (TextView is not { VisualLinesValid: true } textView)
        {
            return;
        }
        HashSet<int> linesWithErrors = owner.Problems
            .Where(problem => problem.Severity == CodeProblemSeverity.Error)
            .Select(problem => problem.LineNumber).ToHashSet();
        double right = ActualWidth - SpaceBeforeCode - MarginRight;

        foreach (VisualLine line in textView.VisualLines)
        {
            int lineNumber = line.FirstDocumentLine.LineNumber;
            double top = line.VisualTop - textView.VerticalOffset;
            LineRange? selectedLines = owner.SelectedLines;
            bool isSelected = selectedLines is not null
                && lineNumber >= selectedLines.First && lineNumber <= selectedLines.Last;
            if (isSelected)
            {
                var row = new Rect(0, top, ActualWidth, line.Height);
                drawing.DrawRectangle(Theme.Brush(Theme.SelectedCode), null, row);
            }
            ThemeColor color = isSelected ? Theme.Ink : Theme.LineNumber;
            if (linesWithErrors.Contains(lineNumber))
            {
                color = Theme.Bad;
            }
            FormattedText text = MakeText(lineNumber.ToString(CultureInfo.InvariantCulture), color);
            drawing.DrawText(text, new Point(right - text.Width, top + (line.Height - text.Height) / 2));
        }
    }

    // MARK: Selecting lines

    protected override HitTestResult? HitTestCore(PointHitTestParameters place)
    {
        bool isNextToCode = place.HitPoint.X > ActualWidth - SpaceBeforeCode;
        return isNextToCode ? null : new PointHitTestResult(this, place.HitPoint);
    }

    private int LineNumberAt(MouseEventArgs mouse)
    {
        return owner.LineNumberAtHeight(mouse.GetPosition(TextView).Y + TextView.VerticalOffset);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs press)
    {
        base.OnMouseLeftButtonDown(press);
        press.Handled = true;
        owner.TextArea.Focus();
        int line = LineNumberAt(press);
        firstLine = line;
        if (Keyboard.Modifiers == ModifierKeys.Shift && owner.SelectedLines is { } selectedLines)
        {
            // Makes the selection longer, from the end that is further away.
            firstLine = line < selectedLines.First ? selectedLines.Last : selectedLines.First;
        }
        CaptureMouse();
        SelectTo(line);
    }

    protected override void OnMouseMove(MouseEventArgs mouse)
    {
        base.OnMouseMove(mouse);
        if (IsMouseCaptured)
        {
            int line = LineNumberAt(mouse);
            SelectTo(line);
            owner.KeepVisible(line);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs release)
    {
        base.OnMouseLeftButtonUp(release);
        ReleaseMouseCapture();
        release.Handled = true;
    }

    private void SelectTo(int line)
    {
        owner.SelectLines(new LineRange(Math.Min(firstLine, line), Math.Max(firstLine, line)));
    }
}

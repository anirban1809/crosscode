using System.Windows.Controls.Primitives;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>
/// Scrolls the text of an editor, together with the empty space around it. The text itself only knows
/// how to scroll its own lines, so this adds the space above the first line and below the last one.
/// </summary>
internal sealed class TextScrollArea : Decorator, IScrollInfo
{
    private const double SidewaysStep = 48;
    /// <summary>
    /// When a view asks how high this would like to be, the answer must not be the height of all lines,
    /// because they would all be made to find out. No screen shows more than this.
    /// </summary>
    private const double LargestHeight = 4_000;

    private readonly TextArea textArea;
    private readonly TextView textView;
    private readonly Thickness space;
    /// <summary>Empty until this has been on screen once.</summary>
    private Size visibleSize;
    /// <summary>True while this scrolls the text, which then does not have to be followed.</summary>
    private bool isScrollingText;
    /// <summary>Null when nothing waits for this to get its size.</summary>
    private Action? waitingForSize;

    public TextScrollArea(TextArea textArea, Thickness space)
    {
        this.textArea = textArea;
        this.space = space;
        textView = textArea.TextView;
        // Otherwise the text would not make room for the space below its last line.
        textArea.Options.AllowScrollBelowDocument = true;
        ((IScrollInfo)textArea).CanVerticallyScroll = true;
        textView.ScrollOffsetChanged += (_, _) => FollowText();
        SizeChanged += (_, _) => FinishWaiting();
        Child = textArea;
    }

    /// <summary>Called after each move, in any direction.</summary>
    public event Action? Scrolled;

    /// <summary>How far down the text is scrolled. Zero is the very top.</summary>
    public double VerticalOffset { get; private set; }

    public double VisibleHeight => visibleSize.Height;

    public ScrollViewer? ScrollOwner
    {
        get => ((IScrollInfo)textArea).ScrollOwner;
        // The text then also tells the scroll bars when it has become longer or shorter.
        set => ((IScrollInfo)textArea).ScrollOwner = value;
    }

    /// <summary>Where a line starts, measured from the very top. Line numbers start at 1.</summary>
    public double HeightOfLine(int lineNumber) => space.Top + textView.GetVisualTopByDocumentLine(lineNumber);

    private double WholeHeight => space.Top + textView.DocumentHeight + space.Bottom;
    private double FurthestOffset => Math.Max(WholeHeight - visibleSize.Height, 0);
    private double VisibleSpaceAbove => Math.Max(space.Top - VerticalOffset, 0);

    // MARK: Scrolling

    /// <summary>Scrolls to this height, or to the end when the text is shorter than that.</summary>
    public void ScrollTo(double height)
    {
        double newOffset = Math.Clamp(height, 0, FurthestOffset);
        if (newOffset == VerticalOffset)
        {
            return;
        }
        VerticalOffset = newOffset;
        isScrollingText = true;
        ((IScrollInfo)textView).SetVerticalOffset(Math.Max(VerticalOffset - space.Top, 0));
        isScrollingText = false;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
        Scrolled?.Invoke();
    }

    public void ScrollToLeft() => ((IScrollInfo)textView).SetHorizontalOffset(0);

    /// <summary>Runs this once there is a size to work with. A new view starts without one.</summary>
    public void WhenSized(Action action)
    {
        waitingForSize = action;
        FinishWaiting();
    }

    private void FinishWaiting()
    {
        if (visibleSize.Height <= 0 || waitingForSize is not { } action)
        {
            return;
        }
        waitingForSize = null;
        action();
    }

    /// <summary>The text also scrolls by itself, to keep the cursor visible.</summary>
    private void FollowText()
    {
        if (isScrollingText)
        {
            return;
        }
        double textOffset = textView.VerticalOffset;
        if (textOffset != Math.Max(VerticalOffset - space.Top, 0))
        {
            VerticalOffset = textOffset > 0 ? textOffset + space.Top : 0;
            InvalidateMeasure();
        }
        Scrolled?.Invoke();
    }

    // MARK: Layout

    protected override Size MeasureOverride(Size available)
    {
        visibleSize = new Size(available.Width, Math.Min(available.Height, LargestHeight));
        KeepInRange();
        double width = Math.Max(visibleSize.Width - space.Left - space.Right, 0);
        double height = Math.Max(visibleSize.Height - VisibleSpaceAbove, 0);
        Child.Measure(new Size(width, height));
        if (VerticalOffset > FurthestOffset)
        {
            // The text can turn out to be shorter than expected, because only visible lines are measured exactly.
            WindowThread.Post(KeepInRange);
        }
        double neededWidth = Child.DesiredSize.Width + space.Left + space.Right;
        return new Size(Math.Min(neededWidth, visibleSize.Width), Math.Min(WholeHeight, visibleSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = Math.Max(final.Width - space.Left - space.Right, 0);
        double height = Math.Max(final.Height - VisibleSpaceAbove, 0);
        Child.Arrange(new Rect(space.Left, VisibleSpaceAbove, width, height));
        return final;
    }

    /// <summary>After the window got higher or the text got shorter, the old place can be below the end.</summary>
    private void KeepInRange()
    {
        if (VerticalOffset > FurthestOffset)
        {
            ScrollTo(FurthestOffset);
        }
    }

    // MARK: What the scroll bars ask for

    public bool CanVerticallyScroll { get; set; }

    /// <summary>Without it, long lines continue on the next line.</summary>
    public bool CanHorizontallyScroll
    {
        get => ((IScrollInfo)textArea).CanHorizontallyScroll;
        set => ((IScrollInfo)textArea).CanHorizontallyScroll = value;
    }

    public double ExtentHeight => WholeHeight;
    public double ViewportHeight => visibleSize.Height;
    public double ExtentWidth => ((IScrollInfo)textView).ExtentWidth;
    public double ViewportWidth => ((IScrollInfo)textView).ViewportWidth;
    public double HorizontalOffset => textView.HorizontalOffset;

    public void SetVerticalOffset(double offset) => ScrollTo(offset);

    public void SetHorizontalOffset(double offset)
    {
        double furthest = Math.Max(ExtentWidth - ViewportWidth, 0);
        ((IScrollInfo)textView).SetHorizontalOffset(Math.Clamp(offset, 0, furthest));
    }

    public void LineUp() => ScrollTo(VerticalOffset - textView.DefaultLineHeight);
    public void LineDown() => ScrollTo(VerticalOffset + textView.DefaultLineHeight);
    public void LineLeft() => SetHorizontalOffset(HorizontalOffset - SidewaysStep);
    public void LineRight() => SetHorizontalOffset(HorizontalOffset + SidewaysStep);
    public void PageUp() => ScrollTo(VerticalOffset - visibleSize.Height);
    public void PageDown() => ScrollTo(VerticalOffset + visibleSize.Height);
    public void PageLeft() => SetHorizontalOffset(HorizontalOffset - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(HorizontalOffset + ViewportWidth);
    public void MouseWheelUp() => LineUp();
    public void MouseWheelDown() => LineDown();
    public void MouseWheelLeft() => LineLeft();
    public void MouseWheelRight() => LineRight();

    /// <summary>The text keeps its own cursor visible, so there is nothing to do here.</summary>
    public Rect MakeVisible(Visual visual, Rect rectangle) => Rect.Empty;
}

using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>
/// Scrolls the messages of a chat. It opens at the newest message and stays there as the chat grows, until the
/// user scrolls up. From then on, what the user reads keeps its place when something above it changes its height.
/// </summary>
internal sealed class ChatScroller : View
{
    /// <summary>WPF rounds places a little, so "at the end" can't be exact.</summary>
    private const double Tolerance = 2;

    private readonly ScrollViewer scroll;
    private readonly Panel messages;
    private readonly State<bool> isAwayFromEnd = new(false);

    private bool isFollowing = true;
    /// <summary>The first message on screen, and how far its top is from the top of the chat. Null at the start.</summary>
    private (UIElement Message, double Distance)? readingPlace;

    /// <param name="content">Everything that scrolls.</param>
    /// <param name="messages">The part of the content with one view for each message.</param>
    public ChatScroller(FrameworkElement content, Panel messages)
    {
        this.messages = messages;
        scroll = Ui.Scroll(content);
        WheelScrolling.Improve(scroll);
        scroll.ScrollChanged += (_, change) =>
        {
            // The boxes with code inside the chat report here as well.
            if (change.OriginalSource == scroll)
            {
                KeepPlace(change);
            }
        };
        // Before the messages get the key, because WPF would use the arrows to go from button to button.
        scroll.PreviewKeyDown += (_, key) => key.Handled = ScrollWithKey(key);
        // WPF scrolls to anything that gets the keyboard. A click must not move the chat, and
        // a message can be longer than the window, so it scrolls to the right line itself.
        content.RequestBringIntoView += (_, request) => request.Handled =
            Mouse.LeftButton == MouseButtonState.Pressed || request.TargetObject is MarkdownTextView;
        Child = Ui.Layers(scroll, MakeJumpButton());
    }

    // MARK: Following and keeping the place

    private bool IsAtEnd => scroll.VerticalOffset >= scroll.ScrollableHeight - Tolerance;

    private void KeepPlace(ScrollChangedEventArgs change)
    {
        bool hasNewSize = change.ExtentHeightChange != 0 || change.ViewportHeightChange != 0;
        if (!hasNewSize)
        {
            isFollowing = IsAtEnd;
            RememberReadingPlace();
            UpdateJumpButton();
            return;
        }

        // A chat that gets shorter also moves, so only a growing one says that the user scrolled.
        bool didUserScroll = change.VerticalChange != 0 && change.ExtentHeightChange >= 0
            && change.ViewportHeightChange == 0;
        if (didUserScroll && change.VerticalChange < 0)
        {
            isFollowing = false;
        }
        if (isFollowing)
        {
            if (!IsAtEnd)
            {
                // This happens before the window is drawn again, so the user never sees the step in between.
                scroll.ScrollToBottom();
            }
        }
        else
        {
            ReturnToReadingPlace(didUserScroll ? change.VerticalChange : 0);
        }
        UpdateJumpButton();
    }

    private void RememberReadingPlace()
    {
        readingPlace = null;
        foreach (UIElement message in messages.Children)
        {
            double top = TopOf(message);
            if (top + message.RenderSize.Height > scroll.VerticalOffset)
            {
                readingPlace = (message, top - scroll.VerticalOffset);
                return;
            }
        }
    }

    private void ReturnToReadingPlace(double scrolledByUser)
    {
        if (readingPlace is not { } place || !messages.Children.Contains(place.Message))
        {
            RememberReadingPlace();
            return;
        }
        double wantedOffset = TopOf(place.Message) - place.Distance + scrolledByUser;
        double offset = Math.Clamp(wantedOffset, 0, scroll.ScrollableHeight);
        if (Math.Abs(offset - scroll.VerticalOffset) > 0.1)
        {
            scroll.ScrollToVerticalOffset(offset);
        }
        else
        {
            RememberReadingPlace();
        }
    }

    /// <summary>Its place among the messages. The animation of a new message does not count.</summary>
    private static double TopOf(UIElement message) => VisualTreeHelper.GetOffset(message).Y;

    // MARK: The button to jump down

    private FrameworkElement MakeJumpButton()
    {
        const double size = 34;
        Icon arrow = Ui.Icon("arrow.down", 14, 1.7)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center).Foreground(Theme.Ink);
        Border circle = Ui.Box(arrow, size / 2).Sized(size, size).Background(Theme.Raised).Bordered();
        circle.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.16 };
        return Buttons.Plain(circle, JumpToEnd)
            .Named("Jump to the latest message").Tip("Jump to the latest message")
            .Align(HorizontalAlignment.Center, VerticalAlignment.Bottom).Margin(0, 0, 0, 12)
            .ShownWhen(() => isAwayFromEnd.Value);
    }

    private void JumpToEnd()
    {
        isFollowing = true;
        scroll.ScrollToBottom();
    }

    private void UpdateJumpButton()
    {
        // For a few lines, scrolling is just as easy.
        const double farAway = 120;
        isAwayFromEnd.Value = !isFollowing && scroll.ScrollableHeight - scroll.VerticalOffset > farAway;
    }

    // MARK: Keyboard

    private bool ScrollWithKey(KeyEventArgs key)
    {
        const double arrowDistance = 48;
        bool isControl = Keyboard.Modifiers == ModifierKeys.Control;
        if ((Keyboard.Modifiers != ModifierKeys.None && !isControl) || key.OriginalSource is TextBox)
        {
            return false;
        }
        switch (key.Key)
        {
            case Key.Up when !isControl:
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - arrowDistance);
                return true;
            case Key.Down when !isControl:
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + arrowDistance);
                return true;
            case Key.PageUp when !isControl:
                scroll.PageUp();
                return true;
            case Key.PageDown when !isControl:
                scroll.PageDown();
                return true;
            case Key.Home:
                scroll.ScrollToTop();
                return true;
            case Key.End:
                JumpToEnd();
                return true;
            default:
                return false;
        }
    }
}

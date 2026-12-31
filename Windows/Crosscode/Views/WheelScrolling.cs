using System.Windows.Interop;

namespace Crosscode;

/// <summary>
/// Makes the mouse wheel work the way it does in a web browser. On its own, WPF stops the wheel at every
/// box that can scroll, also when that box is at its end, and moves far too much for a touchpad.
/// </summary>
internal static class WheelScrolling
{
    /// <summary>Windows sends the wheel in parts of this number. One step of a normal wheel is all of it.</summary>
    private const double OneStep = 120;
    private const double LineHeight = 24;
    private const double SidewaysStep = 60;

    public static void Improve(ScrollViewer scroll)
    {
        scroll.PreviewMouseWheel += Turn;
        ListenToSidewaysWheel(scroll);
    }

    /// <summary>
    /// The outer box hears of the wheel first. It gives the turn to the innermost box that can still move
    /// in this direction, and that can be itself.
    /// </summary>
    private static void Turn(object sender, MouseWheelEventArgs wheel)
    {
        var outermost = (ScrollViewer)sender;
        bool isSideways = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        DependencyObject? current = wheel.OriginalSource as DependencyObject;
        while (current is not null)
        {
            if (current is ScrollViewer scroll && Move(scroll, wheel.Delta, isSideways))
            {
                wheel.Handled = true;
                return;
            }
            if (current == outermost)
            {
                break;
            }
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        wheel.Handled = true;
        PassOn(outermost, wheel);
    }

    /// <summary>False when the box is already at its end, or has nothing to scroll.</summary>
    private static bool Move(ScrollViewer scroll, int delta, bool isSideways)
    {
        double steps = -delta / OneStep;
        if (isSideways)
        {
            return MoveSideways(scroll, steps);
        }
        bool canMove = delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight;
        if (!canMove)
        {
            return false;
        }
        // The user can set how far one step goes. A negative number means a whole page.
        int lines = SystemParameters.WheelScrollLines;
        double distance = lines < 0 ? scroll.ViewportHeight : lines * LineHeight;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + steps * distance);
        return true;
    }

    private static bool MoveSideways(ScrollViewer scroll, double steps)
    {
        bool canMove = steps < 0 ? scroll.HorizontalOffset > 0 : scroll.HorizontalOffset < scroll.ScrollableWidth;
        if (canMove)
        {
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + steps * SidewaysStep);
        }
        return canMove;
    }

    /// <summary>Lets the page around the box scroll instead.</summary>
    private static void PassOn(ScrollViewer scroll, MouseWheelEventArgs wheel)
    {
        if (VisualTreeHelper.GetParent(scroll) is UIElement parent)
        {
            parent.RaiseEvent(new MouseWheelEventArgs(wheel.MouseDevice, wheel.Timestamp, wheel.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent, Source = scroll
            });
        }
    }

    // MARK: Touchpads and wheels that also go sideways

    /// <summary>WPF does not know this message of Windows, so the window has to be asked for it.</summary>
    private static void ListenToSidewaysWheel(ScrollViewer scroll)
    {
        const int sidewaysWheelMessage = 0x020E;
        HwndSource? window = null;
        IntPtr Listen(IntPtr handle, int message, IntPtr wordParameter, IntPtr longParameter, ref bool isHandled)
        {
            if (message == sidewaysWheelMessage && scroll.IsMouseOver && scroll.ScrollableWidth > 0)
            {
                // The upper half of the number says how far the wheel turned.
                short delta = (short)((wordParameter.ToInt64() >> 16) & 0xFFFF);
                isHandled = MoveSideways(scroll, delta / OneStep);
            }
            return IntPtr.Zero;
        }
        void Stop()
        {
            window?.RemoveHook(Listen);
            window = null;
        }
        scroll.Loaded += (_, _) =>
        {
            Stop();
            window = PresentationSource.FromVisual(scroll) as HwndSource;
            window?.AddHook(Listen);
        };
        scroll.Unloaded += (_, _) => Stop();
    }
}

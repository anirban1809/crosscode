using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Crosscode;

/// <summary>
/// Draws the app's own top bar instead of the title bar of Windows. The window still moves,
/// snaps to the edges of the screen and shows the layouts of Windows 11, because this tells
/// Windows which part of the window does what a title bar and a Maximize button do.
/// </summary>
public static class WindowFrame
{
    public static readonly DependencyProperty MovesWindowProperty = DependencyProperty.RegisterAttached(
        "MovesWindow", typeof(bool), typeof(WindowFrame), new PropertyMetadata(false));

    private const int HitTestMessage = 0x0084;
    private const int NonClientMouseMove = 0x00A0;
    private const int NonClientButtonDown = 0x00A1;
    private const int NonClientButtonUp = 0x00A2;
    private const int NonClientMouseLeave = 0x02A2;
    private const int IsTitleBar = 2;
    private const int IsMaximizeButton = 9;
    private const int DarkModeSetting = 20;
    private const double ResizeEdge = 6;

    /// <summary>Marks a view that moves the window when it is dragged. Buttons in it still work.</summary>
    public static void SetMovesWindow(DependencyObject view, bool value) => view.SetValue(MovesWindowProperty, value);

    public static void Use(Window window, FrameworkElement maximizeButton, State<bool> isMaximizeHovered)
    {
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(ResizeEdge),
            // Keeps the shadow and the round corners that Windows draws.
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            UseAeroCaptionButtons = false
        });
        window.SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(window)!;
            // Hooks that are added last are asked first, so this comes before the one of WindowChrome.
            source.AddHook((IntPtr handle, int message, IntPtr first, IntPtr second, ref bool isHandled) =>
                Handle(window, maximizeButton, isMaximizeHovered, message, first, second, ref isHandled));
            UseDarkFrame(source.Handle);
            Theme.Changed += () => UseDarkFrame(source.Handle);
        };
    }

    private static IntPtr Handle(
        Window window, FrameworkElement maximizeButton, State<bool> isMaximizeHovered,
        int message, IntPtr first, IntPtr second, ref bool isHandled)
    {
        switch (message)
        {
            case HitTestMessage:
                int part = FindPart(window, maximizeButton, second);
                if (part == 0)
                {
                    return IntPtr.Zero;
                }
                isHandled = true;
                return part;

            case NonClientMouseMove:
                isMaximizeHovered.Value = first.ToInt32() == IsMaximizeButton;
                return IntPtr.Zero;

            case NonClientMouseLeave:
                isMaximizeHovered.Value = false;
                return IntPtr.Zero;

            case NonClientButtonDown when first.ToInt32() == IsMaximizeButton:
                // Windows would draw its own old button here.
                isHandled = true;
                return IntPtr.Zero;

            case NonClientButtonUp when first.ToInt32() == IsMaximizeButton:
                isHandled = true;
                ToggleMaximized(window);
                return IntPtr.Zero;

            default:
                return IntPtr.Zero;
        }
    }

    public static void ToggleMaximized(Window window)
    {
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    /// <summary>What Windows should do with the pointer at this place. Zero leaves the choice to others.</summary>
    private static int FindPart(Window window, FrameworkElement maximizeButton, IntPtr place)
    {
        // The two halves of the number are the distances from the left and the top of the screen.
        // They can be below zero on a second screen.
        long bits = place.ToInt64();
        var onScreen = new Point((short)(bits & 0xFFFF), (short)((bits >> 16) & 0xFFFF));
        Point inWindow = window.PointFromScreen(onScreen);
        bool isAtEdge = window.WindowState == WindowState.Normal && (
            inWindow.X < ResizeEdge || inWindow.Y < ResizeEdge
            || inWindow.X > window.ActualWidth - ResizeEdge || inWindow.Y > window.ActualHeight - ResizeEdge);
        if (isAtEdge)
        {
            return 0;
        }
        if (window.InputHitTest(inWindow) is not DependencyObject view)
        {
            return 0;
        }
        DependencyObject? current = view;
        while (current is not null)
        {
            if (ReferenceEquals(current, maximizeButton))
            {
                return IsMaximizeButton;
            }
            if (current is Control { Focusable: true } or System.Windows.Controls.Primitives.ButtonBase)
            {
                return 0;
            }
            if ((bool)current.GetValue(MovesWindowProperty))
            {
                return IsTitleBar;
            }
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return 0;
    }

    private static void UseDarkFrame(IntPtr handle)
    {
        int isDark = Theme.IsDark ? 1 : 0;
        // Older versions of Windows 10 don't know this setting. Their frame stays light.
        _ = DwmSetWindowAttribute(handle, DarkModeSetting, ref isDark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int setting, ref int value, int size);
}

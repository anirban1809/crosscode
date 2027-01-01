namespace Crosscode;

/// <summary>The sizes that the screens share, so that their edges line up.</summary>
public static class Layout
{
    public const double TopBarHeight = 56;
    /// <summary>The three buttons of the window, at its top right.</summary>
    public const double WindowButtonsWidth = 138;
    public const double WindowButtonsHeight = 34;
    /// <summary>Chats, pages and the message box all use this width.</summary>
    public const double ColumnWidth = 760;
    public const double ColumnMargin = 36;
    /// <summary>
    /// The empty space between two entries of a chat, such as a list of actions and a reply.
    /// It is too small for buttons, so those of a message are never in it.
    /// </summary>
    public const double MessageSpacing = 22;
    /// <summary>
    /// The space above a message of the user. It is larger, so that each question and its answer look like one part.
    /// </summary>
    public const double TurnSpacing = 32;
    /// <summary>The space between a message and what it is about, such as pictures or lines of code.</summary>
    public const double AttachmentSpacing = 8;
    /// <summary>The space above the button at the end of an answer. The button also has some space inside it.</summary>
    public const double AnswerActionsSpacing = 4;
    public const double SheetWidth = 540;
    public const double SheetMargin = 28;
    /// <summary>The space inside cards, and around the text in the changes.</summary>
    public const double CardMargin = 16;
    public const double SidePanelMargin = 24;

    // How round the corners are
    public const double RowCorner = 10;
    /// <summary>Also for blocks of code.</summary>
    public const double CardCorner = 14;
    public const double MessageBoxCorner = 24;

    public const double SidebarWidth = 290;
    public const double SmallestSidebarWidth = 230;
    public const double LargestSidebarWidth = 400;
    /// <summary>In a small window, the sidebar leaves more room for the chat.</summary>
    public const double LargestSidebarShare = 0.3;
    public const double ChangesWidth = 560;
    public const double SkillListWidth = 330;
    public const double SmallestSkillListWidth = 250;
    public const double LargestSkillListWidth = 440;
    public const double PluginPreviewWidth = 580;
    public const double CodeChatWidth = 440;
    public const double TerminalWidth = 480;
    public const double TerminalHeight = 260;
    public const double SmallestTerminalHeight = 120;
    /// <summary>Enough for the top bar, the message box and a few lines of the chat.</summary>
    public const double SmallestHeightAboveTerminal = 300;
    /// <summary>The bar of a terminal below. It is not at the top of the window, so it can be lower.</summary>
    public const double TerminalBarHeight = 40;
    /// <summary>The smallest width of a chat, the code or the changes when they share the window.</summary>
    public const double SmallestPartWidth = 340;
    public static readonly Size SmallestWindow = new(1000, 560);
}

/// <summary>
/// A bar at the top of the window. Dragging it moves the window. At the right edge of the
/// window it leaves room for the buttons that close and resize the window.
/// </summary>
public sealed class TopBar : Border
{
    private readonly Thickness normalPadding;

    /// <summary>The margins are the space at the left and right of the content.</summary>
    public TopBar(UIElement? content, double leftMargin = 0, double rightMargin = 0, double height = Layout.TopBarHeight)
    {
        normalPadding = new Thickness(leftMargin, 0, rightMargin, 0);
        Padding = normalPadding;
        Height = height;
        Child = content;
        Background = Brushes.Transparent;
        WindowFrame.SetMovesWindow(this, true);
        LayoutUpdated += (_, _) => LeaveRoomForWindowButtons();
    }

    private void LeaveRoomForWindowButtons()
    {
        if (!IsVisible || Window.GetWindow(this)?.Content is not FrameworkElement windowContent)
        {
            return;
        }
        Point topRight = TranslatePoint(new Point(ActualWidth, 0), windowContent);
        bool isUnderButtons = topRight.Y < Layout.WindowButtonsHeight;
        // The buttons keep their size when the content is zoomed.
        double distanceFromEdge = (windowContent.ActualWidth - topRight.X) / Zoom.Scale;
        double neededRoom = Layout.WindowButtonsWidth / Zoom.Scale - distanceFromEdge;
        double extraRoom = isUnderButtons ? Math.Max(neededRoom, 0) : 0;
        double right = Math.Max(normalPadding.Right, extraRoom + 8 * Math.Sign(extraRoom));
        if (Math.Abs(Padding.Right - right) > 0.5)
        {
            Padding = new Thickness(normalPadding.Left, 0, right, 0);
        }
    }
}

public static class Pages
{
    /// <summary>
    /// A page with a title, such as Projects or Settings. Pages that were opened from
    /// another page have a button to go back.
    /// </summary>
    public static FrameworkElement Page(
        string title, UIElement content, UIElement? titleButton = null, Action? onBack = null)
    {
        Button? backButton = null;
        if (onBack is not null)
        {
            backButton = Buttons.QuietIcon("chevron.left", "Back", onBack, 15, 2).Margin(-8, 0, 0, 0);
        }
        Stack titleRow = Ui.Row(8,
            backButton,
            Ui.Text(title, 24).Weight(FontWeights.SemiBold).Shrinks(),
            Ui.Spacer(),
            titleButton);
        titleRow.Height = 34;

        Stack page = Ui.Column(48, titleRow, content)
            .MaxWidth(Layout.ColumnWidth + Layout.ColumnMargin * 2);
        var margins = Ui.Box(page)
            .Padding(Layout.ColumnMargin, 20, Layout.ColumnMargin, 64)
            .MaxWidth(Layout.ColumnWidth + Layout.ColumnMargin * 2);
        return Ui.Column(0, new TopBar(null), Ui.Scroll(margins).Grows());
    }

    /// <summary>A sheet with a title above and its buttons below.</summary>
    public static FrameworkElement Sheet(string title, UIElement content, params UIElement?[] buttons)
    {
        return Ui.Box(
            Ui.Column(0,
                Ui.Paragraph(title, 17).Weight(FontWeights.SemiBold).Margin(Layout.SheetMargin, 26, Layout.SheetMargin, 0),
                Ui.Box(content).Padding(Layout.SheetMargin, 22, Layout.SheetMargin, 28),
                Ui.HorizontalLine(),
                Ui.Row(10, buttons).Margin(Layout.SheetMargin, 0).Sized(height: 72)))
            .Background(Theme.Window)
            .Sized(width: Layout.SheetWidth);
    }

    /// <summary>A background with a faint glow in one corner.</summary>
    public static FrameworkElement TintedBackground(ThemeColor color, bool isGlowAtTopRight)
    {
        // More than this makes gray text harder to read.
        const double strengthInLight = 0.11;
        const double strengthInDark = 0.09;
        const double reach = 0.9;

        var glow = new Border();
        void Draw()
        {
            Color tint = Theme.ColorOf(Theme.Tint);
            tint.A = (byte)(255 * (Theme.IsDark ? strengthInDark : strengthInLight));
            Color end = tint;
            end.A = 0;
            Point corner = isGlowAtTopRight ? new Point(glow.ActualWidth, 0) : new Point(0, glow.ActualHeight);
            double radius = Math.Max(glow.ActualWidth, glow.ActualHeight) * reach;
            glow.Background = new RadialGradientBrush(tint, end)
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = corner, GradientOrigin = corner, RadiusX = Math.Max(radius, 1), RadiusY = Math.Max(radius, 1)
            };
        }
        glow.SizeChanged += (_, _) => Draw();
        glow.Loaded += (_, _) => Theme.Changed += Draw;
        glow.Unloaded += (_, _) => Theme.Changed -= Draw;
        return Ui.Layers(Ui.Box(null).Background(color), glow).IgnoringClicks();
    }
}

/// <summary>The side of a line where the part with a changing size is.</summary>
public enum ResizedSide
{
    Left,
    Right,
    Below
}

/// <summary>The line between two parts of the window. Drag it to change their sizes.</summary>
public sealed class ResizableLine : Grid
{
    /// <summary>The line itself is too thin to grab.</summary>
    private const double GrabWidth = 9;

    /// <summary>
    /// The size is the width of the part, or its height when it is below the line.
    /// The range is asked for again at each drag, because it can depend on the size of the window.
    /// </summary>
    public ResizableLine(ResizedSide resizedSide, Bound<double> size, Func<(double Smallest, double Largest)> range)
    {
        bool isHorizontal = resizedSide == ResizedSide.Below;
        Children.Add(isHorizontal ? Ui.HorizontalLine() : Ui.VerticalLine());
        // The parts next to the line would otherwise cover the grab area.
        SetZIndex(this, 1);

        double overlap = -(GrabWidth - 1) / 2;
        var grabArea = new Border
        {
            Background = Brushes.Transparent,
            Cursor = isHorizontal ? Cursors.SizeNS : Cursors.SizeWE,
            Margin = isHorizontal ? new Thickness(0, overlap, 0, overlap) : new Thickness(overlap, 0, overlap, 0)
        };
        Children.Add(grabArea);

        double sizeAtStart = 0;
        double pointerAtStart = 0;
        double PointerPosition(MouseEventArgs mouse)
        {
            // Measured in the whole window, because the line moves along with the pointer.
            var root = (IInputElement)Window.GetWindow(this)!.Content;
            Point place = mouse.GetPosition(root);
            // At 200% zoom, two points in the window are one point in the layout.
            return (isHorizontal ? place.Y : place.X) / Zoom.Scale;
        }
        grabArea.MouseLeftButtonDown += (_, mouse) =>
        {
            (double smallest, double largest) = range();
            sizeAtStart = Math.Clamp(size.Value, smallest, Math.Max(largest, smallest));
            pointerAtStart = PointerPosition(mouse);
            grabArea.CaptureMouse();
            mouse.Handled = true;
        };
        grabArea.MouseMove += (_, mouse) =>
        {
            if (!grabArea.IsMouseCaptured)
            {
                return;
            }
            double distance = PointerPosition(mouse) - pointerAtStart;
            double change = resizedSide == ResizedSide.Left ? distance : -distance;
            (double smallest, double largest) = range();
            size.Value = Math.Clamp(sizeAtStart + change, smallest, Math.Max(largest, smallest));
        };
        grabArea.MouseLeftButtonUp += (_, _) => grabArea.ReleaseMouseCapture();
    }
}

/// <summary>Two parts next to each other. The user can change the width of the right one.</summary>
public sealed class SideBySide : Grid
{
    private readonly State<double> availableWidth = new(0);

    public SideBySide(UIElement left, Func<bool> isRightShown, Bound<double> rightWidth, Func<UIElement> makeRight)
    {
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The part must not draw over its neighbor when there is little room.
        ClipToBounds = true;
        SizeChanged += (_, change) => availableWidth.Value = change.NewSize.Width;

        Children.Add(left);
        Dynamic line = Dynamic.When(isRightShown, () => new ResizableLine(ResizedSide.Right, rightWidth, Range));
        SetColumn(line, 1);
        SetZIndex(line, 1);
        Children.Add(line);

        Dynamic right = Dynamic.When(isRightShown, makeRight);
        right.Watch(part =>
        {
            (double smallest, double largest) = Range();
            part.Width = Math.Clamp(rightWidth.Value, smallest, largest);
        });
        SetColumn(right, 2);
        Children.Add(right);
    }

    private (double Smallest, double Largest) Range()
    {
        double smallest = Layout.SmallestPartWidth;
        return (smallest, Math.Max(availableWidth.Value - smallest, smallest));
    }
}

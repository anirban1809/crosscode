using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Automation.Peers;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>
/// The text of one message. It can be selected and copied, but not changed.
///
/// It draws the text itself. The text boxes of WPF would lay out a whole message again for each word that
/// an agent adds, can't round the background of `code`, and scroll on their own.
/// </summary>
public sealed class MarkdownTextView : FrameworkElement
{
    /// <summary>Room for the background of `code` at the start of a line.</summary>
    public const double SideSpace = 4;

    private sealed record ShownText(string Text, double TextSize, FileNames? FileNames);

    private readonly MarkdownLayout layout = new(SideSpace);
    private readonly DrawingVisual selectionDrawing = new();
    private readonly Visual[] drawings;

    private MarkdownFormatter? formatter;
    private FormattedMarkdown message = new([]);
    private ShownText? latestText;
    private ShownText? shownText;
    private (bool IsDark, AppColorScheme Scheme) shownColors;

    /// <summary>Which part of the text is visible while it appears bit by bit.</summary>
    private TextReveal reveal = new();
    private bool isFollowingScreen;
    private double latestFrameSeconds;

    // The selection.
    private TextSpan selection = new(0, 0);
    /// <summary>What the user clicked first. The selection goes on from there.</summary>
    private TextSpan anchor = new(0, 0);
    /// <summary>The end of the selection that the arrow keys move.</summary>
    private int movingEnd;
    /// <summary>1 selects characters, 2 whole words, and 3 whole lines.</summary>
    private int clickCount = 1;
    /// <summary>True while the user drags to select. The text must stay the same until they let go.</summary>
    private bool isMouseDown;
    private readonly DispatcherTimer dragTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private Point? selectionBarPlace;
    private bool isPlacingPlanned;
    private TextSpan? linkWithTip;

    public MarkdownTextView()
    {
        drawings = [layout.Background, selectionDrawing, layout.Text];
        foreach (Visual drawing in drawings)
        {
            AddVisualChild(drawing);
        }
        Focusable = true;
        FocusVisualStyle = null;
        // Otherwise the Tab key would stop at every message on its way to the message box.
        KeyboardNavigation.SetIsTabStop(this, false);

        CommandBindings.Add(new CommandBinding(
            ApplicationCommands.Copy, (_, _) => CopySelection(), (_, question) => question.CanExecute = selection.Length > 0));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, _) => SelectAll()));
        this.RightClickMenu(MakeMenu);
        dragTimer.Tick += (_, _) => ScrollWhileDragging();
        Loaded += (_, _) => Appear();
        Unloaded += (_, _) => Disappear();
        IsVisibleChanged += (_, _) => FollowScreenIfNeeded();
    }

    /// <summary>True for a view that is only as wide as its text.</summary>
    public bool IsAsNarrowAsText { get; init; }
    public Func<bool> IsAnimated { get; init; } = () => false;
    public Action<ValueList<TextSpan>, string>? OnSelect { get; init; }
    /// <summary>Gets the top left corner of the options for the selected text, or null to hide them.</summary>
    public Action<Point?>? OnMoveSelectionBar { get; init; }
    /// <summary>Called when the user clicks the name of a file.</summary>
    public Action<FileLink>? OnOpenFile { get; init; }
    /// <summary>An empty view that lies over the link under the pointer, because a tip belongs to a view.</summary>
    internal FrameworkElement LinkMarker { get; } = new() { IsHitTestVisible = false };

    protected override int VisualChildrenCount => drawings.Length;
    protected override Visual GetVisualChild(int index) => drawings[index];

    private void Appear()
    {
        // WPF can report twice that a view has appeared.
        Theme.Changed -= UseNewColors;
        Theme.Changed += UseNewColors;
        if (shownText is not null && shownColors != CurrentColors())
        {
            UseNewColors();
        }
        FollowScreenIfNeeded();
        PlaceSelectionBarSoon();
    }

    private void Disappear()
    {
        Theme.Changed -= UseNewColors;
        dragTimer.Stop();
        StopFollowingScreen();
    }

    // MARK: Text

    public void Show(string text, double textSize, FileNames? fileNames)
    {
        latestText = new ShownText(text, textSize, fileNames);
        bool onlyLinksChanged = shownText is not null && shownText != latestText
            && shownText with { FileNames = fileNames } == latestText;
        if (onlyLinksChanged && IsLoaded)
        {
            // This happens to all messages of a chat at once. The window can go on in between.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowLatestText);
            return;
        }
        ShowLatestText();
    }

    private void ShowLatestText()
    {
        if (latestText is null || latestText == shownText || isMouseDown)
        {
            return;
        }
        bool canUseFormatter = shownText is not null && shownText.TextSize == latestText.TextSize
            && Equals(shownText.FileNames, latestText.FileNames);
        if (formatter is null || !canUseFormatter)
        {
            formatter = new MarkdownFormatter(latestText.TextSize, latestText.FileNames);
        }
        message = formatter.Update(latestText.Text);
        shownText = latestText;
        HideLinkTip();

        bool isAnimated = IsAnimated() && SystemParameters.ClientAreaAnimation && !App.Model.UsesSampleData;
        reveal = isAnimated ? reveal.ChangeLength(message.Length) : reveal.ShowAll(message.Length);
        // While an agent is still writing, the start stays the same, and so does the selection.
        selection = LimitToText(selection);
        InvalidateMeasure();
        FollowScreenIfNeeded();
    }

    private static (bool IsDark, AppColorScheme Scheme) CurrentColors()
    {
        return Watcher.WithoutWatching(() => (Theme.IsDark, AppSettings.ColorScheme));
    }

    private void UseNewColors()
    {
        layout.ForgetLines();
        InvalidateMeasure();
    }

    // MARK: Text that appears bit by bit

    private ValueList<TextRevealPart>? VisibleParts => reveal.IsFinished ? null : reveal.Parts;

    private double VisibleHeight => layout.HeightUpTo(reveal.IsFinished ? int.MaxValue : reveal.VisibleLength);

    /// <summary>Lets this view know about every picture that the screen shows, until all text is visible.</summary>
    private void FollowScreenIfNeeded()
    {
        if (reveal.IsFinished || !IsLoaded || !IsVisible)
        {
            StopFollowingScreen();
            return;
        }
        if (!isFollowingScreen)
        {
            isFollowingScreen = true;
            CompositionTarget.Rendering += ShowMoreText;
        }
    }

    /// <summary>WPF keeps this view alive as long as it listens, so it must stop when the view goes away.</summary>
    private void StopFollowingScreen()
    {
        if (isFollowingScreen)
        {
            isFollowingScreen = false;
            CompositionTarget.Rendering -= ShowMoreText;
        }
    }

    private void ShowMoreText(object? sender, EventArgs frame)
    {
        double seconds = ((RenderingEventArgs)frame).RenderingTime.TotalSeconds;
        if (seconds == latestFrameSeconds)
        {
            // WPF can ask more than once for the same picture.
            return;
        }
        latestFrameSeconds = seconds;
        double heightBefore = VisibleHeight;
        reveal = reveal.Advance(seconds);
        DrawText();
        if (VisibleHeight != heightBefore)
        {
            InvalidateMeasure();
        }
        FollowScreenIfNeeded();
    }

    private void DrawText()
    {
        layout.Draw(VisibleParts);
        shownColors = CurrentColors();
        // The box behind code is as tall as all of its lines, also those that are not visible yet.
        ClipToBounds = !reveal.IsFinished;
    }

    // MARK: Size

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? Layout.ColumnWidth : available.Width;
        if (layout.Update(message, width))
        {
            DrawText();
            DrawSelection();
            PlaceSelectionBarSoon();
        }
        double usedWidth = IsAsNarrowAsText ? Math.Min(layout.NeededWidth, width) : width;
        return new Size(usedWidth, Math.Ceiling(VisibleHeight));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo change)
    {
        base.OnRenderSizeChanged(change);
        PlaceSelectionBarSoon();
    }

    /// <summary>The mouse only finds a view where something is drawn, so this draws an invisible area.</summary>
    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }

    // MARK: Selection

    /// <summary>Shows a selection that the app has kept.</summary>
    public void ShowSelection(ValueList<TextSpan> ranges)
    {
        if (isMouseDown)
        {
            return;
        }
        TextSpan newSelection = LimitToText(ranges.IsEmpty ? new TextSpan(selection.Start, 0) : ranges[0]);
        if (newSelection != selection)
        {
            selection = newSelection;
            anchor = new TextSpan(newSelection.Start, 0);
            movingEnd = newSelection.End;
            DrawSelection();
        }
        PlaceSelectionBarSoon();
    }

    private TextSpan LimitToText(TextSpan span)
    {
        int start = Math.Clamp(span.Start, 0, message.Length);
        int end = Math.Clamp(span.End, start, message.Length);
        return new TextSpan(start, end - start);
    }

    private void DrawSelection()
    {
        // The same as in the text fields.
        const double opacity = 0.35;
        using DrawingContext drawing = selectionDrawing.RenderOpen();
        if (selection.Length > 0)
        {
            Brush brush = Theme.Brush(Theme.Good.WithOpacity(opacity));
            drawing.DrawGeometry(brush, null, layout.SelectionShape(selection));
        }
    }

    /// <summary>Selects from where the user started up to this part of the text.</summary>
    private void SelectTo(TextSpan part)
    {
        int start = Math.Min(anchor.Start, part.Start);
        int end = Math.Max(anchor.End, part.End);
        movingEnd = part.Start < anchor.Start ? part.Start : part.End;
        TextSpan newSelection = LimitToText(new TextSpan(start, end - start));
        if (newSelection != selection)
        {
            selection = newSelection;
            DrawSelection();
        }
    }

    private void ReportSelection()
    {
        ValueList<TextSpan> ranges = selection.Length > 0 ? [selection] : [];
        OnSelect?.Invoke(ranges, message.CopiedTextOf(selection));
        PlaceSelectionBarSoon();
    }

    private void SelectAll()
    {
        anchor = new TextSpan(0, 0);
        SelectTo(new TextSpan(message.Length, 0));
        ReportSelection();
    }

    private void CopySelection()
    {
        if (selection.Length > 0)
        {
            TextClipboard.Copy(message.CopiedTextOf(selection));
        }
    }

    // MARK: Mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs mouse)
    {
        base.OnMouseLeftButtonDown(mouse);
        mouse.Handled = true;
        Focus();
        HideLinkTip();
        // The options would be in the way while the user selects something else.
        MoveSelectionBar(null);
        isMouseDown = CaptureMouse();
        if (!isMouseDown)
        {
            return;
        }
        const int wholeLines = 3;
        clickCount = Math.Min(mouse.ClickCount, wholeLines);
        TextSpan clickedPart = PartAt(mouse.GetPosition(this));
        bool goesOn = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (!goesOn)
        {
            anchor = clickedPart;
        }
        SelectTo(clickedPart);
        dragTimer.Start();
    }

    /// <summary>What a click selects: nothing yet, a word, or a line.</summary>
    private TextSpan PartAt(Point point)
    {
        return clickCount switch
        {
            1 => new TextSpan(layout.PlaceAt(point), 0),
            2 => message.WordAt(layout.CharacterAt(point)),
            _ => message.LineAt(layout.CharacterAt(point))
        };
    }

    protected override void OnMouseMove(MouseEventArgs mouse)
    {
        base.OnMouseMove(mouse);
        Point point = mouse.GetPosition(this);
        if (isMouseDown)
        {
            SelectTo(PartAt(point));
            return;
        }
        var link = LinkAt(point);
        Cursor = link is null ? Cursors.IBeam : Cursors.Hand;
        ShowLinkTip(link);
    }

    protected override void OnMouseLeave(MouseEventArgs mouse)
    {
        base.OnMouseLeave(mouse);
        HideLinkTip();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs mouse)
    {
        base.OnMouseLeftButtonUp(mouse);
        if (!isMouseDown)
        {
            return;
        }
        mouse.Handled = true;
        bool isPlainClick = clickCount == 1 && selection.Length == 0 && Keyboard.Modifiers == ModifierKeys.None;
        // Looked up first, because letting go can show a newer version of the text.
        TextPiece? link = isPlainClick ? LinkAt(mouse.GetPosition(this))?.Piece : null;
        ReleaseMouseCapture();
        if (link is not null)
        {
            Open(link);
        }
    }

    /// <summary>The user let go of the mouse, or another window took it.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs mouse)
    {
        base.OnLostMouseCapture(mouse);
        if (!isMouseDown)
        {
            return;
        }
        isMouseDown = false;
        dragTimer.Stop();
        ReportSelection();
        ShowLatestText();
    }

    /// <summary>Scrolls the chat while the user drags past its top or bottom.</summary>
    private void ScrollWhileDragging()
    {
        if (!isMouseDown || FindScroller() is not { } scroller)
        {
            return;
        }
        const double speed = 0.3;
        double pointer = Mouse.GetPosition(scroller).Y;
        double distance = Math.Min(pointer, 0) + Math.Max(pointer - scroller.ViewportHeight, 0);
        if (distance != 0)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + distance * speed);
            SelectTo(PartAt(Mouse.GetPosition(this)));
        }
    }

    // MARK: Links

    private (TextPiece Piece, TextSpan Span)? LinkAt(Point point)
    {
        if (layout.LineAt(point) is not { } line)
        {
            return null;
        }
        if (message.LinkAt(line.CharacterAt(point.X)) is not { } link)
        {
            return null;
        }
        // The closest link can still be far away from the pointer.
        bool isOnLink = line.AreasOf(link.Span).Exists(area => area.Contains(point));
        return isOnLink ? link : null;
    }

    private void Open(TextPiece link)
    {
        if (link.FileLink is { } file)
        {
            OnOpenFile?.Invoke(file);
        }
        else if (link.Address is { } address)
        {
            WebLinks.Open(address);
        }
    }

    private void ShowLinkTip((TextPiece Piece, TextSpan Span)? link)
    {
        if (link is not { } shownLink)
        {
            HideLinkTip();
            return;
        }
        if (shownLink.Span == linkWithTip || layout.SelectedEdge(shownLink.Span, isFirst: false) is not { } area)
        {
            return;
        }
        linkWithTip = shownLink.Span;
        LinkMarker.Sized(area.Width, area.Height);
        Canvas.SetLeft(LinkMarker, area.X);
        Canvas.SetTop(LinkMarker, area.Y);
        App.Overlays.WaitToShowTip(LinkMarker, shownLink.Piece.LinkTip);
    }

    private void HideLinkTip()
    {
        if (linkWithTip is not null)
        {
            linkWithTip = null;
            App.Overlays.HideTip();
        }
    }

    private IReadOnlyList<MenuItem> MakeMenu()
    {
        List<MenuItem> items = [];
        TextPiece? link = IsMouseOver ? LinkAt(Mouse.GetPosition(this))?.Piece : null;
        if (link is not null)
        {
            bool isFile = link.FileLink is not null;
            items.Add(new MenuItem(isFile ? "Open file" : "Open link", () => Open(link)));
            items.Add(new MenuItem(isFile ? "Copy path" : "Copy link", () => TextClipboard.Copy(link.LinkTip)));
            items.Add(MenuItem.Line());
        }
        items.Add(new MenuItem("Copy", CopySelection) { Shortcut = "Ctrl+C", IsEnabled = selection.Length > 0 });
        items.Add(new MenuItem("Select all", () =>
        {
            Focus();
            SelectAll();
        }) { Shortcut = "Ctrl+A" });
        return items;
    }

    // MARK: Keyboard

    /// <summary>The arrow keys only change the selection together with Shift. Without it, they scroll the chat.</summary>
    protected override void OnKeyDown(KeyEventArgs key)
    {
        base.OnKeyDown(key);
        bool isShift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool isAlt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (key.Handled || isMouseDown || !isShift || isAlt)
        {
            return;
        }
        bool isControl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (NextPlace(key.Key, isControl) is not { } place)
        {
            return;
        }
        key.Handled = true;
        SelectTo(new TextSpan(place, 0));
        ReportSelection();
        ScrollTo(place);
    }

    /// <summary>Where a key moves the end of the selection. Null for all other keys.</summary>
    private int? NextPlace(Key key, bool isControl)
    {
        switch (key)
        {
            case Key.Left:
                return isControl ? PreviousWord(movingEnd) : PreviousCharacter(movingEnd);
            case Key.Right:
                return isControl ? NextWord(movingEnd) : NextCharacter(movingEnd);
            case Key.Up:
                return layout.PlaceNextTo(movingEnd, isBelow: false);
            case Key.Down:
                return layout.PlaceNextTo(movingEnd, isBelow: true);
            case Key.Home:
                return isControl ? 0 : layout.LineWith(movingEnd)?.Start;
            case Key.End:
                return isControl ? message.Length : layout.LineWith(movingEnd)?.End;
            default:
                return null;
        }
    }

    private int NextCharacter(int place)
    {
        int next = place;
        do
        {
            if (next >= message.Length)
            {
                return message.Length;
            }
            // Some characters, such as most emoji, take more than one place.
            next += StringInfo.GetNextTextElementLength(message.Text, next);
        }
        while (message.IsOnlySpace(next - 1));
        return next;
    }

    private int PreviousCharacter(int place)
    {
        int previous = place;
        do
        {
            if (previous <= 0)
            {
                return 0;
            }
            previous = StartOfCharacterBefore(previous);
        }
        while (message.IsOnlySpace(previous));
        return previous;
    }

    private int StartOfCharacterBefore(int place)
    {
        // Characters can only be read from the start, so this begins at the start of the line.
        int start = message.LineAt(place - 1).Start;
        int length = 0;
        while (start + length < place)
        {
            start += length;
            length = StringInfo.GetNextTextElementLength(message.Text, start);
        }
        return start;
    }

    private int NextWord(int place)
    {
        int next = place;
        while (next < message.Length && char.IsWhiteSpace(message.Text[next]))
        {
            next += 1;
        }
        return next < message.Length ? message.WordAt(next).End : message.Length;
    }

    private int PreviousWord(int place)
    {
        int previous = place;
        while (previous > 0 && char.IsWhiteSpace(message.Text[previous - 1]))
        {
            previous -= 1;
        }
        return previous > 0 ? message.WordAt(previous - 1).Start : 0;
    }

    private void ScrollTo(int place)
    {
        if (layout.LineWith(place) is not { } line || FindScroller() is not { } scroller)
        {
            return;
        }
        Rect visibleArea = VisibleAreaOfChat();
        double distance = Math.Min(line.Top - visibleArea.Top, 0) + Math.Max(line.Bottom - visibleArea.Bottom, 0);
        if (distance != 0)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + distance);
        }
    }

    // MARK: Options for the selected text

    /// <summary>The place depends on what is around this view, so it waits until everything has its place.</summary>
    private void PlaceSelectionBarSoon()
    {
        if (OnMoveSelectionBar is null || isPlacingPlanned || (selection.Length == 0 && selectionBarPlace is null))
        {
            return;
        }
        isPlacingPlanned = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            isPlacingPlanned = false;
            PlaceSelectionBar();
        });
    }

    private void PlaceSelectionBar()
    {
        if (isMouseDown || !IsLoaded)
        {
            return;
        }
        bool hasText = message.CopiedTextOf(selection).Trim().Length > 0;
        if (!hasText
            || layout.SelectedEdge(selection, isFirst: true) is not { } firstLine
            || layout.SelectedEdge(selection, isFirst: false) is not { } lastLine)
        {
            MoveSelectionBar(null);
            return;
        }
        MoveSelectionBar(SelectionBar.Place(firstLine, lastLine, VisibleAreaOfChat()));
    }

    private void MoveSelectionBar(Point? place)
    {
        if (place != selectionBarPlace)
        {
            selectionBarPlace = place;
            OnMoveSelectionBar?.Invoke(place);
        }
    }

    /// <summary>The part of the chat that is on screen. It also has the space around this message.</summary>
    private Rect VisibleAreaOfChat()
    {
        if (FindScroller() is not { } scroller)
        {
            return new Rect(RenderSize);
        }
        var viewport = new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight);
        return scroller.TransformToDescendant(this)?.TransformBounds(viewport) ?? new Rect(RenderSize);
    }

    private ScrollViewer? FindScroller()
    {
        DependencyObject? parent = VisualTreeHelper.GetParent(this);
        while (parent is not null and not ScrollViewer)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }
        return parent as ScrollViewer;
    }

    // MARK: Screen readers

    protected override AutomationPeer OnCreateAutomationPeer() => new Reader(this);

    private sealed class Reader(MarkdownTextView view) : FrameworkElementAutomationPeer(view)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetClassNameCore() => nameof(MarkdownTextView);

        protected override string GetNameCore()
        {
            FormattedMarkdown message = ((MarkdownTextView)Owner).message;
            return message.CopiedTextOf(new TextSpan(0, message.Length));
        }
    }
}

/// <summary>Opens links in the user's browser or mail app.</summary>
internal static class WebLinks
{
    /// <summary>
    /// An address in a message can be anything, also a program on this computer.
    /// Only websites and mail addresses are safe to open.
    /// </summary>
    public static void Open(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? link))
        {
            return;
        }
        bool isSafe = link.Scheme == Uri.UriSchemeHttp || link.Scheme == Uri.UriSchemeHttps
            || link.Scheme == Uri.UriSchemeMailto;
        if (!isSafe)
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            App.Model.ErrorMessage = "Windows could not open this link. Choose a standard browser in the settings "
                + $"of Windows, or copy the address:\n\n{address}";
        }
    }
}

internal static class TextClipboard
{
    /// <summary>False when another app is using the clipboard at this moment.</summary>
    public static bool Copy(string text)
    {
        // Some apps on Windows only know this kind of line break.
        string windowsText = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        try
        {
            Clipboard.SetDataObject(windowsText, copy: true);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }
}

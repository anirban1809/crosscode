using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>A menu or list that floats above the window's content.</summary>
public sealed record Popup
{
    /// <summary>The button that opened it. Null for a right-click menu, which opens at the pointer.</summary>
    public FrameworkElement? Opener { get; init; }
    /// <summary>The place of that button, or of the pointer.</summary>
    public required Rect Anchor { get; init; }
    public required double Width { get; init; }
    public bool OpensAbove { get; init; }
    public bool AlignsRight { get; init; }
    /// <summary>True for a list that helps while the user types. It only takes the keys that choose from it.</summary>
    public bool AllowsTyping { get; init; }
    /// <summary>The list scrolls when it is higher than this.</summary>
    public double MaxHeight { get; init; } = double.PositiveInfinity;
    /// <summary>
    /// True for a list with its own search field. It gets all keys, does its own scrolling, and
    /// is always as high as it can be, so that the field stays in its place while the user types.
    /// </summary>
    public bool HasSearchField { get; init; }
    public Action OnClose { get; init; } = () => { };
    public required UIElement Content { get; init; }
}

/// <summary>Asks the user to confirm something, or to type a name.</summary>
public sealed record Question
{
    public required string Title { get; init; }
    public string Message { get; init; } = "";
    /// <summary>Null means that there is nothing to type.</summary>
    public string? FieldLabel { get; init; }
    public string StartText { get; init; } = "";
    public required string ConfirmTitle { get; init; }
    public bool IsDestructive { get; init; }
    /// <summary>Another way to go on, shown next to the main one.</summary>
    public OtherChoice? OtherChoice { get; init; }
    /// <summary>Gets the text that was typed, or an empty one when there is no field.</summary>
    public required Action<string> OnConfirm { get; init; }
}

public sealed record OtherChoice(string Title, Action Action);

/// <summary>
/// Everything that floats above the window's content: menus, lists, tips and questions.
/// Only one menu or list is open at a time.
/// </summary>
public sealed class Overlays : Observable
{
    private const double Gap = 6;
    private const double WindowMargin = 12;
    private const double TipMaxWidth = 280;
    private static readonly TimeSpan TipDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>Covers the whole window, and lets clicks through where nothing is drawn.</summary>
    public Canvas Layer { get; } = new();

    private readonly List<(string Name, WeakReference<Action> Open, WeakReference<FrameworkElement> Button)> namedPopups = [];
    private readonly DispatcherTimer tipTimer = new() { Interval = TipDelay };
    private FrameworkElement? tipOwner;
    private string tipText = "";
    private Border? tipView;
    private Border? popupView;
    private IReadOnlyList<MenuItem> menuItems = [];
    private IInputElement? keyboardOwner;

    public Overlays()
    {
        tipTimer.Tick += (_, _) => ShowTip();
        Layer.SizeChanged += (_, _) => ClosePopup();
        Layer.LayoutUpdated += (_, _) => CloseIfOpenerMoved();
    }

    public Popup? Popup
    {
        get => Get(field);
        private set => Set(ref field, value);
    }

    public Guid? HighlightedItemId
    {
        get => Get(field);
        set => Set(ref field, value);
    }

    public Question? Question
    {
        get => Get(field);
        set => Set(ref field, value);
    }

    /// <summary>Rows behind a dialog must not open their menus.</summary>
    public bool IsShowingDialog { get; set; }

    // MARK: Opening and closing

    public void Open(Popup popup)
    {
        ClosePopup();
        HideTip();
        keyboardOwner = popup.HasSearchField ? Keyboard.FocusedElement : null;
        Popup = popup;
        popupView = MakeCard(popup);
        Layer.Children.Add(popupView);
        Place(popup, popupView);
    }

    public void OpenMenu(
        IReadOnlyList<MenuItem> items, FrameworkElement? opener, Rect? anchor = null, double width = 230,
        bool opensAbove = false, bool alignsRight = false, bool allowsTyping = false,
        double maxHeight = double.PositiveInfinity)
    {
        Open(new Popup
        {
            Opener = opener, Anchor = anchor ?? PlaceOf(opener!), Width = width, OpensAbove = opensAbove,
            AlignsRight = alignsRight, AllowsTyping = allowsTyping, MaxHeight = maxHeight,
            Content = Menus.List(items)
        });
        menuItems = items;
        if (allowsTyping)
        {
            // The Return key then chooses the best match right away.
            HighlightedItemId = items.FirstOrDefault(item => item.CanBeChosen)?.Id;
        }
    }

    public void ClosePopup()
    {
        Popup? closedPopup = Popup;
        if (closedPopup is null)
        {
            return;
        }
        Watching.StopEverythingIn(popupView);
        Layer.Children.Remove(popupView);
        popupView = null;
        Popup = null;
        menuItems = [];
        HighlightedItemId = null;
        if (keyboardOwner is not null)
        {
            // Lets the user go on typing where they were before the search field took the keyboard.
            Keyboard.Focus(keyboardOwner);
            keyboardOwner = null;
        }
        closedPopup.OnClose();
    }

    public void Choose(MenuItem item)
    {
        if (item.CanBeChosen)
        {
            ClosePopup();
            item.Action();
        }
    }

    /// <summary>Where a view is in the window, before zooming.</summary>
    public Rect PlaceOf(FrameworkElement view)
    {
        return view.TransformToVisual(Layer).TransformBounds(new Rect(view.RenderSize));
    }

    /// <summary>
    /// Opens the menu of the button with this name, without a click. Used for screenshots.
    /// </summary>
    public void OpenByName(string name)
    {
        foreach ((string buttonName, WeakReference<Action> open, WeakReference<FrameworkElement> button) in namedPopups)
        {
            bool isInWindow = button.TryGetTarget(out FrameworkElement? element) && element.IsVisible;
            if (buttonName == name && isInWindow && open.TryGetTarget(out Action? action))
            {
                action();
                return;
            }
        }
    }

    internal void RegisterPopupButton(string name, FrameworkElement button, Action open)
    {
        // The button keeps its action alive, and this list must not keep the button alive.
        button.Tag = open;
        namedPopups.RemoveAll(entry => !entry.Button.TryGetTarget(out _));
        namedPopups.Add((name, new WeakReference<Action>(open), new WeakReference<FrameworkElement>(button)));
    }

    /// <summary>Happens when the page scrolls. The menu would stay behind.</summary>
    private void CloseIfOpenerMoved()
    {
        const double smallestMove = 1;
        if (Popup is not { Opener: { } opener } popup)
        {
            return;
        }
        if (!opener.IsVisible || !opener.IsDescendantOf(Window.GetWindow(Layer)!))
        {
            WindowThread.Post(ClosePopup);
            return;
        }
        Rect place = PlaceOf(opener);
        bool hasMoved = Math.Abs(place.X - popup.Anchor.X) > smallestMove || Math.Abs(place.Y - popup.Anchor.Y) > smallestMove;
        if (hasMoved)
        {
            WindowThread.Post(ClosePopup);
        }
    }

    // MARK: Drawing the menu

    private static Border MakeCard(Popup popup)
    {
        const double cornerRadius = 14;
        UIElement content = popup.HasSearchField ? popup.Content : Ui.Scroll(popup.Content);
        // The clip keeps the corners of the content round as well.
        var clipped = new Border { Child = content };
        clipped.SizeChanged += (_, change) =>
            clipped.Clip = new RectangleGeometry(new Rect(change.NewSize), cornerRadius - 1, cornerRadius - 1);
        Border card = Ui.Box(clipped, cornerRadius).Background(Theme.Raised).Bordered().Sized(width: popup.Width);
        card.Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 8, Direction = 270, Opacity = 0.25 };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        return card;
    }

    /// <summary>
    /// The menu goes below its button, or above when there is more room there,
    /// and scrolls when it does not fit.
    /// </summary>
    private void Place(Popup popup, Border card)
    {
        card.Measure(new Size(popup.Width, double.PositiveInfinity));
        double wantedHeight = popup.HasSearchField ? popup.MaxHeight : Math.Min(card.DesiredSize.Height, popup.MaxHeight);
        double spaceBelow = Layer.ActualHeight - popup.Anchor.Bottom - Gap - WindowMargin;
        double spaceAbove = popup.Anchor.Top - Gap - WindowMargin;

        bool isAbove = wantedHeight > spaceBelow && spaceAbove > spaceBelow;
        if (popup.OpensAbove)
        {
            isAbove = wantedHeight <= spaceAbove || spaceAbove >= spaceBelow;
        }
        double height = Math.Min(wantedHeight, Math.Max(isAbove ? spaceAbove : spaceBelow, 0));
        card.Height = height;
        Canvas.SetTop(card, isAbove ? popup.Anchor.Top - Gap - height : popup.Anchor.Bottom + Gap);

        double wantedLeft = popup.AlignsRight ? popup.Anchor.Right - popup.Width : popup.Anchor.Left;
        double largestLeft = Layer.ActualWidth - popup.Width - WindowMargin;
        Canvas.SetLeft(card, Math.Max(Math.Min(wantedLeft, largestLeft), WindowMargin));
    }

    // MARK: Keyboard and mouse

    /// <summary>Looks at keys and clicks before the rest of the window gets them.</summary>
    public void StartListening(Window window)
    {
        window.PreviewKeyDown += (_, key) => key.Handled = HandleKey(key);
        window.PreviewMouseLeftButtonDown += (_, mouse) => mouse.Handled = ClosePopupAfterClick(mouse);
        window.PreviewMouseRightButtonUp += (_, mouse) => mouse.Handled = OpenMenuUnderPointer(mouse);
        window.Deactivated += (_, _) => ClosePopup();
    }

    /// <summary>A click next to an open menu only closes it. It does not press what is behind it.</summary>
    private bool ClosePopupAfterClick(MouseEventArgs mouse)
    {
        HideTip();
        if (Popup is null || popupView is null || popupView.IsMouseOver)
        {
            return false;
        }
        ClosePopup();
        return true;
    }

    private bool HandleKey(KeyEventArgs key)
    {
        HideTip();
        if (Popup is not { } popup)
        {
            return false;
        }
        bool isShortcut = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || key.Key == Key.System;
        // Such as Ctrl+V in a search field.
        bool isEditing = key.Key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.LeftCtrl or Key.RightCtrl;
        if (isShortcut)
        {
            if (!(popup.HasSearchField && isEditing) && key.Key is not (Key.LeftCtrl or Key.RightCtrl))
            {
                ClosePopup();
            }
            return false;
        }
        if (key.Key == Key.Escape)
        {
            ClosePopup();
            return true;
        }
        if (popup.HasSearchField)
        {
            return false;
        }
        switch (key.Key)
        {
            case Key.Down:
                MoveHighlight(1);
                return true;
            case Key.Up:
                MoveHighlight(-1);
                return true;
            case Key.Space when popup.AllowsTyping:
                return false;
            case Key.Return or Key.Space or Key.Tab:
                if (menuItems.FirstOrDefault(item => item.Id == HighlightedItemId) is { } chosenItem)
                {
                    Choose(chosenItem);
                }
                return true;
            default:
                // Any other open menu keeps all keys, so nothing is typed behind it.
                return !popup.AllowsTyping;
        }
    }

    private void MoveHighlight(int change)
    {
        List<MenuItem> choices = menuItems.Where(item => item.CanBeChosen).ToList();
        if (choices.Count == 0)
        {
            return;
        }
        int current = choices.FindIndex(item => item.Id == HighlightedItemId);
        int next = Math.Clamp(current + change, 0, choices.Count - 1);
        if (current < 0)
        {
            next = change > 0 ? 0 : choices.Count - 1;
        }
        HighlightedItemId = choices[next].Id;
        // The pointer does not do this, or the menu would move under it.
        Menus.ScrollTo(popupView, choices[next].Id);
    }

    private bool OpenMenuUnderPointer(MouseEventArgs mouse)
    {
        if (Popup is not null)
        {
            ClosePopup();
            return true;
        }
        if (IsShowingDialog || mouse.OriginalSource is not DependencyObject view)
        {
            return false;
        }
        DependencyObject? current = view;
        while (current is not null)
        {
            if (Menus.RightClickItems(current) is { } makeItems)
            {
                IReadOnlyList<MenuItem> items = makeItems();
                if (items.Count == 0)
                {
                    return false;
                }
                OpenMenu(items, opener: null, anchor: new Rect(mouse.GetPosition(Layer), new Size(0, 0)));
                return true;
            }
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    // MARK: Tips

    internal void WaitToShowTip(FrameworkElement owner, string text)
    {
        HideTip();
        if (text.Length > 0)
        {
            tipOwner = owner;
            tipText = text;
            tipTimer.Start();
        }
    }

    internal void HideTip()
    {
        tipTimer.Stop();
        tipOwner = null;
        if (tipView is not null)
        {
            Layer.Children.Remove(tipView);
            tipView = null;
        }
    }

    private void ShowTip()
    {
        tipTimer.Stop();
        if (tipOwner is not { IsVisible: true } owner || Popup is not null)
        {
            return;
        }
        Rect anchor = PlaceOf(owner);
        tipView = Ui.Box(Ui.Paragraph(tipText, 12, Theme.Ink), 8)
            .Background(Theme.Raised).Bordered().Padding(10, 7).MaxWidth(TipMaxWidth).IgnoringClicks();
        tipView.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.2 };
        Layer.Children.Add(tipView);
        tipView.Measure(new Size(TipMaxWidth, double.PositiveInfinity));
        Size size = tipView.DesiredSize;

        double below = anchor.Bottom + Gap;
        bool fitsBelow = below + size.Height + WindowMargin <= Layer.ActualHeight;
        Canvas.SetTop(tipView, fitsBelow ? below : anchor.Top - Gap - size.Height);
        double largestLeft = Layer.ActualWidth - size.Width - WindowMargin;
        Canvas.SetLeft(tipView, Math.Max(Math.Min(anchor.Left, largestLeft), WindowMargin));
    }
}

public static class Tips
{
    /// <summary>Shows a short explanation when the pointer rests here.</summary>
    public static T Tip<T>(this T view, string text) where T : FrameworkElement => view.Tip(() => text);

    /// <summary>For a text that can change. It is asked for when the pointer arrives.</summary>
    public static T Tip<T>(this T view, Func<string> text) where T : FrameworkElement
    {
        view.MouseEnter += (_, _) => App.Overlays.WaitToShowTip(view, text());
        view.MouseLeave += (_, _) => App.Overlays.HideTip();
        view.Unloaded += (_, _) => App.Overlays.HideTip();
        System.Windows.Automation.AutomationProperties.SetHelpText(view, Watcher.WithoutWatching(text));
        return view;
    }
}

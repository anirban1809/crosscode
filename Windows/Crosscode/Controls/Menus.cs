namespace Crosscode;

public enum MenuItemKind
{
    Choice,
    Heading,
    Line
}

/// <summary>One line in a menu.</summary>
public sealed record MenuItem
{
    public Guid Id { get; } = Guid.NewGuid();
    public MenuItemKind Kind { get; init; } = MenuItemKind.Choice;
    public string Title { get; init; } = "";
    public string Details { get; init; } = "";
    /// <summary>The keys that do the same, such as "Ctrl+S". Shown at the right.</summary>
    public string Shortcut { get; init; } = "";
    public bool IsChosen { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsDestructive { get; init; }
    public Action Action { get; init; } = () => { };

    public MenuItem()
    {
    }

    public MenuItem(string title, Action action)
    {
        Title = title;
        Action = action;
    }

    public bool CanBeChosen => Kind == MenuItemKind.Choice && IsEnabled;

    public static MenuItem Heading(string title) => new() { Kind = MenuItemKind.Heading, Title = title };
    public static MenuItem Line() => new() { Kind = MenuItemKind.Line };
}

/// <summary>Menus, and the buttons that open them.</summary>
public static class Menus
{
    private static readonly DependencyProperty RightClickItemsProperty = DependencyProperty.RegisterAttached(
        "RightClickItems", typeof(Func<IReadOnlyList<MenuItem>>), typeof(Menus));

    internal static UIElement List(IReadOnlyList<MenuItem> items)
    {
        Stack list = Ui.Column(2);
        foreach (MenuItem item in items)
        {
            list.Children.Add(Line(item));
        }
        return list.Margin(7, 7);
    }

    private static UIElement Line(MenuItem item)
    {
        switch (item.Kind)
        {
            case MenuItemKind.Heading:
                return Ui.Text(item.Title, 12, Theme.Faint)
                    .Align(vertical: VerticalAlignment.Center).Margin(10, 7, 10, 7);
            case MenuItemKind.Line:
                return Ui.HorizontalLine().Margin(0, 5);
            default:
                return Choice(item);
        }
    }

    private static UIElement Choice(MenuItem item)
    {
        const double height = 34;
        const double heightWithDetails = 50;
        bool hasDetails = item.Details.Length > 0;
        Stack texts = Ui.Column(2,
            Ui.Text(item.Title, 13.5, item.IsDestructive ? Theme.Bad : Theme.Ink),
            hasDetails ? Ui.Text(item.Details, 12.5, Theme.Soft) : null);
        Stack row = Ui.Row(10,
            texts.Grows(),
            item.Shortcut.Length > 0 ? Ui.Text(item.Shortcut, 12, Theme.Faint) : null,
            item.IsChosen ? Ui.Icon("checkmark", 13, 2) : null);
        Border background = Ui.Box(row, 8).Padding(10, 0).Sized(height: hasDetails ? heightWithDetails : height);
        background.Watch(box =>
        {
            bool isHighlighted = item.IsEnabled && App.Overlays.HighlightedItemId == item.Id;
            box.Background(isHighlighted ? Theme.Selected : Theme.Clear);
        });
        Button button = Buttons.Plain(background, () => App.Overlays.Choose(item)).Named(item.Title);
        button.IsEnabled = item.IsEnabled;
        // The arrow keys move the highlight, so the keyboard can stay where it is.
        button.Focusable = false;
        button.Tag = item.Id;
        button.MouseEnter += (_, _) => App.Overlays.HighlightedItemId = item.Id;
        button.MouseLeave += (_, _) => App.Overlays.HighlightedItemId = null;
        return button;
    }

    internal static void ScrollTo(DependencyObject? root, Guid itemId)
    {
        if (root is Button button && button.Tag is Guid id && id == itemId)
        {
            button.BringIntoView();
            return;
        }
        int childCount = root is null ? 0 : VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            ScrollTo(VisualTreeHelper.GetChild(root!, i), itemId);
        }
    }

    // MARK: Buttons that open something

    /// <summary>A button that opens a list or card of its own. The action gets the button, to place the popup.</summary>
    public static Button PopupButton(string name, UIElement label, Action<FrameworkElement> open, bool hasBorder = false)
    {
        Button button = null!;
        void Open() => open(button);
        button = hasBorder ? Buttons.Main(label, Open) : Buttons.Quiet(label, Open);
        App.Overlays.RegisterPopupButton(name, button, Open);
        return button.Named(name);
    }

    /// <summary>A button that opens a menu.</summary>
    public static Button MenuButton(
        string name, UIElement label, Func<IReadOnlyList<MenuItem>> items, double width = 230,
        bool hasBorder = false, bool opensAbove = false, bool alignsRight = false)
    {
        return PopupButton(name, label, button => App.Overlays.OpenMenu(
            items(), button, width: width, opensAbove: opensAbove, alignsRight: alignsRight), hasBorder);
    }

    /// <summary>The text on a menu button, with a small arrow. Null leaves out the icon, and an empty title the text.</summary>
    public static Stack Label(Func<string?> icon, Func<string> title)
    {
        Icon picture = Ui.Icon("circle", 14);
        picture.Watch(shown =>
        {
            string? name = icon();
            shown.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
            shown.Name = name ?? "circle";
        });
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        text.Watch(shown =>
        {
            shown.Text = title();
            shown.Visibility = shown.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        // Where there is no room for the title, there is none for the arrow either.
        Icon arrow = Ui.Icon("chevron.down", 10, 1.6).ShownWhen(() => title().Length > 0);
        return Ui.Row(6, picture, text.Shrinks(), arrow);
    }

    public static Stack Label(string title) => Label(() => null, () => title);

    /// <summary>A menu that shows the current choice on its button.</summary>
    public static Button ChoiceMenu<T>(
        string name, IReadOnlyList<T> choices, Bound<T> selection, Func<T, string> title,
        Func<T, string>? details = null, double width = 230)
    {
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items = [];
            foreach (T choice in choices)
            {
                items.Add(new MenuItem(title(choice), () => selection.Value = choice)
                {
                    Details = details is null ? "" : details(choice),
                    IsChosen = EqualityComparer<T>.Default.Equals(choice, selection.Value)
                });
            }
            return items;
        }
        Stack label = Label(() => null, () => title(selection.Value));
        return MenuButton(name, label, MakeItems, width, hasBorder: true, alignsRight: true);
    }

    // MARK: Right-click menus

    /// <summary>The items are asked for when the user right-clicks. No menu opens when there are none.</summary>
    public static T RightClickMenu<T>(this T view, Func<IReadOnlyList<MenuItem>> items) where T : FrameworkElement
    {
        view.SetValue(RightClickItemsProperty, items);
        // The Menu key and Shift+F10 open the same menu for people who don't use a mouse.
        view.ContextMenuOpening += (_, opening) => opening.Handled = true;
        view.KeyDown += (_, key) =>
        {
            bool isMenuKey = key.Key == Key.Apps
                || (key.Key == Key.System && key.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
            if (isMenuKey && items() is { Count: > 0 } menuItems)
            {
                key.Handled = true;
                App.Overlays.OpenMenu(menuItems, view);
            }
        };
        return view;
    }

    internal static Func<IReadOnlyList<MenuItem>>? RightClickItems(DependencyObject view)
    {
        return view.GetValue(RightClickItemsProperty) as Func<IReadOnlyList<MenuItem>>;
    }
}

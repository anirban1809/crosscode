namespace Crosscode;

/// <summary>
/// The commands that the Mac app has in its menu bar. Here they are in the menu at the top left,
/// and each one also has its keyboard shortcut.
/// </summary>
public static class AppCommands
{
    private const ModifierKeys Control = ModifierKeys.Control;
    private const ModifierKeys ControlShift = ModifierKeys.Control | ModifierKeys.Shift;

    /// <summary>A second key for the same command, such as the plus on the number pad, has no text.</summary>
    private sealed record Shortcut(Key Key, ModifierKeys Modifiers, Action Action);

    private static readonly List<Shortcut> Shortcuts =
    [
        new(Key.OemComma, Control, () => App.Model.OpenSettings()),
        new(Key.N, Control, () => App.Model.OpenNewSession()),
        new(Key.N, ControlShift, () => App.Model.Sheet = AppSheet.NewProject),
        new(Key.S, Control, () => App.Model.SaveOpenFile()),
        new(Key.W, Control, CloseFileOrWindow),
        new(Key.W, ControlShift, () => Application.Current.MainWindow?.Close()),
        new(Key.F, ControlShift, () => App.Model.SearchCode()),
        new(Key.F12, ModifierKeys.None, GoToDefinition),
        new(Key.Left, ModifierKeys.Alt, GoBack),
        new(Key.OemPlus, Control, () => Zoom.Change(Zoom.StepPercent)),
        new(Key.OemPlus, ControlShift, () => Zoom.Change(Zoom.StepPercent)),
        new(Key.Add, Control, () => Zoom.Change(Zoom.StepPercent)),
        new(Key.OemMinus, Control, () => Zoom.Change(-Zoom.StepPercent)),
        new(Key.Subtract, Control, () => Zoom.Change(-Zoom.StepPercent)),
        new(Key.D0, Control, Zoom.Reset),
        new(Key.NumPad0, Control, Zoom.Reset),
        new(Key.D1, Control, () => App.Model.ShowView(MainViewKind.Chat)),
        new(Key.D2, Control, () => App.Model.ShowView(MainViewKind.Code)),
        new(Key.Tab, Control, ShowNextFile),
        new(Key.Tab, ControlShift, ShowPreviousFile),
        new(Key.OemCloseBrackets, ControlShift, ShowNextFile),
        new(Key.OemOpenBrackets, ControlShift, ShowPreviousFile),
        new(Key.D, Control, () => App.Model.ShowOrHideChanges()),
        new(Key.J, Control, ShowOrHideTerminal)
    ];

    public static void AddShortcuts(Window window)
    {
        // Before the controls get the key, because a text field uses some of these itself.
        window.PreviewKeyDown += (_, key) =>
        {
            Key pressedKey = key.Key == Key.System ? key.SystemKey : key.Key;
            Shortcut? shortcut = Shortcuts.Find(entry => entry.Key == pressedKey && entry.Modifiers == Keyboard.Modifiers);
            if (shortcut is null || key.Handled || App.Overlays.IsShowingDialog || IsForTerminal(shortcut))
            {
                return;
            }
            key.Handled = true;
            shortcut.Action();
        };
    }

    /// <summary>
    /// Programs in the terminal use Ctrl with a letter themselves, such as Ctrl+D to end.
    /// On the Mac these keys never collide, because apps there use the Command key.
    /// </summary>
    private static bool IsForTerminal(Shortcut shortcut)
    {
        bool isLetter = shortcut.Key is >= Key.A and <= Key.Z;
        bool isAlt = shortcut.Modifiers == ModifierKeys.Alt;
        bool hasNoModifier = shortcut.Modifiers == ModifierKeys.None;
        bool isUsedByPrograms = (isLetter && shortcut.Modifiers == Control) || isAlt || hasNoModifier;
        return isUsedByPrograms && Keyboard.FocusedElement is TerminalView;
    }

    /// <summary>The button at the top left that opens the menu with all commands.</summary>
    public static Button MenuButton()
    {
        return Menus.MenuButton("Menu", Ui.Icon("line.3.horizontal", 16, 1.6), Items, width: 300).Tip("Menu");
    }

    private static List<MenuItem> Items()
    {
        AppModel model = App.Model;
        List<MenuItem> items =
        [
            new("New session", () => model.OpenNewSession()) { Shortcut = "Ctrl+N" },
            new("New project...", () => model.Sheet = AppSheet.NewProject) { Shortcut = "Ctrl+Shift+N" },
            new("Save", model.SaveOpenFile) { Shortcut = "Ctrl+S" },
            MenuItem.Line(),
            new("Search code", model.SearchCode) { Shortcut = "Ctrl+Shift+F" },
            new("Go to definition", GoToDefinition) { Shortcut = "F12", IsEnabled = model.IsShowingFile },
            new("Go back", GoBack) { Shortcut = "Alt+Left", IsEnabled = model.IsShowingFile },
            new("Next file", ShowNextFile) { Shortcut = "Ctrl+Tab", IsEnabled = model.IsShowingFile },
            new("Previous file", ShowPreviousFile) { Shortcut = "Ctrl+Shift+Tab", IsEnabled = model.IsShowingFile },
            MenuItem.Line(),
            new("Chat view", () => model.ShowView(MainViewKind.Chat)) { Shortcut = "Ctrl+1" },
            new("Editor view", () => model.ShowView(MainViewKind.Code)) { Shortcut = "Ctrl+2" },
            new("Show or hide changes", model.ShowOrHideChanges) { Shortcut = "Ctrl+D" },
            new("Show or hide terminal", ShowOrHideTerminal) { Shortcut = "Ctrl+J", IsEnabled = model.HasTerminal },
            new("Terminal on the right", () => model.Terminals.Move(TerminalPlace.Right)) { IsEnabled = model.HasTerminal },
            new("Terminal below", () => model.Terminals.Move(TerminalPlace.Below)) { IsEnabled = model.HasTerminal },
            MenuItem.Line(),
            new("Zoom in", () => Zoom.Change(Zoom.StepPercent)) { Shortcut = "Ctrl++" },
            new("Zoom out", () => Zoom.Change(-Zoom.StepPercent)) { Shortcut = "Ctrl+-" },
            new("Actual size", Zoom.Reset) { Shortcut = "Ctrl+0" },
            MenuItem.Line(),
            MenuItem.Heading("Appearance")
        ];
        foreach (Appearance appearance in Appearances.All)
        {
            items.Add(new MenuItem(appearance.Label(), () => AppSettings.Appearance = appearance)
            {
                IsChosen = AppSettings.Appearance == appearance
            });
        }
        items.Add(MenuItem.Heading("Color scheme"));
        foreach (AppColorScheme scheme in AppColorSchemes.All)
        {
            items.Add(new MenuItem(scheme.Label(), () => AppSettings.ColorScheme = scheme)
            {
                IsChosen = AppSettings.ColorScheme == scheme
            });
        }
        items.Add(MenuItem.Line());
        items.Add(new MenuItem("Settings...", model.OpenSettings) { Shortcut = "Ctrl+," });
        items.Add(new MenuItem("Quit", () => Application.Current.MainWindow?.Close()));
        return items;
    }

    /// <summary>Pages such as Settings have no terminal.</summary>
    private static void ShowOrHideTerminal()
    {
        if (App.Model.HasTerminal)
        {
            App.Model.Terminals.ShowOrHide();
        }
    }

    private static void GoToDefinition()
    {
        if (App.Model.IsShowingFile)
        {
            App.Model.Code.GoToDefinition(App.Model.Code.Cursor);
        }
    }

    private static void GoBack()
    {
        if (App.Model.IsShowingFile)
        {
            App.Model.Code.GoBack();
        }
    }

    /// <summary>Without an open file, this closes the window, as in other apps.</summary>
    private static void CloseFileOrWindow()
    {
        if (App.Model.IsShowingFile && App.Model.Code.OpenPath is { } path)
        {
            App.Model.Code.Close(path);
        }
        else
        {
            Application.Current.MainWindow?.Close();
        }
    }

    private static void ShowNextFile()
    {
        if (App.Model.IsShowingFile)
        {
            App.Model.Code.ShowNextTab();
        }
    }

    private static void ShowPreviousFile()
    {
        if (App.Model.IsShowingFile)
        {
            App.Model.Code.ShowPreviousTab();
        }
    }
}

using System.Windows.Documents;

namespace Crosscode;

/// <summary>Puts the terminal next to the chat or the code, on the right or below.</summary>
public sealed class TerminalSplit : View
{
    private static AppModel Model => App.Model;

    private readonly State<Size> space = new(new Size(0, 0));
    private readonly State<bool> isOnRight = new(false);

    public TerminalSplit(UIElement content)
    {
        var width = new Bound<double>(() => AppSettings.TerminalWidth, value => AppSettings.TerminalWidth = value);
        var height = new Bound<double>(() => AppSettings.TerminalHeight, value => AppSettings.TerminalHeight = value);

        // The content always stays in the first place, and only the terminal moves. Otherwise
        // the chat would scroll back to its last message.
        var parts = new Grid { ClipToBounds = true };
        parts.ColumnDefinitions.Add(new ColumnDefinition());
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        parts.RowDefinitions.Add(new RowDefinition());
        parts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        parts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        parts.SizeChanged += (_, change) => space.Value = change.NewSize;
        parts.Watch(_ => isOnRight.Value = Model.Terminals.Place == TerminalPlace.Right && HasRoomOnRight());
        parts.Children.Add(content);

        Dynamic line = Dynamic.Show(() => (IsShown(), isOnRight.Value), shown => shown switch
        {
            (true, true) => new ResizableLine(ResizedSide.Right, width, WidthRange),
            (true, false) => new ResizableLine(ResizedSide.Below, height, HeightRange),
            _ => null
        });
        line.Watch(view => Place(view, 1));
        Panel.SetZIndex(line, 1);
        parts.Children.Add(line);

        Dynamic panel = Dynamic.When(IsShown, () => new TerminalPanel(() => isOnRight.Value));
        panel.Watch(view =>
        {
            Place(view, 2);
            view.Width = isOnRight.Value ? Limited(width.Value, WidthRange()) : double.NaN;
            view.Height = isOnRight.Value ? double.NaN : Limited(height.Value, HeightRange());
        });
        parts.Children.Add(panel);
        Child = parts;
    }

    /// <summary>Waits until it is known how much room there is, so that the terminal starts in the right place.</summary>
    private bool IsShown() => Model.Terminals.IsShown && space.Value.Width > 0;

    private void Place(UIElement view, int position)
    {
        Grid.SetColumn(view, isOnRight.Value ? position : 0);
        Grid.SetRow(view, isOnRight.Value ? 0 : position);
    }

    private (double Smallest, double Largest) WidthRange()
    {
        return (Layout.SmallestPartWidth, space.Value.Width - ContentWidth());
    }

    private (double Smallest, double Largest) HeightRange()
    {
        double largest = space.Value.Height - Layout.SmallestHeightAboveTerminal;
        return (Layout.SmallestTerminalHeight, Math.Max(largest, Layout.SmallestTerminalHeight));
    }

    private static double Limited(double size, (double Smallest, double Largest) range)
    {
        return Math.Clamp(size, range.Smallest, Math.Max(range.Largest, range.Smallest));
    }

    /// <summary>In a small window with two parts already open, the terminal goes below them instead.</summary>
    private bool HasRoomOnRight() => space.Value.Width >= ContentWidth() + Layout.SmallestPartWidth;

    /// <summary>The smallest width of what is next to the terminal.</summary>
    private static double ContentWidth()
    {
        bool hasTwoParts = Model.View == MainViewKind.Code
            || (Model.IsShowingChanges && Model.SelectedSession is not null);
        return hasTwoParts ? 2 * Layout.SmallestPartWidth : Layout.SmallestPartWidth;
    }
}

/// <summary>The terminal with its title and buttons.</summary>
internal sealed class TerminalPanel : View
{
    private static AppModel Model => App.Model;

    private readonly State<TerminalSession> session = new(Watcher.WithoutWatching(() => Model.Terminal));
    private readonly TerminalView terminalView;

    public TerminalPanel(Func<bool> isOnRight)
    {
        // While an agent answers, the sessions change many times per second. This is the only place
        // that looks at them, so the rest only changes when there is another terminal to show.
        this.Watch(_ => session.Value = Model.Terminal);

        TerminalStore terminals = Model.Terminals;
        terminalView = new TerminalView(
            () => session.Value,
            () => AppSettings.TerminalTextSize,
            new Bound<bool>(() => terminals.IsFocusRequested, value => terminals.IsFocusRequested = value),
            AskToPaste,
            Model.TerminalKeyboardChanged);
        terminalView.RightClickMenu(MenuItems);

        // The user already chose the right side, but the window is too small for it.
        bool LacksRoom() => !isOnRight() && terminals.Place == TerminalPlace.Right;
        Stack parts = Ui.Column(0,
            Dynamic.Show(
                () => (IsOnRight: isOnRight(), LacksRoom: LacksRoom()),
                bar => MakeHeader(bar.IsOnRight, bar.LacksRoom)),
            Dynamic.When(isOnRight, () => Ui.HorizontalLine()),
            terminalView.Grows(),
            Dynamic.When(() => session.Value.HasEnded, MakeEndMessage));
        // No green glow here, so that the colors of programs stay easy to tell apart.
        Child = Ui.Box(parts).Background(Theme.Window);
    }

    // MARK: Title and buttons

    /// <summary>A session's own copy of a project has a folder name that means nothing to the user.</summary>
    private string Title()
    {
        if (session.Value.ProgramTitle.Length > 0)
        {
            return session.Value.ProgramTitle;
        }
        return Model.TerminalProject?.Name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Value.Folder));
    }

    private FrameworkElement MakeHeader(bool isOnRight, bool lacksRoom)
    {
        const double margin = 14;
        var title = new MiddleTrimmedText(Title, isOnRight ? 14.5 : 13);
        TextElement.SetFontWeight(title, FontWeights.SemiBold);
        // Letting clicks through means that a drag that starts on the text moves the window.
        Stack name = Ui.Row(8, Ui.Icon("terminal", 14).Foreground(Theme.Soft), title.Shrinks())
            .IgnoringClicks().Margin(0, 0, 12, 0);
        Button hideButton = Buttons.Quiet(Ui.Icon("xmark", 13, 1.8), () => Model.Terminals.IsShown = false)
            .Named("Hide the terminal").Tip("Hide. Programs keep running.");
        Stack content = Ui.Row(2, name.Shrinks(), Ui.Spacer(), MakePlaceButton(isOnRight, lacksRoom), hideButton);
        if (isOnRight)
        {
            // Only the bar at the top of the window acts as its title bar.
            return new TopBar(content, margin, margin);
        }
        return Ui.Box(content).Padding(margin, 0).Sized(height: Layout.TerminalBarHeight);
    }

    private static Border MakePlaceButton(bool isOnRight, bool lacksRoom)
    {
        TerminalPlace newPlace = isOnRight ? TerminalPlace.Below : TerminalPlace.Right;
        bool goesRight = newPlace == TerminalPlace.Right;
        string title = goesRight ? "Move to the right" : "Move below";
        if (lacksRoom)
        {
            title = "Make the window wider to have the terminal on the right";
        }
        string icon = goesRight ? "rectangle.righthalf.inset.filled" : "rectangle.bottomhalf.inset.filled";
        Button button = Buttons.Quiet(Ui.Icon(icon, 15), () => Model.Terminals.Move(newPlace)).Named(title);
        button.IsEnabled = !lacksRoom;
        // A button that can't be used does not notice the pointer, so the box around it shows the tip.
        return Ui.Box(button).Background(Theme.Clear).Tip(title);
    }

    private FrameworkElement MakeEndMessage()
    {
        TextBlock message = Ui.Paragraph("", 13);
        message.Watch(text =>
        {
            string? problem = session.Value.Problem;
            text.Text = problem ?? "The shell has ended.";
            text.Foreground(problem is null ? Theme.Soft : Theme.Bad);
        });
        Stack row = Ui.Row(12, message.Grows(), Buttons.Main("Start again", Restart));
        return Ui.Box(row).Padding(14, 10);
    }

    // MARK: Menu

    private List<MenuItem> MenuItems()
    {
        TerminalSession shownSession = session.Value;
        bool hasSelection = shownSession.Engine?.SelectedText() is not null;
        return
        [
            new("Copy", () => terminalView.Copy()) { Shortcut = "Ctrl+Shift+C", IsEnabled = hasSelection },
            new("Paste", terminalView.Paste) { Shortcut = "Ctrl+V", IsEnabled = !shownSession.HasEnded },
            new("Select all", () => shownSession.Engine?.SelectAll()) { Shortcut = "Ctrl+Shift+A" },
            new("Clear", () => WindowThread.Start(shownSession.Clear)) { Shortcut = "Ctrl+Shift+K" },
            MenuItem.Line(),
            new("Restart the shell", AskToRestart)
        ];
    }

    private void AskToPaste(string text)
    {
        TerminalSession askingSession = session.Value;
        App.Overlays.Question = new Question
        {
            Title = "Paste several lines?",
            Message = "The running program may run each line as a command right away.",
            ConfirmTitle = "Paste",
            OnConfirm = _ =>
            {
                askingSession.Paste(text, isAllowedToRunCommands: true);
                Model.Terminals.IsFocusRequested = true;
            }
        };
    }

    private void AskToRestart()
    {
        if (!session.Value.IsRunningProgram)
        {
            Restart();
            return;
        }
        App.Overlays.Question = new Question
        {
            Title = "Restart the shell?",
            Message = "The program that is running in it will stop.",
            ConfirmTitle = "Restart",
            IsDestructive = true,
            OnConfirm = _ => Restart()
        };
    }

    private void Restart()
    {
        session.Value.Restart();
        Model.Terminals.IsFocusRequested = true;
    }
}

/// <summary>Shows or hides the terminal. It is in the top bar of each chat.</summary>
public sealed class TerminalButton : View
{
    public TerminalButton()
    {
        TerminalStore terminals = App.Model.Terminals;
        string Title() => terminals.IsShown ? "Hide the terminal" : "Show the terminal";
        Child = Buttons.Quiet(Ui.Icon("terminal", 16), terminals.ShowOrHide)
            .Tip(Title)
            .Watch(button => button.Named(Title()));
    }
}

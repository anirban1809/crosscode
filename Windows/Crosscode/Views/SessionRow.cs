using System.Windows.Shapes;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>One session in a list. A click opens it.</summary>
public sealed class SessionRow : View
{
    /// <summary>The space that the row takes in a list.</summary>
    public const double RowHeight = 50;

    private const double SubSessionIndent = 20;

    private readonly Func<ChatSession> session;
    private readonly bool isSubSession;
    private readonly Func<IReadOnlyList<MenuItem>>? groupItems;

    private static AppModel Model => App.Model;

    /// <summary>
    /// A sub-session stands further to the right, below its main session. The group items are
    /// extra menu items, for a list that shows the user's groups.
    /// </summary>
    public SessionRow(
        Func<ChatSession> session, bool isSubSession = false, Func<IReadOnlyList<MenuItem>>? groupItems = null)
    {
        this.session = session;
        this.isSubSession = isSubSession;
        this.groupItems = groupItems;

        var isHovered = new State<bool>(false);
        Stack content = Ui.Row(10, MakeStatusMark(), Ui.Column(3, MakeTitleLine(), MakeSummaryLine()).Grows());
        content.VerticalAlignment = VerticalAlignment.Center;
        Border background = Ui.Box(content, 7).Padding(5, 0, 9, 0).Sized(height: RowHeight).TrackHover(isHovered);
        background.Watch(box =>
        {
            bool isSelected = Model.Page is AppPage.Session page && page.Id == session().Id;
            ThemeColor normalColor = isHovered.Value ? Theme.Hover : Theme.Clear;
            box.Background(isSelected ? Theme.Selected : normalColor);
        });

        Button button = Buttons.Plain(background, () => Model.OpenSession(session().Id));
        button.Tip(() => session().Title);
        button.RightClickMenu(MakeMenu);
        button.Watch(row => row.Named(SpokenName));
        button.Margin(isSubSession ? SubSessionIndent : 0, 0, 0, 0);
        Child = button;
    }

    // MARK: Parts

    /// <summary>A small mark that says whether a session needs the user.</summary>
    private Border MakeStatusMark()
    {
        // As high as the title, which puts the mark at the middle of its letters.
        const double titleHeight = 18;
        Dynamic mark = Dynamic.Show(() => Status, MakeMark);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Box(mark).Background(Theme.Clear).Sized(16, titleHeight)
            .Align(vertical: VerticalAlignment.Top).Tip(() => Status.Label());
    }

    private static FrameworkElement MakeMark(SessionStatus status)
    {
        const double size = 8;
        switch (status)
        {
            case SessionStatus.Working:
                return Inputs.Spinner(11);
            case SessionStatus.NeedsReview:
                return new Ellipse { Width = size, Height = size }.Fill(Theme.Accent);
            case SessionStatus.Stopped:
                return new Ellipse { Width = size, Height = size }.Fill(Theme.Bad);
            default:
                return new Ellipse { Width = size, Height = size }.Stroke(Theme.Border, 1.5);
        }
    }

    private Stack MakeTitleLine()
    {
        TextBlock title = Ui.Text("", 13).Watch(text => text.Text = session().Title);
        TextBlock age = Ui.Text("", 12, Theme.Faint).Watch(text => text.Text = AgeText(session().UpdatedAt));
        return Ui.Row(6, title.Grows(), age);
    }

    private Stack MakeSummaryLine()
    {
        TextBlock summary = Ui.Text("", 11.5, Theme.Soft).Watch(text => text.Text = Summary);
        // The list in the chat view only has chats, so there the icon would say nothing.
        Dynamic homeViewIcon = Dynamic.When(() => Model.View == MainViewKind.Code, () =>
        {
            MainViewKind homeView = Model.HomeViewOf(session());
            Icon icon = Ui.Icon(homeView.Icon(), 13).Foreground(Theme.Faint);
            return Ui.Box(icon).Background(Theme.Clear).Tip($"Opens in the {homeView.Label().ToLowerInvariant()} view");
        });
        return Ui.Row(6, summary.Grows(), homeViewIcon);
    }

    // MARK: What it says

    private string Summary => session().Summary(Model.VisibleActivityOf(session().Id));

    private SessionStatus Status => SessionStatuses.Of(session(), Model.IsWorking(session().Id));

    private string SpokenName
    {
        get
        {
            string kind = isSubSession ? "Sub-session, " : "";
            string homeView = Model.HomeViewOf(session()).Label().ToLowerInvariant();
            return $"{kind}{session().Title}, {Status.Label()}, {Summary}, {homeView} view";
        }
    }

    private static string AgeText(DateTimeOffset date)
    {
        TimeSpan age = MinuteClock.Now - date;
        if (age.TotalMinutes < 1)
        {
            return "now";
        }
        if (age.TotalHours < 1)
        {
            return $"{(int)age.TotalMinutes}m";
        }
        if (age.TotalDays < 1)
        {
            return $"{(int)age.TotalHours}h";
        }
        return $"{(int)age.TotalDays}d";
    }

    // MARK: Menu

    private List<MenuItem> MakeMenu()
    {
        List<MenuItem> items = [new MenuItem("Rename...", AskForName)];
        if (session().Workspace is { } workspace)
        {
            items.Add(new MenuItem("Show files in File Explorer", () => Model.ShowInExplorer(workspace)));
        }
        if (groupItems is not null)
        {
            items.Add(MenuItem.Line());
            items.AddRange(groupItems());
        }
        items.Add(MenuItem.Line());
        items.Add(new MenuItem("Remove from list", () => Model.RemoveFromList(session().Id)));
        return items;
    }

    private void AskForName()
    {
        // The row can show another version of the session by the time that the user answers.
        Guid sessionId = session().Id;
        App.Overlays.Question = new Question
        {
            Title = "Rename session", FieldLabel = "Name", StartText = session().Title, ConfirmTitle = "Save",
            OnConfirm = name => Model.RenameSession(sessionId, name)
        };
    }
}

/// <summary>Lets texts such as "5m" stay true while nothing else in the window changes.</summary>
internal static class MinuteClock
{
    private static readonly State<int> PassedMinutes = new(0);
    private static DispatcherTimer? timer;

    /// <summary>Views that read this are brought up to date every minute.</summary>
    public static DateTimeOffset Now
    {
        get
        {
            if (timer is null)
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                timer.Tick += (_, _) => PassedMinutes.Value += 1;
                timer.Start();
            }
            // Reading the value is what makes the view follow the clock.
            _ = PassedMinutes.Value;
            return DateTimeOffset.Now;
        }
    }
}

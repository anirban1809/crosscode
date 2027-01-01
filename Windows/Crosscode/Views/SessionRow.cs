using System.Windows.Shapes;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>One session in a list. A click opens it.</summary>
public sealed class SessionRow : View
{
    private const double OneLineHeight = 32;
    private const double TwoLinesHeight = 48;
    private const double SubSessionIndent = 20;

    private readonly Func<ChatSession> session;
    private readonly bool isSubSession;
    private readonly Func<IReadOnlyList<MenuItem>>? groupItems;

    private static AppModel Model => App.Model;

    /// <summary>
    /// A sub-session stands further to the right, below its main session. The group items are
    /// extra menu items, for a list that shows the user's groups. Below a heading, the title lines up
    /// with the one of the heading.
    /// </summary>
    public SessionRow(
        Func<ChatSession> session, bool isSubSession = false, Func<IReadOnlyList<MenuItem>>? groupItems = null,
        bool isBelowHeading = false)
    {
        this.session = session;
        this.isSubSession = isSubSession;
        this.groupItems = groupItems;

        var isHovered = new State<bool>(false);
        Dynamic summaryLine = Dynamic.When(() => HasSummary(Status), MakeSummaryLine);
        Stack content = Ui.Column(2, MakeTitleLine(), summaryLine).Align(vertical: VerticalAlignment.Center);
        Border background = Ui.Box(content, Layout.RowCorner)
            .Padding(isBelowHeading ? SidebarColumns.Title : 10, 0, 10, 0).TrackHover(isHovered);
        background.Watch(box => box.Height = HeightFor(Status));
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

    /// <summary>The space that the row takes in a list.</summary>
    public static double HeightFor(SessionStatus status) => HasSummary(status) ? TwoLinesHeight : OneLineHeight;

    /// <summary>
    /// A session that is done only has its title. The others say what is going on, or what they wait for.
    /// </summary>
    private static bool HasSummary(SessionStatus status) => status != SessionStatus.Quiet;

    // MARK: Parts

    /// <summary>A small mark that says whether a session needs the user.</summary>
    private Border MakeStatusMark()
    {
        const double size = 12;
        Dynamic mark = Dynamic.Show(() => Status, MakeMark);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Box(mark).Background(Theme.Clear).Sized(size, size).Tip(() => Status.Label());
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
        TextBlock title = Ui.Text("").Watch(text => text.Text = session().Title);
        Dynamic end = Dynamic.Show<bool>(
            () => HasSummary(Status),
            hasSummary => hasSummary ? MakeStatusMark() : Ui.Row(8, MakeHomeViewIcon(), MakeAge()));
        return Ui.Row(8, title.Grows(), end);
    }

    private TextBlock MakeAge()
    {
        return Ui.Text("", 12, Theme.Faint).Watch(text => text.Text = AgeText(session().UpdatedAt));
    }

    private Stack MakeSummaryLine()
    {
        TextBlock summary = Ui.Text("", 12, Theme.Soft).Watch(text => text.Text = Summary);
        return Ui.Row(8, summary.Grows(), MakeHomeViewIcon(), MakeAge());
    }

    /// <summary>The list in the chat view only has chats, so there the icon would say nothing.</summary>
    private Dynamic MakeHomeViewIcon()
    {
        return Dynamic.When(() => Model.View == MainViewKind.Code, () =>
        {
            MainViewKind homeView = Model.HomeViewOf(session());
            Icon icon = Ui.Icon(homeView.Icon(), 13).Foreground(Theme.Faint);
            return Ui.Box(icon).Background(Theme.Clear).Tip($"Opens in the {homeView.Label().ToLowerInvariant()} view");
        });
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

namespace Crosscode;

/// <summary>One line in the list of sessions. All heights are known, see SessionList for why.</summary>
internal abstract record SessionListRow(string Key, double Height)
{
    public sealed record Heading(string SectionId, string Title, SessionSectionKind Kind)
        : SessionListRow($"heading {SectionId}", HeadingTopMargin + HeadingHeight);

    public sealed record Session(ListedSession Listed, SessionStatus Status)
        : SessionListRow($"session {Listed.Id} {Listed.IsSubSession}", SessionRow.HeightFor(Status));

    /// <summary>Stands below the heading of a section without sessions.</summary>
    public sealed record NoSessions(string SectionId) : SessionListRow($"empty {SectionId}", NoSessionsHeight);

    public const double HeadingTopMargin = 8;
    public const double HeadingHeight = 32;
    private const double NoSessionsHeight = 28;
}

/// <summary>
/// The sessions in the sidebar of the chat view, in sections that the user can close.
/// Only the rows on screen have views, and empty space stands in for the others.
/// This keeps the window fast with hundreds of sessions.
/// </summary>
internal sealed class SessionList : View
{
    private const double RowSpacing = 3;
    private const double BottomMargin = 12;
    /// <summary>Rows this close to the edge are made already, so that scrolling and the Tab key find them.</summary>
    private const double ExtraHeight = 400;

    /// <summary>The rows that have views, and the height of the others.</summary>
    private sealed record ShownRows(ValueList<SessionListRow> Rows, double HeightAbove, double HeightBelow);

    private readonly ObservableMap<string, bool> collapsedSections;
    private readonly State<ValueList<SessionListRow>> allRows = new([]);
    private readonly State<ShownRows> shownRows = new(new ShownRows([], 0, 0));
    private readonly State<double> scrollPosition = new(0);
    private readonly State<double> visibleHeight = new(0);

    private static AppModel Model => App.Model;

    public SessionList(ObservableMap<string, bool> collapsedSections)
    {
        this.collapsedSections = collapsedSections;
        this.Watch(_ => allRows.Value = MakeRows());
        this.Watch(_ => shownRows.Value = FindShownRows());
        Child = Ui.Column(0, MakeTitle(), MakeList().Grows());
    }

    // MARK: Which rows there are

    private ValueList<SessionListRow> MakeRows()
    {
        List<SessionListRow> rows = [];
        foreach (SessionSection section in AppSettings.Grouping.MakeSections(Model.Library, Model.IsWorking))
        {
            rows.Add(new SessionListRow.Heading(section.Id, section.Title, section.Kind));
            if (collapsedSections[section.Id])
            {
                continue;
            }
            foreach (ListedSession listed in section.Sessions.WithSubSessionsBelowMainSessions())
            {
                SessionStatus status = SessionStatuses.Of(listed.Session, Model.IsWorking(listed.Session.Id));
                rows.Add(new SessionListRow.Session(listed, status));
            }
            if (section.Sessions.IsEmpty)
            {
                rows.Add(new SessionListRow.NoSessions(section.Id));
            }
        }
        return rows.ToValueList();
    }

    private ShownRows FindShownRows()
    {
        double firstPosition = scrollPosition.Value - ExtraHeight;
        double lastPosition = scrollPosition.Value + visibleHeight.Value + ExtraHeight;
        List<SessionListRow> rows = [];
        double heightAbove = 0;
        double heightBelow = 0;
        double top = 0;
        foreach (SessionListRow row in allRows.Value)
        {
            double height = row.Height + RowSpacing;
            double bottom = top + height;
            if (bottom < firstPosition)
            {
                heightAbove += height;
            }
            else if (top > lastPosition)
            {
                heightBelow += height;
            }
            else
            {
                rows.Add(row);
            }
            top = bottom;
        }
        return new ShownRows(rows.ToValueList(), heightAbove, heightBelow);
    }

    // MARK: Parts

    private Stack MakeTitle()
    {
        Button groupingMenu = Menus.MenuButton(
            "Group sessions by", Menus.Label(() => null, () => AppSettings.Grouping.Label()), MakeGroupingItems,
            alignsRight: true);
        return Ui.Row(0,
            Ui.Text("Sessions", 12.5, Theme.Faint).Grows(),
            groupingMenu.Tip("Choose how sessions are grouped"))
            .Margin(8, 20, 0, 0);
    }

    private List<MenuItem> MakeGroupingItems()
    {
        List<MenuItem> items = [MenuItem.Heading("Group by")];
        foreach (SessionGrouping option in SessionGroupings.All)
        {
            items.Add(new MenuItem(option.Label(), () => AppSettings.Grouping = option)
            {
                IsChosen = option == AppSettings.Grouping
            });
        }
        items.Add(MenuItem.Line());
        items.Add(new MenuItem("New group...", () => AskForNewGroup(sessionId: null)));
        return items;
    }

    private ScrollViewer MakeList()
    {
        TextBlock emptyText = Ui.Paragraph("Your sessions will show up here.", 13, Theme.Soft).Margin(8, 8)
            .ShownWhen(() => allRows.Value.IsEmpty);
        Border spaceAbove = new Border().Watch(space => space.Height = shownRows.Value.HeightAbove);
        Border spaceBelow = new Border().Watch(space => space.Height = shownRows.Value.HeightBelow);
        Stack rows = Ui.Column(0).ForEach(() => shownRows.Value.Rows, row => row.Key, MakeRow);

        ScrollViewer scroll = Ui.Scroll(
            Ui.Column(0, emptyText, spaceAbove, rows, spaceBelow).Margin(0, 0, 0, BottomMargin));
        scroll.ScrollChanged += (_, _) =>
        {
            scrollPosition.Value = scroll.VerticalOffset;
            visibleHeight.Value = scroll.ViewportHeight;
        };
        return scroll;
    }

    private UIElement MakeRow(State<SessionListRow> row)
    {
        UIElement content = row.Value switch
        {
            SessionListRow.Heading heading => MakeHeading(heading.SectionId, () => (SessionListRow.Heading)row.Value),
            SessionListRow.Session => MakeSessionRow(() => ((SessionListRow.Session)row.Value).Listed),
            _ => Ui.Text("No sessions yet", 13, Theme.Faint)
                .Align(vertical: VerticalAlignment.Center).Margin(SidebarColumns.Title, 0, 0, 0)
        };
        // A session gets a second line when it starts to work.
        return Ui.Box(content).Padding(0, 0, 0, RowSpacing).Watch(box => box.Height = row.Value.Height + RowSpacing);
    }

    private SessionRow MakeSessionRow(Func<ListedSession> listed)
    {
        return new SessionRow(
            () => listed().Session, listed().IsSubSession, () => MakeGroupItems(listed().Session), isBelowHeading: true);
    }

    // MARK: Headings

    private Border MakeHeading(string sectionId, Func<SessionListRow.Heading> heading)
    {
        // True while the pointer or the keyboard is here.
        var isInUse = new State<bool>(false);
        TextBlock title = Ui.Text("").Watch(text => text.Text = heading().Title);
        UIElement icon = MakeHeadingIcon(sectionId, heading, isInUse);
        Border label = Ui.Box(Ui.Row(SidebarColumns.Spacing, icon, title.Grows())).Background(Theme.Clear)
            .Sized(height: SessionListRow.HeadingHeight);
        Button toggle = Buttons.Plain(label, () => collapsedSections[sectionId] = !collapsedSections[sectionId]);
        toggle.Watch(button =>
        {
            string state = collapsedSections[sectionId] ? "closed" : "open";
            button.Named($"{heading().Title}, {state}");
        });

        Button? addButton = MakeAddButton(heading);
        addButton?.Watch(button => button.Opacity = isInUse.Value ? 1 : 0);
        Border box = Ui.Box(Ui.Row(0, toggle.Grows(), addButton)).Background(Theme.Clear)
            .Padding(SidebarColumns.Icon, 0, 0, 0).Margin(0, SessionListRow.HeadingTopMargin, 0, 0);
        void NoticeUse() => isInUse.Value = box.IsMouseOver || box.IsKeyboardFocusWithin;
        box.MouseEnter += (_, _) => NoticeUse();
        box.MouseLeave += (_, _) => NoticeUse();
        box.IsKeyboardFocusWithinChanged += (_, _) => NoticeUse();
        return box.RightClickMenu(() => MakeGroupMenu(heading()));
    }

    /// <summary>
    /// Projects and groups look like folders. The arrow shows up under the pointer, and stays for a closed one.
    /// </summary>
    private Border MakeHeadingIcon(string sectionId, Func<SessionListRow.Heading> heading, State<bool> isInUse)
    {
        const double folderSize = 18;
        const double arrowSize = 12;
        Icon icon = Ui.Icon("folder", folderSize).Foreground(Theme.Soft).Align(HorizontalAlignment.Center);
        icon.Watch(shown =>
        {
            bool isCollapsed = collapsedSections[sectionId];
            bool isFolder = heading().Kind is SessionSectionKind.Project or SessionSectionKind.Group;
            bool showsArrow = isInUse.Value || isCollapsed || !isFolder;
            string arrow = isCollapsed ? "chevron.right" : "chevron.down";
            shown.Name = showsArrow ? arrow : "folder";
            shown.Width = showsArrow ? arrowSize : folderSize;
            shown.Height = shown.Width;
        });
        return Ui.Box(icon).Sized(width: SidebarColumns.IconWidth);
    }

    /// <summary>
    /// Projects and the user's own groups have a button for a new session in them. Null for other sections.
    /// </summary>
    private static Button? MakeAddButton(Func<SessionListRow.Heading> heading)
    {
        Action? action = heading().Kind switch
        {
            SessionSectionKind.Project project => () => Model.OpenNewSession(projectId: project.Id),
            SessionSectionKind.Group group => () => Model.OpenNewSession(groupId: group.Id),
            _ => null
        };
        if (action is null)
        {
            return null;
        }
        const double iconSize = 15;
        string Name() => $"New session in {heading().Title}";
        return Buttons.Quiet(Ui.Icon("plus", iconSize, 1.4), action).Tip(Name).Watch(button => button.Named(Name()));
    }

    /// <summary>Only the user's own groups can be changed.</summary>
    private static List<MenuItem> MakeGroupMenu(SessionListRow.Heading heading)
    {
        if (heading.Kind is not SessionSectionKind.Group group)
        {
            return [];
        }
        return
        [
            new MenuItem("Rename group...", () => AskForGroupName(group.Id, heading.Title)),
            new MenuItem("Remove group", () => Model.RemoveGroup(group.Id))
        ];
    }

    // MARK: Groups

    /// <summary>The part of a session's menu that moves it to another group.</summary>
    private static List<MenuItem> MakeGroupItems(ChatSession session)
    {
        List<MenuItem> items = [MenuItem.Heading("Move to group")];
        foreach (SessionGroup group in Model.Library.Groups)
        {
            items.Add(new MenuItem(group.Name, () => Model.MoveToGroup(session.Id, group.Id))
            {
                IsChosen = session.GroupId == group.Id
            });
        }
        if (session.GroupId is not null)
        {
            items.Add(new MenuItem("No group", () => Model.MoveToGroup(session.Id, null)));
        }
        items.Add(new MenuItem("New group...", () => AskForNewGroup(session.Id)));
        return items;
    }

    /// <summary>The new group starts with this session in it, or empty when the id is null.</summary>
    private static void AskForNewGroup(Guid? sessionId)
    {
        AskForName("New group", currentName: "", name =>
        {
            Model.AddGroup(name, sessionId);
            // Otherwise the new group would not be visible.
            AppSettings.Grouping = SessionGrouping.Group;
        });
    }

    private static void AskForGroupName(Guid groupId, string currentName)
    {
        AskForName("Rename group", currentName, name => Model.RenameGroup(groupId, name));
    }

    private static void AskForName(string title, string currentName, Action<string> onSave)
    {
        App.Overlays.Question = new Question
        {
            Title = title, FieldLabel = "Name", StartText = currentName, ConfirmTitle = "Save", OnConfirm = onSave
        };
    }
}

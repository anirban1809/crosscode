namespace Crosscode;

/// <summary>The left part of the window: the pages, and the sessions or the files.</summary>
public sealed class SidebarView : View
{
    private const double SideMargin = 14;

    /// <summary>
    /// The sections that the user closed, by their id. They are kept here, so that they are still
    /// closed after a look at the other view or at Settings.
    /// </summary>
    private readonly ObservableMap<string, bool> collapsedSections = new();
    private readonly State<double> height = new(0);

    private static AppModel Model => App.Model;

    public SidebarView()
    {
        Dynamic navigation = Dynamic.Show(
            () => Model.IsShowingSettings,
            isShowingSettings => isShowingSettings ? MakeSettingsPages() : MakeMainPart());
        Child = Ui.Layers(
            Pages.TintedBackground(Theme.Sidebar, isGlowAtTopRight: false),
            Ui.Column(0, MakeTopBar(), navigation.Grows()).Margin(SideMargin, 0));
        SizeChanged += (_, change) => height.Value = change.NewSize.Height;
    }

    /// <summary>The Mac app has its round window buttons at the left of this bar. Here, the menu is there.</summary>
    private static TopBar MakeTopBar()
    {
        const double barHeight = 30;
        const double topMargin = 5;
        // Choosing the view that is already chosen goes back to it, for example from Settings.
        var shownView = new Bound<MainViewKind>(() => Model.View, Model.ShowView);
        FrameworkElement viewBar = Inputs.ChoiceBar(
            "View", MainViewKinds.All, shownView, view => view.Label(), barHeight);
        Stack content = Ui.Row(0, AppCommands.MenuButton(), Ui.Spacer(), viewBar);
        return new TopBar(content.Margin(0, topMargin).Align(vertical: VerticalAlignment.Top));
    }

    private Stack MakeMainPart()
    {
        Dynamic list = Dynamic.Show(
            () => Model.View, view => view == MainViewKind.Chat ? MakeChatPart() : new CodeList());
        UsageSection usage = new();
        usage.Watch(section =>
        {
            // In a small window, the usage of many agents must leave room for the sessions.
            const double largestShare = 0.5;
            section.MaxHeight = height.Value == 0 ? double.PositiveInfinity : height.Value * largestShare;
        });
        return Ui.Column(0,
            list.Grows(),
            usage,
            MakeButton("Settings", "gearshape", () => false, Model.OpenSettings).Margin(0, 0, 0, 10));
    }

    /// <summary>The pages of Settings. They take the place of the sessions or the files.</summary>
    private static Stack MakeSettingsPages()
    {
        Stack pages = Ui.Column(4);
        foreach (SettingsPage page in SettingsPages.All)
        {
            var place = new AppPage.Settings(page);
            pages.Children.Add(
                MakeButton(page.Label(), page.Icon(), () => Model.Page == place, () => Model.Page = place));
        }
        return Ui.Column(0,
            MakeButton("Back", "chevron.left", () => false, Model.CloseSettings),
            Ui.Text("Settings", 12.5, Theme.Faint).Margin(8, 20, 0, 8),
            pages);
    }

    private Stack MakeChatPart()
    {
        Stack pages = Ui.Column(4,
            MakeButton(
                "New session", "square.and.pencil", () => Model.Page is AppPage.NewSession,
                () => Model.OpenNewSession()),
            MakeButton("Projects", "folder", IsOnProjects, () => Model.Page = new AppPage.Projects()),
            MakeButton("Plugins", "puzzlepiece.extension", IsOnPlugins, Model.OpenPlugins));
        return Ui.Column(0, pages, new SessionList(collapsedSections).Grows());
    }

    private static bool IsOnProjects()
    {
        return Model.Page is AppPage.Projects or AppPage.Environment or AppPage.ImportProjects;
    }

    private static bool IsOnPlugins()
    {
        return Model.Page is AppPage.Plugins or AppPage.NewPlugin or AppPage.Plugin or AppPage.PluginInfo
            or AppPage.PluginDraft;
    }

    private static Button MakeButton(string title, string icon, Func<bool> isSelected, Action action)
    {
        var isHovered = new State<bool>(false);
        Stack content = Ui.Row(SidebarColumns.Spacing,
            Ui.Icon(icon, SidebarColumns.IconWidth).Foreground(Theme.Soft), Ui.Text(title).Grows());
        Border background = Ui.Box(content, Layout.RowCorner).Padding(SidebarColumns.Icon, 0).Sized(height: 32)
            .TrackHover(isHovered);
        background.Watch(box =>
        {
            ThemeColor normalColor = isHovered.Value ? Theme.Hover : Theme.Clear;
            box.Background(isSelected() ? Theme.Selected : normalColor);
        });
        return Buttons.Plain(background, action).Named(title);
    }
}

/// <summary>Where the icons and the titles in the sidebar start, so that they line up below each other.</summary>
internal static class SidebarColumns
{
    public const double Icon = 8;
    public const double IconWidth = 18;
    public const double Spacing = 10;
    public const double Title = Icon + IconWidth + Spacing;
}

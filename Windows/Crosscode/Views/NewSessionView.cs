namespace Crosscode;

/// <summary>The starting page: pick a project and an environment, then write the first message.</summary>
public sealed class NewSessionView : View
{
    private static AppModel Model => App.Model;

    public NewSessionView()
    {
        const double headingLineHeight = 36;
        const int maxHeadingLines = 2;

        TextBlock heading = Ui.Paragraph("", 28).Weight(FontWeights.Medium);
        heading.TextAlignment = TextAlignment.Center;
        heading.LineHeight = headingLineHeight;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.MaxHeight(headingLineHeight * maxHeadingLines).Watch(shown => shown.Text = Heading());

        Stack content = Ui.Column(24,
            heading,
            Dynamic.Show(() => Model.DeveloperTools.OfferedTool, tool => tool is null ? null : MakeMissingToolNote(tool)),
            Dynamic.Show(
                () => Model.Library.Projects.IsEmpty,
                hasNoProjects => hasNoProjects ? MakeNoProjects() : MakeMessageBox()));

        Grid page = new Grid()
            .MaxWidth(Layout.ColumnWidth)
            // The box looks best a bit above the middle.
            .Margin(Layout.ColumnMargin, Layout.TopBarHeight, Layout.ColumnMargin, Layout.TopBarHeight * 2);
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(content, 1);
        page.Children.Add(content);

        TopBar topBar = new(Ui.Row(0, Ui.Spacer(), new TerminalButton()), rightMargin: 14)
        {
            VerticalAlignment = VerticalAlignment.Top
        };
        Child = Ui.Layers(page, topBar);
        Model.ReadProjectLanguages();
        this.OnChange(() => CurrentProject()?.Folder, _ => Model.ReadProjectLanguages());
    }

    /// <summary>Offers to install git, or a language that the project uses.</summary>
    private static Border MakeMissingToolNote(DeveloperTool tool)
    {
        bool isGit = tool == DeveloperTool.Git;
        TextBlock text = Ui.Paragraph("", 13);
        text.Watch(shown => shown.Text = isGit
            ? "Crosscode needs Git to keep track of changes, and it is not on this computer."
            : $"{CurrentProject()?.Name ?? "This project"} uses {tool.Name}, which is not on this computer.");
        Button? hideButton = isGit
            ? null
            : Buttons.Main("Don't ask again", () => Model.DeveloperTools.HideOfferOf(tool));
        Button installButton = Buttons.Main("Install...", () => Model.OfferInstallation(tool))
            .Named($"Install {tool.Name}");
        return Ui.Box(Ui.Row(10, text.Margin(0, 0, 12, 0).Grows(), hideButton, installButton), Layout.CardCorner)
            .Padding(16, 10, 10, 10).Background(Theme.Note).Bordered(Theme.NoteLine);
    }

    private static string Heading()
    {
        if (Model.NewSession.Handoff?.Quote.SourceTitle is { } sourceTitle)
        {
            return $"New chat from \"{sourceTitle}\"";
        }
        return "What do you want to change?";
    }

    private static string Placeholder()
    {
        return Model.NewSession.Handoff is null
            ? "Describe a change, or ask about the code"
            : "Say what to do with the selected text";
    }

    private static Stack MakeNoProjects()
    {
        TextBlock text = Ui.Paragraph(
            "Add a project first. You can open a folder you already have, or start a new one.", 14, Theme.Soft);
        text.TextAlignment = TextAlignment.Center;
        Stack buttons = Ui.Row(10,
            Buttons.Main("Add a project", () => Model.Sheet = AppSheet.NewProject, isPrimary: true),
            Buttons.Main("Import from other agents", () => Model.Page = new AppPage.ImportProjects()));
        return Ui.Column(14, text, buttons.Align(HorizontalAlignment.Center));
    }

    private static Stack MakeMessageBox()
    {
        var composer = new Composer
        {
            Message = new Bound<string>(
                () => Model.NewSession.Message,
                message => Model.NewSession = Model.NewSession with { Message = message }),
            Images = new Bound<ValueList<DraftImage>>(
                () => Model.NewSession.Images,
                images => Model.NewSession = Model.NewSession with { Images = images }),
            Placeholder = Placeholder,
            Agent = () => Model.NewSessionAgent,
            Permissions = new PermissionChoice(
                () => Model.NewSessionMode, () => Model.NewSessionPermissionMode,
                mode => Model.NewSession = Model.NewSession with { PermissionMode = mode }),
            AttachedText = () => Model.NewSession.Handoff?.Quote,
            CanSend = () => CurrentProject() is not null && Model.IsAgentReady,
            MinLines = 3,
            OpensListsAbove = false,
            OnChooseAgent = agent => Model.NewSession = Model.NewSession with { Agent = agent },
            OnSend = () => Model.StartNewSession(),
            OnOpenPlugin = mention => Model.StartNewSession(mention),
            OnDetachText = () => Model.DiscardHandoff()
        };
        Stack menus = Ui.Row(10,
            // The names of these two are the only ones that can be long.
            MakeProjectMenu().Shrinks(),
            MakeEnvironmentMenu().Shrinks(),
            Ui.Spacer(),
            new BranchMenu(CurrentProject),
            new WorkPlaceMenu(CurrentProject));
        return Ui.Column(20, composer, menus.Margin(8, 0));
    }

    private static Project? CurrentProject() => Model.Project(Model.NewSession.ProjectId);

    private static WorkEnvironment? CurrentEnvironment()
    {
        Guid? environmentId = Model.NewSession.EnvironmentId;
        return CurrentProject()?.Environments.FirstOrDefault(environment => environment.Id == environmentId);
    }

    // MARK: Menus

    private static Button MakeProjectMenu()
    {
        Stack label = Menus.Label(() => "folder", () => CurrentProject()?.Name ?? "Choose a project");
        return Menus.MenuButton("Project", label, MakeProjectItems, width: 260);
    }

    private static List<MenuItem> MakeProjectItems()
    {
        List<MenuItem> items = [];
        Guid? chosenId = CurrentProject()?.Id;
        foreach (Project option in Model.Library.Projects)
        {
            items.Add(new MenuItem(option.Name, () => ChooseProject(option)) { IsChosen = option.Id == chosenId });
        }
        if (items.Count > 0)
        {
            items.Add(MenuItem.Line());
        }
        items.Add(new MenuItem("New project...", () => Model.Sheet = AppSheet.NewProject));
        return items;
    }

    private static void ChooseProject(Project project)
    {
        Model.NewSession = Model.NewSession with
        {
            ProjectId = project.Id, EnvironmentId = project.Environments.FirstOrDefault()?.Id
        };
    }

    private static Button MakeEnvironmentMenu()
    {
        Stack label = Menus.Label(() => "shippingbox", () => CurrentEnvironment()?.Name ?? "No environment");
        return Menus.MenuButton("Environment", label, MakeEnvironmentItems, width: 260)
            .EnabledWhen(() => CurrentProject() is not null);
    }

    private static List<MenuItem> MakeEnvironmentItems()
    {
        List<MenuItem> items = [];
        if (CurrentProject() is not { } project)
        {
            return items;
        }
        Guid? chosenId = CurrentEnvironment()?.Id;
        foreach (WorkEnvironment option in project.Environments)
        {
            items.Add(new MenuItem(option.Name, () => ChooseEnvironment(option.Id))
            {
                IsChosen = option.Id == chosenId
            });
        }
        items.Add(new MenuItem("No environment", () => ChooseEnvironment(null)) { IsChosen = chosenId is null });
        items.Add(MenuItem.Line());
        items.Add(new MenuItem("New environment...", () => Model.OpenEnvironment(null, project.Id)));
        return items;
    }

    private static void ChooseEnvironment(Guid? environmentId)
    {
        Model.NewSession = Model.NewSession with { EnvironmentId = environmentId };
    }
}

/// <summary>
/// Chooses whether the agent gets its own copy of the project, or changes the project folder itself.
/// This can't change later, because an agent only finds its conversation again in the same folder.
/// </summary>
public sealed class WorkPlaceMenu : View
{
    public const string MenuName = "Where the agent works";

    private readonly Func<Project?> project;

    public WorkPlaceMenu(Func<Project?> project, bool opensAbove = false, bool showsName = true)
    {
        this.project = project;
        Child = Dynamic.Show(() => project()?.UsesGit == false, isWithoutGit => isWithoutGit
            // A separate copy needs git, so there is nothing to choose.
            ? Ui.Text("Works in your project folder", 13, Theme.Soft).Margin(0, 0, 8, 0)
            : MakeMenu(opensAbove, showsName));
    }

    private static WorkPlace ChosenPlace => App.Model.NewSessionWorkPlace;

    private Border MakeMenu(bool opensAbove, bool showsName)
    {
        Stack label = Menus.Label(() => IconOf(ChosenPlace), () => showsName ? ChosenPlace.Label() : "");
        Button button = Menus.MenuButton(
            MenuName, label, MakeItems, width: 400, opensAbove: opensAbove, alignsRight: true);
        button.EnabledWhen(() => project() is not null);
        button.Shows(() => ChosenPlace, place => button.Named($"{MenuName}: {place.Label()}"));
        // A disabled button does not notice the pointer, so the place around it shows the tip.
        return Ui.Box(button).Tip(() => ChosenPlace.Explanation());
    }

    private List<MenuItem> MakeItems()
    {
        List<MenuItem> items = [];
        foreach (WorkPlace place in WorkPlaces.All)
        {
            items.Add(new MenuItem(place.Label(), () => App.Model.SetNewSessionWorkPlace(place, project()?.Id))
            {
                Details = place.Explanation(), IsChosen = place == ChosenPlace
            });
        }
        return items;
    }

    private static string IconOf(WorkPlace place)
    {
        return place == WorkPlace.SeparateCopy ? "square.on.square" : "folder";
    }
}

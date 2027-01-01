namespace Crosscode;

/// <summary>All projects. A click on one opens its environments.</summary>
public sealed class ProjectsView : View
{
    // The columns of a row. The environments line up with the name of the project.
    private const double IconSize = 38;
    private const double ColumnSpacing = 14;

    private static AppModel Model => App.Model;

    public ProjectsView()
    {
        Stack buttons = Ui.Row(8,
            Buttons.Main("Import", () => Model.Page = new AppPage.ImportProjects())
                .Tip("Add projects from Claude, Codex and other agents"),
            Buttons.Main("New project", () => Model.Sheet = AppSheet.NewProject, isPrimary: true));
        TextBlock emptyText = Ui.Paragraph(
            "Add a project, or import the ones you already use with other agents.", color: Theme.Soft)
            .ShownWhen(() => Model.Library.Projects.IsEmpty);
        Stack projects = Ui.Column(0).ForEach(() => Model.Library.Projects, project => project.Id, MakeProject);
        FrameworkElement lastLine = Ui.HorizontalLine().ShownWhen(() => !Model.Library.Projects.IsEmpty);
        Child = Pages.Page("Projects", Ui.Column(0, emptyText, projects, lastLine), buttons);
    }

    // MARK: Projects

    private static UIElement MakeProject(State<Project> project)
    {
        Guid projectId = project.Value.Id;
        string name = project.Value.Name;

        // As high as the row, so that a click above or below the texts counts too.
        Button toggle = Buttons.Plain(
            MakeInformation(project), () => Model.OpenProjects[projectId] = !Model.OpenProjects[projectId])
            .Align(vertical: VerticalAlignment.Stretch);
        toggle.Watch(button =>
        {
            string state = Model.OpenProjects[projectId] ? "open" : "closed";
            button.Named($"{name}, {EnvironmentsText(project.Value.Environments.Count)}, {state}");
        });
        Stack row = Ui.Row(ColumnSpacing,
            toggle.Grows(),
            PluginsView.MakeMoreButton(name, () => MakeMenu(project.Value)),
            Buttons.Main("New session", () => Model.OpenNewSession(projectId: projectId))
                .Named($"New session in {name}"));
        Dynamic environments = Dynamic.When(() => Model.OpenProjects[projectId], () => MakeEnvironments(project));
        return Ui.Column(0, Ui.HorizontalLine(), row.Sized(height: 74), environments);
    }

    private static Stack MakeInformation(State<Project> project)
    {
        Guid projectId = project.Value.Id;
        Border withoutGit = Ui.Box(new PluginTag("Without git"))
            .Tip("Agents work in this folder directly. One session at a time can change it.")
            .ShownWhen(() => !project.Value.UsesGit);
        TextBlock name = Ui.Text(project.Value.Name).Weight(FontWeights.Medium).Shrinks();
        TextBlock folder = Ui.Text(project.Value.Folder, color: Theme.Soft)
            .Align(HorizontalAlignment.Left).Tip(project.Value.Folder);

        TextBlock count = Ui.Text("", color: Theme.Faint)
            .Watch(text => text.Text = EnvironmentsText(project.Value.Environments.Count));
        Icon arrow = Ui.Icon("chevron.right", 12, 1.8).Foreground(Theme.Faint);
        arrow.Watch(icon => icon.Name = Model.OpenProjects[projectId] ? "chevron.down" : "chevron.right");
        return Ui.Row(ColumnSpacing,
            MakeIcon(),
            Ui.Column(5, Ui.Row(9, name, withoutGit), folder).Grows(),
            Ui.Row(7, count, arrow).Margin(12, 0, 0, 0));
    }

    /// <summary>Looks like the icon of a plugin, in the color that folders have in the editor.</summary>
    private static Border MakeIcon()
    {
        Icon picture = Ui.Icon("folder.fill", IconSize * 0.48)
            .Foreground(Theme.FolderIcon).Align(HorizontalAlignment.Center);
        return Ui.Box(picture, IconSize * 0.24).Background(Theme.FolderIcon.WithOpacity(0.15)).Sized(IconSize, IconSize);
    }

    private static MenuItem[] MakeMenu(Project project) =>
    [
        new MenuItem("Open in editor", () => Model.ShowCodeOf(project.Id)),
        new MenuItem("Show in File Explorer", () => Model.ShowInExplorer(project.Folder)),
        new MenuItem("New environment", () => AddEnvironment(project.Id))
    ];

    private static void AddEnvironment(Guid projectId)
    {
        // So that the user sees the new one after saving it.
        Model.OpenProjects[projectId] = true;
        Model.OpenEnvironment(null, projectId);
    }

    private static string EnvironmentsText(int count) => count switch
    {
        0 => "No environments",
        1 => "1 environment",
        _ => $"{count} environments"
    };

    // MARK: Environments

    private static UIElement MakeEnvironments(State<Project> project)
    {
        Guid projectId = project.Value.Id;
        Stack rows = Ui.Column(0).ForEach(
            () => project.Value.Environments, environment => environment.Id,
            environment => MakeEnvironment(projectId, environment));
        Button add = MakeSubRow(
                "plus", 40, Ui.Text("New environment", color: Theme.Soft), () => AddEnvironment(projectId))
            .Named($"New environment in {project.Value.Name}");
        return Ui.Column(0, rows, add).Margin(0, 0, 0, 12);
    }

    private static UIElement MakeEnvironment(Guid projectId, State<WorkEnvironment> environment)
    {
        TextBlock name = Ui.Text("").Watch(text => text.Text = environment.Value.Name);
        TextBlock command = Ui.Text("", 12.5, Theme.Soft)
            .Align(HorizontalAlignment.Left).Tip(() => environment.Value.CheckCommand);
        command.Watch(text =>
        {
            string checkCommand = environment.Value.CheckCommand;
            text.Text = checkCommand.Length == 0 ? "No check command" : checkCommand;
        });
        TextBlock variables = Ui.Text("", color: Theme.Faint)
            .Watch(text => text.Text = VariablesText(environment.Value.Variables.Count))
            .ShownWhen(() => !environment.Value.Variables.IsEmpty);
        Stack content = Ui.Row(12,
            Ui.Column(3, name, command).Grows(),
            Ui.Row(7, variables, Ui.Icon("chevron.right", 12, 1.8).Foreground(Theme.Faint)));

        Button button = MakeSubRow(
            "shippingbox", 52, content, () => Model.OpenEnvironment(environment.Value, projectId));
        button.Watch(row => row.Named($"{environment.Value.Name}. Edits this environment"));
        button.RightClickMenu(() =>
        [
            new MenuItem("Remove environment", () => Model.RemoveEnvironment(environment.Value.Id, projectId))
        ]);
        return button;
    }

    /// <summary>
    /// A row below a project. Its icon is below the one of the project, and its text below the project's name.
    /// </summary>
    private static Button MakeSubRow(string icon, double height, FrameworkElement content, Action onClick)
    {
        Border iconColumn = Ui.Box(
                Ui.Icon(icon, 15).Foreground(Theme.Soft)
                    .Align(HorizontalAlignment.Center, VerticalAlignment.Center))
            .Sized(width: IconSize);
        var isHovered = new State<bool>(false);
        Border background = Ui.Box(Ui.Row(ColumnSpacing, iconColumn, content.Grows()), Layout.RowCorner)
            .Padding(0, 0, 12, 0).Sized(height: height).TrackHover(isHovered);
        background.Watch(box => box.Background(isHovered.Value ? Theme.Hover : Theme.Clear));
        return Buttons.Plain(background, onClick);
    }

    private static string VariablesText(int count) => count == 1 ? "1 variable" : $"{count} variables";
}

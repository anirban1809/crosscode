namespace Crosscode;

/// <summary>All projects, each with its environments.</summary>
public sealed class ProjectsView : View
{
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
        Stack projects = Ui.Column(48).ForEach(() => Model.Library.Projects, project => project.Id, MakeProject);
        Child = Pages.Page("Projects", Ui.Column(0, emptyText, projects), buttons);
    }

    private static UIElement MakeProject(State<Project> project)
    {
        Guid projectId = project.Value.Id;
        string name = project.Value.Name;

        Border withoutGit = Ui.Box(Ui.Text("Without git", 12, Theme.Soft).Align(vertical: VerticalAlignment.Center), 10)
            .Background(Theme.Bubble).Padding(8, 0).Sized(height: 20)
            .Tip("Agents work in this folder directly. One session at a time can change it.")
            .ShownWhen(() => !project.Value.UsesGit);
        Stack texts = Ui.Column(5,
            Ui.Row(10, Ui.Text(name, 15).Weight(FontWeights.SemiBold).Shrinks(), withoutGit),
            Ui.Text(project.Value.Folder, color: Theme.Soft).Selectable().Align(HorizontalAlignment.Left));
        Stack titleRow = Ui.Row(8,
            texts.Grows(),
            Buttons.Main("Editor", () => Model.ShowCodeOf(projectId)).Named($"Open {name} in the editor"),
            Buttons.Main("New session", () => Model.OpenNewSession(projectId: projectId)));

        Stack environments = Ui.Column(0).ForEach(
            () => project.Value.Environments, environment => environment.Id,
            environment => MakeEnvironment(projectId, environment));
        return Ui.Column(0,
            titleRow.Margin(0, 0, 0, 18),
            environments,
            Ui.HorizontalLine(),
            Ui.Box(Buttons.Add("New environment", () => Model.OpenEnvironment(null, projectId))).Padding(0, 10, 0, 0));
    }

    private static UIElement MakeEnvironment(Guid projectId, State<WorkEnvironment> environment)
    {
        // The background reaches past the text, so the text stays in line with the title.
        const double overhang = 10;
        TextBlock name = Ui.Text("").Weight(FontWeights.Medium).Sized(width: 150)
            .Watch(text => text.Text = environment.Value.Name);
        TextBlock variables = Ui.Text("", color: Theme.Soft).Sized(width: 80)
            .Watch(text => text.Text = VariablesText(environment.Value.Variables.Count));
        variables.TextAlignment = TextAlignment.Right;
        Stack content = Ui.Row(14,
            name,
            MakeCheckCommand(environment).Grows(),
            variables,
            Ui.Icon("chevron.right", 13, 1.6).Foreground(Theme.Faint));

        var isHovered = new State<bool>(false);
        Border background = Ui.Box(content, 7).Padding(overhang, 0).Sized(height: 54).TrackHover(isHovered);
        background.Watch(box => box.Background(isHovered.Value ? Theme.Hover : Theme.Clear));
        Button button = Buttons.Plain(background, () => Model.OpenEnvironment(environment.Value, projectId));
        button.Watch(row => row.Named($"{environment.Value.Name}. Edits this environment"));
        button.RightClickMenu(() =>
        [
            new MenuItem("Remove environment", () => Model.RemoveEnvironment(environment.Value.Id, projectId))
        ]);
        return Ui.Column(0, Ui.HorizontalLine(), button.Margin(-overhang, 0));
    }

    private static Stack MakeCheckCommand(State<WorkEnvironment> environment)
    {
        bool HasCommand() => environment.Value.CheckCommand.Length > 0;
        return Ui.Row(7,
            Ui.Text("Check", color: Theme.Faint),
            Ui.Text("None", color: Theme.Faint).ShownWhen(() => !HasCommand()),
            Ui.CodeText("").Watch(text => text.Text = environment.Value.CheckCommand).ShownWhen(HasCommand).Shrinks());
    }

    private static string VariablesText(int count) => count switch
    {
        0 => "",
        1 => "1 variable",
        _ => $"{count} variables"
    };
}

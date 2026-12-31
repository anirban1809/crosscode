namespace Crosscode;

/// <summary>The page for one environment of a project: its commands and variables.</summary>
public sealed class EnvironmentView : View
{
    private const double FieldWidth = 400;

    private readonly Guid projectId;
    private readonly bool isNew;
    private readonly State<WorkEnvironment> environment;

    private static AppModel Model => App.Model;

    /// <summary>Without an environment, the page makes a new one.</summary>
    public EnvironmentView(Guid projectId, WorkEnvironment? environment)
    {
        this.projectId = projectId;
        isNew = environment is null;
        this.environment = new State<WorkEnvironment>(environment ?? new WorkEnvironment(""));

        TextBlock projectName = Ui.Text(Model.Project(projectId)?.Name ?? "", 14, Theme.Soft);
        Child = Pages.Page(
            isNew ? "New environment" : "Edit environment",
            Ui.Column(48, MakeGeneral(), MakeVariables(), MakeButtons()),
            projectName, Model.CloseEnvironment);
    }

    private SettingsSection MakeGeneral()
    {
        var name = new Bound<string>(
            () => environment.Value.Name, text => environment.Value = environment.Value with { Name = text });
        var checkCommand = new Bound<string>(
            () => environment.Value.CheckCommand,
            text => environment.Value = environment.Value with { CheckCommand = text });
        return new SettingsSection("General",
            new SettingsRow("Name", Inputs.Field("Name", "With test database", name).Sized(width: FieldWidth)),
            new SettingsRow(
                "Check command",
                Inputs.Field("Check command", "npm test", checkCommand, usesCodeFont: true).Sized(width: FieldWidth),
                "Runs after each change"));
    }

    // MARK: Variables

    private SettingsSection MakeVariables()
    {
        Stack variables = Ui.Column(12)
            .ForEach(() => environment.Value.Variables, variable => variable.Id, MakeVariable)
            .ShownWhen(() => !environment.Value.Variables.IsEmpty);
        Stack content = Ui.Column(12,
            Ui.Paragraph("Saved as plain text, so leave out passwords and keys.", color: Theme.Soft),
            variables,
            Buttons.Add("New variable", AddVariable));
        return new SettingsSection("Variables", content.Margin(0, 18, 0, 0));
    }

    private Stack MakeVariable(State<WorkEnvironmentVariable> variable)
    {
        var name = new Bound<string>(
            () => variable.Value.Name, text => ReplaceVariable(variable.Value with { Name = text }));
        var value = new Bound<string>(
            () => variable.Value.Value, text => ReplaceVariable(variable.Value with { Value = text }));
        Button removeButton = Buttons.QuietIcon(
            "xmark", "Remove this variable", () => RemoveVariable(variable.Value.Id), 15, 1.4);
        removeButton.Watch(button => button.Named($"Remove {variable.Value.Name}"));
        return Ui.Row(10,
            Inputs.Field("Variable name", "NAME", name, usesCodeFont: true).Sized(width: 240),
            Inputs.Field("Variable value", "value", value, usesCodeFont: true).Grows(),
            removeButton);
    }

    private void AddVariable()
    {
        ChangeVariables(variables => variables.Adding(new WorkEnvironmentVariable("", "")));
    }

    private void RemoveVariable(Guid id)
    {
        ChangeVariables(variables => variables.RemovingWhere(variable => variable.Id == id));
    }

    private void ReplaceVariable(WorkEnvironmentVariable newVariable)
    {
        ChangeVariables(variables =>
        {
            int? index = variables.IndexWhere(variable => variable.Id == newVariable.Id);
            return index is null ? variables : variables.Replacing(index.Value, newVariable);
        });
    }

    private void ChangeVariables(Func<ValueList<WorkEnvironmentVariable>, ValueList<WorkEnvironmentVariable>> change)
    {
        environment.Value = environment.Value with { Variables = change(environment.Value.Variables) };
    }

    // MARK: Buttons

    private Stack MakeButtons()
    {
        Button? removeButton = isNew ? null : Buttons.Main("Remove environment", Remove);
        Button saveButton = Buttons.Main("Save", Save, isPrimary: true).PressedByReturn()
            .EnabledWhen(() => environment.Value.Name.Trim().Length > 0);
        return Ui.Column(20,
            Ui.HorizontalLine(),
            Ui.Row(10,
                removeButton,
                Ui.Spacer(),
                Buttons.Main("Cancel", Model.CloseEnvironment).PressedByEscape(),
                saveButton));
    }

    private void Remove()
    {
        Model.RemoveEnvironment(environment.Value.Id, projectId);
        Model.CloseEnvironment();
    }

    private void Save()
    {
        Model.SaveEnvironment(environment.Value, projectId);
        if (isNew && Model.NewSession.ProjectId == projectId)
        {
            Model.NewSession = Model.NewSession with { EnvironmentId = environment.Value.Id };
        }
        Model.CloseEnvironment();
    }
}

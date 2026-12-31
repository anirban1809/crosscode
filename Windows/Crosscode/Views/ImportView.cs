namespace Crosscode;

/// <summary>Lists the projects that other agents on this computer already know, so the user can add them.</summary>
public sealed class ImportView : View
{
    /// <summary>Null while Crosscode is looking.</summary>
    private readonly State<ValueList<FoundProject>?> foundProjects = new(null);
    /// <summary>True for the projects that will be imported, by their id.</summary>
    private readonly ObservableMap<string, bool> chosenIds = new();
    private readonly State<string> searchText = new("");
    /// <summary>Null means: show the projects of all agents.</summary>
    private readonly State<FoundProjectSource?> shownSource = new(null);
    private readonly State<bool> includesVariables = new(false);
    private readonly CancellationTokenSource search = new();

    private static AppModel Model => App.Model;

    public ImportView()
    {
        TextBlock explanation = Ui.Paragraph(
            "Projects you already use with other agents. Importing only adds them to Crosscode's list. "
            + "Nothing in the folders changes.", color: Theme.Soft);
        Dynamic result = Dynamic.Show(
            () => foundProjects.Value, found => found is null ? MakeWaiting() : MakeResult(found));
        FrameworkElement page = Pages.Page(
            "Import projects", Ui.Column(20, explanation, result), onBack: () => Model.Page = new AppPage.Projects());
        Dynamic footer = Dynamic.When(
            () => foundProjects.Value is { IsEmpty: false }, () => Ui.Column(0, Ui.HorizontalLine(), MakeFooter()));
        Child = Ui.Column(0, page.Grows(), footer);

        Unloaded += (_, _) => search.Cancel();
        WindowThread.Start(async () => foundProjects.Value = await Model.FindProjectsToImport(search.Token));
    }

    private static UIElement MakeWaiting()
    {
        return Ui.Row(10, Inputs.Spinner(), Ui.Text("Looking for projects", color: Theme.Soft));
    }

    // MARK: List

    private UIElement MakeResult(ValueList<FoundProject> projects)
    {
        if (projects.IsEmpty)
        {
            return Ui.Text("Crosscode found no other projects.");
        }
        Button selectButton = ChangingButton.Make(
            () => AreAllShownChosen ? "Select none" : "Select all", ChooseAllOrNone)
            .EnabledWhen(() => ShownProjects().Count > 0);
        Stack tools = Ui.Row(10,
            Inputs.Field("Search", "Search by name or folder", searchText.Bind()).Grows(),
            MakeSourceMenu(projects),
            selectButton);
        Stack rows = Ui.Column(0).ForEach(ShownProjects, found => found.Id, MakeRow);
        TextBlock noMatch = Ui.Text("No project matches.", color: Theme.Soft)
            .ShownWhen(() => ShownProjects().Count == 0);
        return Ui.Column(20, tools, Ui.Column(0, rows, Ui.HorizontalLine()), noMatch);
    }

    private Button MakeSourceMenu(ValueList<FoundProject> projects)
    {
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items =
            [
                new MenuItem("All agents", () => shownSource.Value = null) { IsChosen = shownSource.Value is null }
            ];
            foreach (FoundProjectSource source in FoundProjectSources.All)
            {
                int count = projects.Count(found => found.Sources.Contains(source));
                // Only offers the agents that have projects.
                if (count > 0)
                {
                    items.Add(new MenuItem($"{source.RawValue()} ({count})", () => shownSource.Value = source)
                    {
                        IsChosen = shownSource.Value == source
                    });
                }
            }
            return items;
        }
        Stack label = Menus.Label(() => null, () => shownSource.Value?.RawValue() ?? "All agents");
        return Menus.MenuButton("Show projects from", label, MakeItems, hasBorder: true, alignsRight: true);
    }

    private List<FoundProject> ShownProjects()
    {
        string search = searchText.Value.Trim();
        List<FoundProject> shown = [];
        foreach (FoundProject found in foundProjects.Value ?? [])
        {
            bool isFromSource = shownSource.Value is not { } source || found.Sources.Contains(source);
            bool matches = search.Length == 0 || found.Project.Folder.ContainsIgnoringCase(search);
            if (isFromSource && matches)
            {
                shown.Add(found);
            }
        }
        return shown;
    }

    private UIElement MakeRow(State<FoundProject> row)
    {
        // The background reaches past the text, so the text stays in line with the title.
        const double overhang = 10;
        const double smallSize = 12.5;
        FoundProject found = row.Value;
        var folder = new MiddleTrimmedText(() => found.Project.Folder, smallSize, Theme.Soft);
        Stack project = Ui.Column(4, Ui.Text(found.Project.Name).Weight(FontWeights.Medium), folder);
        string sources = string.Join(", ", found.Sources.Select(source => source.RawValue()));
        Stack details = Ui.Column(4,
            Ui.Text(sources, smallSize).Align(HorizontalAlignment.Right),
            Ui.Text(DetailsOf(found), smallSize, Theme.Soft).Align(HorizontalAlignment.Right));
        Stack content = Ui.Row(14, Inputs.CheckMark(() => chosenIds[found.Id]), project.Grows(), details);

        var isHovered = new State<bool>(false);
        Border background = Ui.Box(content, 7).Padding(overhang, 0).Sized(height: 62).TrackHover(isHovered);
        background.Watch(box => box.Background(isHovered.Value ? Theme.Hover : Theme.Clear));
        Button button = Buttons.Plain(background, () => chosenIds[found.Id] = !chosenIds[found.Id]);
        button.Watch(shown =>
        {
            string state = chosenIds[found.Id] ? "selected" : "not selected";
            shown.Named($"{found.Project.Name}, {state}");
        });
        return Ui.Column(0, Ui.HorizontalLine(), button.Margin(-overhang, 0));
    }

    /// <summary>Example: "Without git, 2 environments, 3 variables, used 2 days ago"</summary>
    private static string DetailsOf(FoundProject found)
    {
        List<string> parts = [];
        if (!found.Project.UsesGit)
        {
            parts.Add("without git");
        }
        if (found.Project.Environments.Count > 1)
        {
            parts.Add($"{found.Project.Environments.Count} environments");
        }
        if (found.VariableCount > 0)
        {
            parts.Add(VariablesText(found.VariableCount));
        }
        if (found.LastUsed is { } lastUsed)
        {
            parts.Add("used " + TimeText.Since(lastUsed));
        }
        string text = string.Join(", ", parts);
        return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string VariablesText(int count) => count == 1 ? "1 variable" : $"{count} variables";

    // MARK: Choosing

    private List<FoundProject> ChosenProjects()
    {
        return (foundProjects.Value ?? []).Where(found => chosenIds[found.Id]).ToList();
    }

    private bool AreAllShownChosen
    {
        get
        {
            List<FoundProject> shown = ShownProjects();
            return shown.Count > 0 && shown.All(found => chosenIds[found.Id]);
        }
    }

    private void ChooseAllOrNone()
    {
        bool isChosen = !AreAllShownChosen;
        foreach (FoundProject found in ShownProjects())
        {
            chosenIds[found.Id] = isChosen;
        }
    }

    // MARK: Footer

    private Border MakeFooter()
    {
        int ChosenVariableCount() => ChosenProjects().Sum(found => found.VariableCount);
        TextBlock switchTitle = Ui.Text("")
            .Watch(text => text.Text = $"Import {VariablesText(ChosenVariableCount())} too");
        Stack variables = Ui.Row(14,
            Inputs.Switch("Import variables too", includesVariables.Bind()),
            Ui.Column(3,
                switchTitle,
                Ui.Text(
                    "They can hold secrets, such as keys. Crosscode saves them on this computer.", 12.5, Theme.Soft))
                .Shrinks());
        variables.ShownWhen(() => ChosenVariableCount() > 0);

        Button importButton = ChangingButton.Make(
            () => ImportTitle(ChosenProjects().Count),
            () => Model.ImportProjects(ChosenProjects(), includesVariables.Value), isPrimary: true)
            .EnabledWhen(() => ChosenProjects().Count > 0);

        Stack content = Ui.Row(14, variables.Shrinks(), Ui.Spacer(), importButton);
        return Ui.Box(content).Padding(Layout.ColumnMargin, 0)
            .MaxWidth(Layout.ColumnWidth + Layout.ColumnMargin * 2).Sized(height: 74);
    }

    private static string ImportTitle(int count) => count switch
    {
        0 => "Import",
        1 => "Import 1 project",
        _ => $"Import {count} projects"
    };
}

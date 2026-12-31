using Microsoft.Win32;

namespace Crosscode;

/// <summary>Opens a folder the user already has, or creates an empty project.</summary>
public sealed class NewProjectView : View
{
    private enum Source
    {
        Existing,
        New
    }

    private readonly State<Source> source = new(Source.Existing);
    /// <summary>The project folder itself, for "Open a folder".</summary>
    private readonly State<string> existingFolder = new("");
    /// <summary>Null while there is no folder, or while Crosscode is still looking at it.</summary>
    private readonly State<ProjectMakerFolderStatus?> folderStatus = new(null);
    /// <summary>Whether that folder is a whole git project, and not only a part of one.</summary>
    private readonly State<bool> isTopFolder = new(true);
    /// <summary>The folder that the new project folder goes in.</summary>
    private readonly State<string> parentFolder = new("");
    private readonly State<string> name = new("");
    private readonly State<bool> usesGit = new(true);
    private readonly State<bool> isAdding = new(false);
    private readonly State<string?> problem = new(null);

    private static AppModel Model => App.Model;

    public NewProjectView()
    {
        SuggestParentFolder();
        Stack sourceCards = Ui.Row(12,
            MakeSourceCard(Source.Existing, "folder", "Open a folder", "Use code you already have").Grows(),
            MakeSourceCard(Source.New, "plus", "Start a new one", "Make a new, empty folder").Grows());
        Dynamic project = Dynamic.Show(
            () => source.Value, shown => shown == Source.Existing ? MakeExistingProject() : MakeNewProject());

        Stack progress = Ui.Row(10, Inputs.Spinner(), Ui.Text("Getting it ready", color: Theme.Soft))
            .ShownWhen(() => isAdding.Value);
        Button cancelButton = Buttons.Main("Cancel", () => Model.Sheet = null).PressedByEscape()
            .EnabledWhen(() => !isAdding.Value);
        Button addButton = ChangingButton.Make(
            () => source.Value == Source.New ? "Create project" : "Add project",
            () => WindowThread.Start(Add), isPrimary: true).PressedByReturn().EnabledWhen(CanAdd);

        Child = Pages.Sheet(
            "New project",
            Ui.Column(22, sourceCards, project, MakeGitChoice(), MakeProblem()),
            progress, Ui.Spacer(), cancelButton, addButton);
        this.OnChange(() => name.Value, _ => problem.Value = null);
        this.OnChange(() => parentFolder.Value, _ => problem.Value = null);
        this.OnChange(() => existingFolder.Value, _ => WindowThread.Start(CheckExistingFolder));
        // Without git, Crosscode could not tell whether the folder uses it.
        this.OnChange(IsGitMissing, _ => WindowThread.Start(CheckExistingFolder));
    }

    // MARK: Parts

    /// <summary>One of the two ways to add a project.</summary>
    private Button MakeSourceCard(Source choice, string icon, string title, string details)
    {
        const double cornerRadius = 12;
        bool IsSelected() => source.Value == choice;
        Stack texts = Ui.Column(3,
            Ui.Text(title).Weight(FontWeights.Medium),
            Ui.Text(details, 12, Theme.Soft));
        Stack content = Ui.Row(12, new IconTile(Ui.Icon(icon, 20)), texts.Grows());

        var isHovered = new State<bool>(false);
        Border background = Ui.Box(content, cornerRadius).Padding(12, 0).TrackHover(isHovered);
        background.Watch(box => box.Background(isHovered.Value && !IsSelected() ? Theme.Hover : Theme.Clear));
        // Lies on top, so that a thicker line does not move the content.
        Border outline = Ui.Box(null, cornerRadius).IgnoringClicks();
        outline.Watch(box => box.Bordered(IsSelected() ? Theme.Ink : Theme.Border, IsSelected() ? 1.5 : 1));

        Button card = Buttons.Plain(Ui.Layers(background, outline).Sized(height: 64), () => Choose(choice));
        return card.Watch(button => button.Named(IsSelected() ? $"{title}, selected" : title));
    }

    private Stack MakeExistingProject()
    {
        TextBlock gitText = Ui.Paragraph("", 13, Theme.Soft);
        gitText.Watch(text => text.Text = GitText());
        Icon mark = Ui.Icon("checkmark", 14, 1.8).Foreground(Theme.Good);
        Stack gitRow = Ui.Row(7, mark, gitText.Grows()).Margin(0, 3, 0, 0)
            .ShownWhen(() => folderStatus.Value is ProjectMakerFolderStatus.UsesGit);
        return Ui.Column(9,
            Ui.Text("Folder").Weight(FontWeights.Medium),
            new FolderField(
                () => existingFolder.Value, "Choose a folder, or drop one here",
                folder => existingFolder.Value = folder),
            gitRow);
    }

    private Stack MakeNewProject()
    {
        Stack place = Ui.Column(9,
            Ui.Text("Create it in").Weight(FontWeights.Medium),
            new FolderField(
                () => parentFolder.Value, "Choose where to create it", folder => parentFolder.Value = folder));
        return Ui.Column(22, Inputs.LabeledField("Name", "my-project", name.Bind()).FocusedAtStart(), place);
    }

    private Border MakeGitChoice()
    {
        TextBlock explanation = Ui.Paragraph("", 13, Theme.Soft);
        // Keeps the panel the same height when the switch changes.
        explanation.MinHeight = 56;
        explanation.Watch(text => text.Text = GitExplanation());
        Stack texts = Ui.Column(6, Ui.Text("Use git").Weight(FontWeights.Medium), explanation);
        Button gitSwitch = Inputs.Switch("Use git", usesGit.Bind()).Align(vertical: VerticalAlignment.Top);
        return Ui.Box(Ui.Row(20, texts.Grows(), gitSwitch), 12).Padding(16, 16).Bordered(Theme.Line)
            .ShownWhen(IsGitChoiceVisible);
    }

    private Stack MakeProblem()
    {
        const double lineHeight = 20;
        TextBlock text = Ui.Paragraph("", color: Theme.Bad);
        text.LineHeight = lineHeight;
        text.Watch(shown => shown.Text = ShownProblem() ?? "");
        Border icon = Ui.Box(Ui.Icon("exclamationmark.circle", 15).Foreground(Theme.Bad))
            .Sized(height: lineHeight).Align(vertical: VerticalAlignment.Top);
        Button installButton = Buttons.Main("Install Git", () => Model.OfferInstallation(DeveloperTool.Git))
            .ShownWhen(IsGitMissing);
        return Ui.Row(8, icon, text.Grows(), installButton).ShownWhen(() => ShownProblem() is not null);
    }

    private static bool IsGitMissing() => Model.DeveloperTools.IsMissing(DeveloperTool.Git);

    // MARK: Texts

    private string GitExplanation()
    {
        if (!usesGit.Value)
        {
            return "Agents change the files in this folder directly. You can still review, keep or discard "
                + "each change, but only one session at a time can work here.";
        }
        const string benefit =
            "Each session can work in its own copy, on its own branch, so your folder stays as it is.";
        if (source.Value == Source.New)
        {
            return benefit;
        }
        return benefit + " Crosscode will start a repository here and commit your files.";
    }

    /// <summary>Empty while no folder with git is chosen.</summary>
    private string GitText()
    {
        if (folderStatus.Value is not ProjectMakerFolderStatus.UsesGit repository)
        {
            return "";
        }
        if (isTopFolder.Value)
        {
            return "This folder already uses git.";
        }
        return $"Part of the git project {repository.TopFolder}, which will be added.";
    }

    // MARK: What the user can do

    private bool IsGitChoiceVisible()
    {
        if (source.Value == Source.New)
        {
            return true;
        }
        return folderStatus.Value is ProjectMakerFolderStatus.HasNoCommits or ProjectMakerFolderStatus.DoesNotUseGit;
    }

    private string? NameProblem()
    {
        if (source.Value == Source.Existing || isAdding.Value)
        {
            return null;
        }
        return ProjectMaker.ProblemWithName(name.Value, parentFolder.Value);
    }

    private string? ShownProblem()
    {
        if (IsGitMissing())
        {
            return "Crosscode needs Git to keep track of changes, and it is not on this computer.";
        }
        return problem.Value ?? NameProblem();
    }

    private bool CanAdd()
    {
        if (isAdding.Value || ShownProblem() is not null)
        {
            return false;
        }
        if (source.Value == Source.Existing)
        {
            return folderStatus.Value is not null;
        }
        return name.Value.Trim().Length > 0 && parentFolder.Value.Length > 0;
    }

    // MARK: Actions

    private void Choose(Source newSource)
    {
        source.Value = newSource;
        problem.Value = null;
        if (newSource == Source.Existing)
        {
            // The problem may have been about this folder.
            WindowThread.Start(CheckExistingFolder);
        }
    }

    /// <summary>New projects usually go next to the last one.</summary>
    private void SuggestParentFolder()
    {
        if (Model.Library.Projects.LastOrDefault() is { } lastProject)
        {
            parentFolder.Value = Path.GetDirectoryName(lastProject.Folder) ?? "";
        }
    }

    private async Task CheckExistingFolder()
    {
        folderStatus.Value = null;
        problem.Value = null;
        string folder = existingFolder.Value;
        if (folder.Length == 0)
        {
            return;
        }
        try
        {
            ProjectMakerFolderStatus status = await ProjectMaker.StatusOf(folder);
            // Git knows this best, because there can be several ways to write the path of a folder.
            bool isTop = status is not ProjectMakerFolderStatus.UsesGit
                || (await new Git(folder).PathInRepository()).Length == 0;
            // The user may have chosen another folder in the meantime.
            if (folder == existingFolder.Value)
            {
                isTopFolder.Value = isTop;
                folderStatus.Value = status;
            }
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            if (folder == existingFolder.Value && source.Value == Source.Existing)
            {
                problem.Value = error.Message;
            }
        }
    }

    private async Task Add()
    {
        isAdding.Value = true;
        problem.Value = null;
        try
        {
            Project project = source.Value == Source.New
                ? await ProjectMaker.CreateNew(name.Value, parentFolder.Value, usesGit.Value)
                : await ProjectMaker.OpenExisting(existingFolder.Value, usesGit.Value);
            Model.AddProject(project);
            Model.Sheet = null;
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            problem.Value = error.Message;
        }
        isAdding.Value = false;
    }
}

/// <summary>Shows a folder. The user can click it to choose one, or drop one on it from File Explorer.</summary>
internal sealed class FolderField : View
{
    private readonly Func<string> folder;
    private readonly Action<string> onChoose;
    private readonly State<bool> isDropping = new(false);

    public FolderField(Func<string> folder, string emptyTitle, Action<string> onChoose)
    {
        const double cornerRadius = 8;
        this.folder = folder;
        this.onChoose = onChoose;
        bool IsEmpty() => folder().Length == 0;

        TextBlock emptyText = Ui.Text(emptyTitle, color: Theme.Soft).ShownWhen(IsEmpty);
        MiddleTrimmedText path = new MiddleTrimmedText(folder).ShownWhen(() => !IsEmpty());
        TextBlock action = Ui.Text("").Weight(FontWeights.Medium);
        action.Watch(text => text.Text = IsEmpty() ? "Choose" : "Change");
        Stack content = Ui.Row(12,
            Ui.Icon("folder", 20).Foreground(Theme.Soft), Ui.Layers(emptyText, path).Grows(), action);

        var isHovered = new State<bool>(false);
        Border background = Ui.Box(content, cornerRadius).Padding(14, 0).Sized(height: 46).TrackHover(isHovered);
        background.Watch(box => box
            .Background(isHovered.Value || isDropping.Value ? Theme.Hover : Theme.Clear)
            .Bordered(isDropping.Value ? Theme.Ink : Theme.Border));

        Button button = Buttons.Plain(background, ShowFolderChooser);
        button.Watch(field => field.Named(IsEmpty() ? emptyTitle : $"{emptyTitle}, {folder()}"));
        AcceptDrops(button);
        Child = button;
    }

    private void AcceptDrops(Button button)
    {
        button.AllowDrop = true;
        button.DragOver += (_, drag) =>
        {
            bool isFolder = DroppedFolder(drag) is not null;
            isDropping.Value = isFolder;
            drag.Effects = isFolder ? DragDropEffects.Copy : DragDropEffects.None;
            drag.Handled = true;
        };
        button.DragLeave += (_, _) => isDropping.Value = false;
        button.Drop += (_, drop) =>
        {
            isDropping.Value = false;
            drop.Handled = true;
            if (DroppedFolder(drop) is { } droppedFolder)
            {
                onChoose(droppedFolder);
            }
        };
    }

    /// <summary>Null when something else is dropped, such as a file.</summary>
    private static string? DroppedFolder(DragEventArgs drag)
    {
        var paths = drag.Data.GetData(DataFormats.FileDrop) as string[];
        string? path = paths?.FirstOrDefault();
        return Directory.Exists(path) ? path : null;
    }

    /// <summary>This window belongs to Windows. The user can also make a new folder in it.</summary>
    private void ShowFolderChooser()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        if (Directory.Exists(folder()))
        {
            dialog.InitialDirectory = folder();
        }
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            onChoose(dialog.FolderName);
        }
    }
}

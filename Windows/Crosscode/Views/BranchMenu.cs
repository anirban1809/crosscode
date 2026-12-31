namespace Crosscode;

/// <summary>
/// Chooses the branch that a new session starts from. Stands under the message box.
/// Nothing happens to the project folder until the user sends the message.
/// </summary>
public sealed class BranchMenu : View
{
    public const string MenuName = "Branch";
    private const double LargestNameWidth = 150;
    private const double MenuTextSize = 13;

    private readonly Func<Project?> project;
    private CancellationTokenSource? reading;
    /// <summary>The project whose branches this has asked for since it came on screen.</summary>
    private Guid? readProjectId;

    public BranchMenu(Func<Project?> project, bool opensAbove = false, bool showsName = true)
    {
        this.project = project;
        Icon icon = Ui.Icon("arrow.triangle.branch", 14);
        var name = new MiddleTrimmedText(() => ChosenBranch() ?? "No branch", MenuTextSize);
        name.Visibility = showsName ? Visibility.Visible : Visibility.Collapsed;
        Stack label = Ui.Row(6, icon, name.Shrinks(), Ui.Icon("chevron.down", 10, 1.6)).MaxWidth(LargestNameWidth);

        Button button = Menus.MenuButton(
            MenuName, label, MakeItems, width: 340, opensAbove: opensAbove, alignsRight: true);
        button.EnabledWhen(() => !Branches().IsEmpty);
        button.Shows(ChosenBranch, branch => button.Named($"{MenuName}: {branch ?? "No branch"}"));
        // A disabled button does not notice the pointer, so the place around it shows the tip.
        Child = Ui.Box(button).Tip(Explanation);

        // A project without git has no branches.
        this.ShownWhen(() => project()?.UsesGit == true);
        this.Shows(() => project()?.Id, _ => ReadBranchesIfNeeded());
        IsVisibleChanged += (_, _) => ReadBranchesIfNeeded();
    }

    private void ReadBranchesIfNeeded()
    {
        Project? shownProject = IsVisible ? project() : null;
        if (shownProject?.Id == readProjectId)
        {
            return;
        }
        readProjectId = shownProject?.Id;
        reading?.Cancel();
        reading = null;
        if (shownProject is not null)
        {
            var newReading = new CancellationTokenSource();
            reading = newReading;
            WindowThread.Start(() => App.Model.ReloadBranches(shownProject, newReading.Token));
        }
    }

    private ValueList<Branch> Branches()
    {
        return project() is { } shownProject ? App.Model.Branches[shownProject.Id] ?? [] : [];
    }

    private string? CurrentBranch() => Branches().FirstOrDefault(branch => branch.IsCurrent)?.Name;

    private string? ChosenBranch()
    {
        string? startBranch = project() is { } shownProject ? App.Model.StartBranchOf(shownProject.Id) : null;
        return startBranch ?? CurrentBranch();
    }

    private List<MenuItem> MakeItems()
    {
        List<MenuItem> items = [MenuItem.Heading(Heading())];
        if (project() is not { } shownProject)
        {
            return items;
        }
        string? chosenBranch = ChosenBranch();
        foreach (Branch branch in Branches())
        {
            items.Add(MakeItem(branch, branch.Name == chosenBranch, shownProject.Id));
        }
        return items;
    }

    private static MenuItem MakeItem(Branch branch, bool isChosen, Guid projectId)
    {
        bool canStart = App.Model.CanStartFrom(branch);
        string details = "";
        if (branch.IsCurrent)
        {
            details = "Open in your project folder";
        }
        else if (!canStart)
        {
            details = "Already open in a worktree";
        }
        return new MenuItem(branch.Name, () => App.Model.SetStartBranch(branch, projectId))
        {
            Details = details, IsChosen = isChosen, IsEnabled = canStart
        };
    }

    private static string Heading()
    {
        return App.Model.NewSessionWorkPlace == WorkPlace.SeparateCopy
            ? "Start the worktree from"
            : "Switch your project folder to";
    }

    private string Explanation()
    {
        if (ChosenBranch() is not { } chosenBranch)
        {
            return "Starts from the last commit in your project folder.";
        }
        if (App.Model.NewSessionWorkPlace == WorkPlace.SeparateCopy)
        {
            return $"The worktree starts from the last commit on {chosenBranch}.";
        }
        if (chosenBranch == CurrentBranch())
        {
            return $"Works on {chosenBranch}, which your project folder has open.";
        }
        return $"Switches your project folder to {chosenBranch} when you send the message.";
    }
}

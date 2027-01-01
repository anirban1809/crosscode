using System.Globalization;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Shapes;

namespace Crosscode;

/// <summary>The sidebar of the code view: all files of a project, or what a search found.</summary>
public sealed class CodeList : View
{
    /// <summary>One row of the list. Only the rows on screen get a view.</summary>
    private abstract record Row
    {
        public sealed record InTree(FileTreeRow File) : Row;
        public sealed record Heading(string Title, double SpaceAbove) : Row;
        public sealed record NameMatch(string Path) : Row;
        /// <summary>The file that the lines below it are in.</summary>
        public sealed record ResultFile(string Path) : Row;
        public sealed record ResultLine(string Path, FileMatchesMatch Match) : Row;
        public sealed record NothingFound : Row;
        /// <summary>Some room below the last row.</summary>
        public sealed record End : Row;
    }

    private const double EndHeight = 12;

    private readonly TextBox searchField;

    private static AppModel Model => App.Model;
    private static CodeBrowser Code => App.Model.Code;

    public CodeList()
    {
        searchField = Inputs.TextBox(new Bound<string>(() => Code.SearchText, text => Code.SearchText = text));
        var list = new LazyList<Row>(MakeRowView);
        list.Watch(shown => shown.Show(FindRows()));
        Child = Ui.Column(0,
            MakeSearchBox(),
            Ui.Row(8, MakeProjectMenu().Shrinks(), Ui.Spacer(), MakeSummary().Shrinks()).Margin(0, 14, 0, 4),
            list.Grows());

        RunForEach(() => (Model.CodePlace, IsAgentWorking), ReadFiles);
        RunForEach(() => (Code.Place, Code.SearchText, Code.MatchesCase), Code.Search);
        RunForEach(() => Code.IsSearchRequested, FocusSearchIfRequested);
    }

    // MARK: Work that belongs to this view

    /// <summary>
    /// Runs the work now, and again each time the key changes. That stops the work that was still running,
    /// and so does leaving the window.
    /// </summary>
    private void RunForEach<TKey>(Func<TKey> key, Func<CancellationToken, Task> work)
    {
        CancellationTokenSource? running = null;
        void Start()
        {
            running?.Cancel();
            running = new CancellationTokenSource();
            CancellationToken cancellationToken = running.Token;
            WindowThread.Start(() => work(cancellationToken));
        }
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => running?.Cancel();
        this.OnChange(key, _ => Start());
    }

    private static bool IsAgentWorking => Model.SelectedSession is { } session && Model.IsWorking(session.Id);

    /// <summary>Also runs after an agent has finished, because it may have changed files.</summary>
    private static async Task ReadFiles(CancellationToken cancellationToken)
    {
        Code.Show(Model.CodePlace);
        await Code.Reload(cancellationToken);
    }

    private async Task FocusSearchIfRequested(CancellationToken cancellationToken)
    {
        if (!Code.IsSearchRequested)
        {
            return;
        }
        // When this view has only now appeared, its field can't take the keyboard yet.
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        searchField.Focus();
        searchField.SelectAll();
        Code.IsSearchRequested = false;
    }

    // MARK: The search field

    private Border MakeSearchBox()
    {
        searchField.Named("Search code");
        AutomationProperties.SetHelpText(searchField, "Finds lines of code and file names");
        searchField.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Key.Escape)
            {
                Code.SearchText = "";
                key.Handled = true;
            }
        };
        TextBlock hint = Ui.Text("Search code", Ui.NormalTextSize, Theme.Faint).IgnoringClicks()
            .Align(vertical: VerticalAlignment.Center).ShownWhen(() => Code.SearchText.Length == 0);
        TextBlock caseLabel = Ui.Text("Aa", 12).Weight(FontWeights.Medium);
        Button clearButton = MakeFieldButton(
            "Clear the search", Ui.Icon("xmark", 10, 1.8), () => false, () => Code.SearchText = "");
        Button caseButton = MakeFieldButton(
            "Match case", caseLabel, () => Code.MatchesCase, () => Code.MatchesCase = !Code.MatchesCase);
        Stack content = Ui.Row(8,
            Ui.Icon("magnifyingglass", 14, 1.4).Foreground(Theme.Soft),
            Ui.Layers(hint, searchField).Grows(),
            clearButton.ShownWhen(() => Code.SearchText.Length > 0),
            caseButton);
        Border box = Ui.Box(content, Layout.RowCorner).Bordered().Background(Theme.Clear).Padding(10, 0, 4, 0).Sized(height: 36);
        searchField.GotKeyboardFocus += (_, _) => box.Bordered(Theme.Faint);
        searchField.LostKeyboardFocus += (_, _) => box.Bordered();
        return box;
    }

    private static Button MakeFieldButton(string name, FrameworkElement label, Func<bool> isOn, Action action)
    {
        label.Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        Border background = Ui.Box(label, 6).Sized(26, 26);
        Button button = Buttons.Plain(background, action).Named(name).Tip(name);
        background.Watch(box =>
        {
            box.Background(isOn() ? Theme.Selected : Theme.Clear);
            label.Foreground(isOn() ? Theme.Ink : Theme.Soft);
            AutomationProperties.SetItemStatus(button, isOn() ? "On" : "");
        });
        return button;
    }

    // MARK: The project

    private static Button MakeProjectMenu()
    {
        TextBlock name = Ui.Text("", 13).Weight(FontWeights.SemiBold).Foreground(Theme.Ink);
        name.Watch(text => text.Text = Model.Project(Code.Place?.ProjectId)?.Name ?? "Choose a project");
        Stack label = Ui.Row(6, name.Shrinks(), Ui.Icon("chevron.down", 10, 1.8));
        return Menus.MenuButton("Project", label, ProjectMenuItems, width: 260);
    }

    private static List<MenuItem> ProjectMenuItems()
    {
        List<MenuItem> items = [];
        foreach (Project project in Model.Library.Projects)
        {
            bool isChosen = project.Id == Code.Place?.ProjectId;
            items.Add(new MenuItem(project.Name, () => Model.ShowCodeOf(project.Id)) { IsChosen = isChosen });
        }
        if (items.Count > 0)
        {
            items.Add(MenuItem.Line());
        }
        items.Add(new MenuItem("All projects", () => Model.Page = new AppPage.Projects()));
        items.Add(new MenuItem("New project...", () => Model.Sheet = AppSheet.NewProject));
        return items;
    }

    private static TextBlock MakeSummary()
    {
        return Ui.Text("", 12, Theme.Faint).Margin(0, 0, 8, 0).Watch(text => text.Text = Summary());
    }

    private static string Summary()
    {
        if (Code.ListProblem is { } problem)
        {
            return problem;
        }
        if (Code.IsLoadingFiles)
        {
            return "Reading the files";
        }
        if (Code.SearchedText is null)
        {
            return Code.Files.Count == 1 ? "1 file" : $"{Code.Files.Count} files";
        }
        if (Code.Results is not { } results)
        {
            return "Searching";
        }
        int lineCount = results.Sum(file => file.Matches.Count);
        if (lineCount == 0)
        {
            return "No lines";
        }
        if (lineCount == CodeFolder.MaxMatches)
        {
            return $"First {lineCount.ToString("N0", CultureInfo.CurrentCulture)} lines";
        }
        string lines = lineCount == 1 ? "1 line" : $"{lineCount} lines";
        string files = results.Count == 1 ? "1 file" : $"{results.Count} files";
        return $"{lines} in {files}";
    }

    // MARK: Which rows there are

    private static List<Row> FindRows()
    {
        List<Row> rows = [];
        if (Code.SearchedText is null)
        {
            foreach (FileTreeRow file in Code.Tree.Rows(Code.OpenFolders))
            {
                rows.Add(new Row.InTree(file));
            }
        }
        else
        {
            AddSearchResults(rows);
        }
        rows.Add(new Row.End());
        return rows;
    }

    private static void AddSearchResults(List<Row> rows)
    {
        ValueList<string> nameMatches = Code.NameMatches;
        if (!nameMatches.IsEmpty)
        {
            rows.Add(new Row.Heading("Files", SpaceAbove: 0));
            foreach (string path in nameMatches)
            {
                rows.Add(new Row.NameMatch(path));
            }
        }
        if (Code.Results is not { } results)
        {
            return;
        }
        if (results.IsEmpty)
        {
            if (nameMatches.IsEmpty)
            {
                rows.Add(new Row.NothingFound());
            }
            return;
        }
        if (!nameMatches.IsEmpty)
        {
            rows.Add(new Row.Heading("Code", SpaceAbove: 14));
        }
        foreach (FileMatches file in results)
        {
            rows.Add(new Row.ResultFile(file.Path));
            foreach (FileMatchesMatch match in file.Matches)
            {
                rows.Add(new Row.ResultLine(file.Path, match));
            }
        }
    }

    // MARK: Views of the rows

    private static UIElement MakeRowView(Row row) => row switch
    {
        Row.InTree { File: { IsFolder: true } folder } => MakeFolderRow(folder),
        Row.InTree { File: var file } => MakeFileRow(file),
        Row.Heading { Title: var title, SpaceAbove: var spaceAbove } => MakeHeading(title, spaceAbove),
        Row.NameMatch { Path: var path } => MakeFoundFileRow(
            path, () => path == Code.OpenPath && Code.SelectedLines is null),
        Row.ResultFile { Path: var path } => MakeFoundFileRow(path, () => false),
        Row.ResultLine { Path: var path, Match: var match } => MakeLineRow(path, match),
        Row.NothingFound => Ui.Text("Nothing found.", 13, Theme.Soft).Margin(8, 8),
        _ => new Border { Height = EndHeight }
    };

    private static CodeListRow MakeFolderRow(FileTreeRow folder)
    {
        bool IsOpen() => Code.OpenFolders.Contains(folder.Path);
        Icon arrow = Ui.Icon("chevron.right", 10, 1.8).Foreground(Theme.Faint);
        arrow.Watch(icon => icon.Name = IsOpen() ? "chevron.down" : "chevron.right");
        void OpenOrClose()
        {
            Code.OpenFolders = IsOpen() ? Code.OpenFolders.Remove(folder.Path) : Code.OpenFolders.Add(folder.Path);
        }
        return new CodeListRow(
            folder.Name, () => false, OpenOrClose, () => Code.Changes.InsideFolder(folder.Path),
            isFolder: true, folder.Depth,
            arrow, new FolderIcon(), Ui.Text(folder.Name, 13));
    }

    private static CodeListRow MakeFileRow(FileTreeRow file)
    {
        TextBlock name = Ui.Text(file.Name, 13);
        name.Watch(text =>
        {
            bool isDeleted = Code.Changes.OfFile(file.Path) == FileChange.Deleted;
            text.TextDecorations = isDeleted ? TextDecorations.Strikethrough : null;
        });
        // As wide as the arrow of a folder, so that the names line up.
        var emptyPlace = new FrameworkElement { Width = 10 };
        return new CodeListRow(
            file.Name, () => file.Path == Code.OpenPath, () => Model.OpenFile(file.Path),
            () => Code.Changes.OfFile(file.Path), isFolder: false, file.Depth,
            emptyPlace, new FileIcon(file.Path), name);
    }

    /// <summary>The name comes first, because the end of a long row gets cut.</summary>
    private static CodeListRow MakeFoundFileRow(string path, Func<bool> isSelected)
    {
        return new CodeListRow(
            path, isSelected, () => Model.OpenFile(path), () => Code.Changes.OfFile(path), isFolder: false, indent: 0,
            new FileIcon(path),
            Ui.Text(FileTree.NameOf(path), 13).Weight(FontWeights.Medium).Shrinks(),
            new StartTrimmedText(FileTree.FolderPathOf(path), 12, Theme.Faint));
    }

    private static CodeListRow MakeLineRow(string path, FileMatchesMatch match)
    {
        var line = new LineRange(match.LineNumber, match.LineNumber);
        TextBlock number = Ui.CodeText(
            match.LineNumber.ToString(CultureInfo.InvariantCulture), 12, Theme.LineNumber).Sized(width: 34);
        number.TextAlignment = TextAlignment.Right;
        TextBlock text = Ui.CodeText("", 12, Theme.Soft);
        text.Watch(shown => ShowFoundText(shown, match.Text));
        return new CodeListRow(
            $"Line {match.LineNumber}: {match.Text}", () => path == Code.OpenPath && Code.SelectedLines == line,
            () => Model.OpenFile(path, line), change: () => null, isFolder: false, indent: 0, number, text);
    }

    /// <summary>Marks the first place with the searched text.</summary>
    private static void ShowFoundText(TextBlock view, string text)
    {
        view.Inlines.Clear();
        StringComparison comparison =
            Code.MatchesCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string searchedText = Code.SearchedText ?? "";
        int start = searchedText.Length == 0 ? -1 : text.IndexOf(searchedText, comparison);
        if (start < 0)
        {
            view.Inlines.Add(new Run(text));
            return;
        }
        int end = start + searchedText.Length;
        var found = new Run(text[start..end]);
        found.SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(Theme.Ink));
        found.SetResourceReference(TextElement.BackgroundProperty, Theme.ResourceKey(Theme.SelectedCode));
        view.Inlines.Add(new Run(text[..start]));
        view.Inlines.Add(found);
        view.Inlines.Add(new Run(text[end..]));
    }

    private static Border MakeHeading(string title, double spaceAbove)
    {
        TextBlock text = Ui.Text(title, 12.5, Theme.Faint).Margin(8, 0, 0, 0).Align(vertical: VerticalAlignment.Center);
        return Ui.Box(text).Sized(height: 28).Margin(0, spaceAbove, 0, 1);
    }
}

/// <summary>A row for a folder, a file or a line of code.</summary>
internal sealed class CodeListRow : View
{
    private const double RowHeight = 30;
    private const double SpaceBelow = 1;
    private const double WidthPerFolder = 16;

    /// <param name="name">What a screen reader says.</param>
    /// <param name="change">How the file differs from the last commit.</param>
    /// <param name="indent">How many folders this row is in.</param>
    /// <param name="content">The last part takes the space that is left, to keep the change mark at the right.</param>
    public CodeListRow(
        string name, Func<bool> isSelected, Action action, Func<FileChange?> change, bool isFolder, int indent,
        params UIElement[] content)
    {
        var isHovered = new State<bool>(false);
        Dynamic mark = Dynamic.Show(
            change, newChange => newChange is null ? null : new ChangeMark(newChange.Value, isFolder));
        content[^1].Grows();
        Border background = Ui.Box(Ui.Row(6, [.. content, mark]), Layout.RowCorner)
            .Padding(8 + indent * WidthPerFolder, 0, 8, 0).Sized(height: RowHeight).TrackHover(isHovered);
        Button button = Buttons.Plain(background, action).Named(name);
        background.Watch(box =>
        {
            ThemeColor normalColor = isHovered.Value ? Theme.Hover : Theme.Clear;
            box.Background(isSelected() ? Theme.Selected : normalColor);
            AutomationProperties.SetItemStatus(button, isSelected() ? "Selected" : "");
        });
        Child = button.Margin(0, 0, 0, SpaceBelow);
    }
}

/// <summary>
/// Shows that a file differs from the last commit. A folder gets a dot when it has such files inside.
/// </summary>
internal sealed class ChangeMark : View
{
    private const double DotSize = 6;

    public ChangeMark(FileChange change, bool isFolder)
    {
        ThemeColor color = ColorOf(change);
        FrameworkElement mark = isFolder
            ? new Ellipse { Width = DotSize, Height = DotSize }.Fill(color)
            : Ui.Text(LetterOf(change), 11, color).Weight(FontWeights.SemiBold);
        mark.Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        string explanation = Explain(change, isFolder);
        // Equally wide, so that dots and letters line up.
        Child = Ui.Box(mark).Background(Theme.Clear).Sized(14, 20).Tip(explanation).Named(explanation);
    }

    /// <summary>The same letters that git uses, except for a conflict.</summary>
    private static string LetterOf(FileChange change) => change switch
    {
        FileChange.Added => "A",
        FileChange.Edited => "M",
        FileChange.Deleted => "D",
        _ => "!"
    };

    private static ThemeColor ColorOf(FileChange change) => change switch
    {
        FileChange.Added => Theme.Good,
        FileChange.Edited => Theme.YellowIcon,
        _ => Theme.Bad
    };

    private static string Explain(FileChange change, bool isFolder) => change switch
    {
        FileChange.Added => isFolder ? "Has new files" : "New file",
        FileChange.Edited => isFolder ? "Has changed files" : "Edited",
        FileChange.Deleted => isFolder ? "Has deleted files" : "Deleted",
        _ => isFolder ? "Has files with a merge conflict" : "Merge conflict"
    };
}

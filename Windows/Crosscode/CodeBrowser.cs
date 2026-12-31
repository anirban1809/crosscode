using System.Collections.Immutable;
using System.Media;

namespace Crosscode;

/// <summary>The folder that the files in the code view come from.</summary>
public sealed record CodeBrowserPlace(Guid ProjectId, CodeFolder Folder);

/// <summary>
/// Holds what the code view shows. It outlives the view, so the user finds the same
/// file and search again after looking at a chat.
/// </summary>
public sealed class CodeBrowser : Observable
{
    private const int ShortestSearch = 2;
    private const int MaxNameMatches = 30;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);

    public CodeBrowserPlace? Place { get => Get(field); private set => Set(ref field, value); }
    public ValueList<string> Files { get => Get(field); private set => Set(ref field, value); } = [];
    public bool IsLoadingFiles { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Why the files could not be listed or searched.</summary>
    public string? ListProblem { get => Get(field); private set => Set(ref field, value); }

    public FileTree Tree { get => Get(field); private set => Set(ref field, value); } = new([]);

    /// <summary>How the files differ from the last commit.</summary>
    public FileChanges Changes { get => Get(field); private set => Set(ref field, value); } = new();

    public ImmutableHashSet<string> OpenFolders { get => Get(field); set => Set(ref field, value); } = [];

    public string SearchText { get => Get(field); set => Set(ref field, value); } = "";
    public bool MatchesCase { get => Get(field); set => Set(ref field, value); }

    /// <summary>Null until a search has finished.</summary>
    public ValueList<FileMatches>? Results { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Files with the searched text in their name.</summary>
    public ValueList<string> NameMatches { get => Get(field); private set => Set(ref field, value); } = [];

    /// <summary>All open files. Everything below is about the one on screen.</summary>
    public FileTabs Tabs { get => Get(field); private set => Set(ref field, value); } = new();

    /// <summary>The tabs of the other projects, for when the user comes back to them.</summary>
    private readonly Dictionary<Guid, FileTabs> tabsByProject = [];

    public string? OpenPath => Tabs.SelectedPath;
    public CodeFile? File { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Why the file could not be opened.</summary>
    public string? FileProblem { get => Get(field); private set => Set(ref field, value); }

    public LineRange? SelectedLines { get => Get(field); private set => Set(ref field, value); }

    /// <summary>
    /// True when the user selected the lines, to start a thread about them.
    /// Lines from a search result or an earlier thread are only pointed out.
    /// </summary>
    public bool IsAskingAboutSelection { get => Get(field); private set => Set(ref field, value); }

    /// <summary>The version on screen has edits that are not on disk yet.</summary>
    public bool HasUnsavedEdits { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Why the edits could not be saved. The user then has to choose what to do with them.</summary>
    public string? SaveProblem { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Goes up when the text is replaced by something else than the user's typing.</summary>
    public int TextVersion { get => Get(field); private set => Set(ref field, value); }

    public CodeHelp Help { get; } = new();

    // Where the cursor and the pointer are in the open file. Views don't have to know when these change.
    public TextPosition Cursor { get; set; } = new(0, 0);
    public TextPosition Pointer { get; set; } = new(0, 0);

    /// <summary>How far down each file was scrolled, for when the user comes back to its tab.</summary>
    public Dictionary<string, double> ScrollHeights { get; private set; } = [];

    /// <summary>A suggestion that the user clicked. The editor puts it into the text.</summary>
    public Completion? ChosenSuggestion { get => Get(field); set => Set(ref field, value); }

    /// <summary>The text as it was on disk when it was last read or saved.</summary>
    private string savedText = "";

    /// <summary>What the user wanted to open when the edits could not be saved.</summary>
    private List<Action> waitingForSave = [];

    /// <summary>
    /// When each file was last changed, to find out what other apps have changed.
    /// Null until the files have been listed once.
    /// </summary>
    private IReadOnlyDictionary<string, DateTimeOffset>? changeDates;

    /// <summary>A place to go back to.</summary>
    private sealed record EarlierPlace(string Path, int LineNumber);

    private ImmutableStack<EarlierPlace> EarlierPlaces { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>True until the search field has taken the keyboard.</summary>
    public bool IsSearchRequested { get => Get(field); set => Set(ref field, value); }

    /// <summary>True while showing made-up data for screenshots, which has no files on disk.</summary>
    private bool usesSampleData;

    private CodeFolder? Folder => Place?.Folder;

    // MARK: Files

    public void Show(CodeBrowserPlace? newPlace)
    {
        if (newPlace == Place)
        {
            return;
        }
        if (usesSampleData)
        {
            Place = newPlace;
            return;
        }
        if (!Save())
        {
            waitingForSave.Add(() =>
            {
                Show(newPlace);
                WindowThread.Start(() => Reload());
            });
            return;
        }
        if (Place is not null)
        {
            tabsByProject[Place.ProjectId] = Tabs;
        }
        Place = newPlace;
        Help.StopAllServers();
        changeDates = null;
        EarlierPlaces = [];
        Files = [];
        Tree = new FileTree([]);
        Changes = new FileChanges();
        OpenFolders = [];
        Results = null;
        NameMatches = [];
        File = null;
        FileProblem = null;
        Select(null);
        Tabs = new FileTabs();
        ScrollHeights = [];
        if (newPlace is not null && tabsByProject.TryGetValue(newPlace.ProjectId, out FileTabs? earlierTabs))
        {
            Tabs = earlierTabs;
            ShowSelectedTab();
        }
    }

    /// <summary>Called when the user selects lines. Null clears the selection.</summary>
    public void Select(LineRange? lines)
    {
        SelectedLines = lines;
        IsAskingAboutSelection = lines is not null;
    }

    /// <summary>Reads the list of files again, and the open file, because other apps may have changed them.</summary>
    public async Task Reload(CancellationToken cancellationToken = default)
    {
        if (Folder is not { } folder || usesSampleData)
        {
            return;
        }
        IsLoadingFiles = Files.IsEmpty;
        try
        {
            // Sorting many files takes a moment, so it must not hold up the window. It is also not stopped
            // halfway, because the list is still of use when the view has asked for a newer one.
            (ValueList<string> newFiles, FileTree newTree, IReadOnlyDictionary<string, DateTimeOffset> newDates) =
                await Task.Run(() => ReadFiles(folder), CancellationToken.None);
            if (folder != Folder)
            {
                // The user chose another project in the meantime.
                return;
            }
            ListProblem = null;
            if (newFiles != Files)
            {
                Files = newFiles;
                Tree = newTree;
            }
            if (changeDates is not null)
            {
                Help.FilesChanged(OutsideChange.Find(changeDates, newDates, folder.Folder));
            }
            changeDates = newDates;
        }
        catch (Exception error)
        {
            ListProblem = error.Message;
        }
        finally
        {
            IsLoadingFiles = false;
        }
        ReloadOpenFile();
        await ReloadChanges(cancellationToken);
    }

    private static async Task<(ValueList<string>, FileTree, IReadOnlyDictionary<string, DateTimeOffset>)> ReadFiles(
        CodeFolder folder)
    {
        ValueList<string> files = await folder.Files();
        return (files, new FileTree(files), folder.ChangeDates(files));
    }

    /// <summary>
    /// Asks git again which files changed. In a big project this takes longer than
    /// listing the files, so the list does not wait for it.
    /// </summary>
    public async Task ReloadChanges(CancellationToken cancellationToken = default)
    {
        if (Folder is not { } folder || usesSampleData)
        {
            return;
        }
        try
        {
            FileChanges newChanges = await Task.Run(() => folder.Changes(cancellationToken), cancellationToken);
            // The user may have chosen another project in the meantime.
            if (folder == Folder)
            {
                Changes = newChanges;
            }
        }
        catch (Exception error)
        {
            // The view stops this work when it starts a newer one. That is not a problem to show.
            if (folder == Folder && !cancellationToken.IsCancellationRequested)
            {
                Changes = new FileChanges();
                ListProblem = error.Message;
            }
        }
    }

    private void ReloadOpenFile()
    {
        if (Folder is not { } folder || OpenPath is not { } openPath)
        {
            return;
        }
        CodeFile newFile;
        try
        {
            newFile = folder.Open(openPath);
        }
        catch (Exception error) when (IsFileProblem(error))
        {
            if (HasUnsavedEdits)
            {
                SaveProblem = error.Message;
            }
            else
            {
                ShowProblem(error);
            }
            return;
        }
        if (HasUnsavedEdits)
        {
            if (newFile.Text != savedText)
            {
                SaveProblem = ChangedElsewhere(openPath);
            }
            return;
        }
        if (newFile != File)
        {
            bool wasMissing = File is null;
            ShowTextOf(newFile);
            if (wasMissing)
            {
                Help.Open(openPath, newFile.Text, folder.Folder);
            }
            else
            {
                Help.Edited(newFile.Text);
            }
            // The selected lines may be somewhere else now.
            Select(null);
        }
        FileProblem = null;
    }

    /// <summary>Opens a file, and points out these lines in it. Null for no lines.</summary>
    public void Open(string path, LineRange? lines = null)
    {
        if (Folder is not { } folder || usesSampleData)
        {
            return;
        }
        if (!Save())
        {
            waitingForSave.Add(() => Open(path, lines));
            return;
        }
        Select(null);
        bool isOpenAlready = path == OpenPath && File is not null;
        Tabs = Tabs.Open(path);
        OpenFolders = OpenFolders.Union(FileTree.FoldersAbove(path));
        if (isOpenAlready)
        {
            ReloadOpenFile();
        }
        else
        {
            ReadAndShow(path, folder);
        }
        if (File is not null && lines is not null)
        {
            int lineCount = File.Lines.Count;
            SelectedLines = new LineRange(Math.Clamp(lines.First, 1, lineCount), Math.Clamp(lines.Last, 1, lineCount));
        }
    }

    private void ReadAndShow(string path, CodeFolder folder)
    {
        try
        {
            CodeFile newFile = folder.Open(path);
            ShowTextOf(newFile);
            FileProblem = null;
            Help.Open(path, newFile.Text, folder.Folder);
        }
        catch (Exception error) when (IsFileProblem(error))
        {
            ShowProblem(error);
        }
    }

    private static bool IsFileProblem(Exception error)
    {
        return error is CrosscodeError or IOException or UnauthorizedAccessException or ArgumentException;
    }

    // MARK: Tabs

    public void Close(string path)
    {
        if (usesSampleData)
        {
            return;
        }
        if (path != OpenPath)
        {
            Tabs = Tabs.Close(path);
            return;
        }
        if (!Save())
        {
            waitingForSave.Add(() => Close(path));
            return;
        }
        Tabs = Tabs.Close(path);
        ShowSelectedTab();
    }

    public void CloseOthers(string path)
    {
        if (usesSampleData)
        {
            return;
        }
        if (!Save())
        {
            waitingForSave.Add(() => CloseOthers(path));
            return;
        }
        bool isOnScreen = path == OpenPath;
        Tabs = Tabs.CloseOthers(path);
        if (!isOnScreen)
        {
            ShowSelectedTab();
        }
    }

    public void ShowNextTab()
    {
        if (Tabs.NextPath is { } path)
        {
            Open(path);
        }
    }

    public void ShowPreviousTab()
    {
        if (Tabs.PreviousPath is { } path)
        {
            Open(path);
        }
    }

    /// <summary>Reads the file of the selected tab, after that tab took the place of another one.</summary>
    private void ShowSelectedTab()
    {
        // Otherwise the old file would be taken for an earlier version of the new one.
        File = null;
        FileProblem = null;
        if (OpenPath is { } openPath)
        {
            Open(openPath);
        }
        else
        {
            Help.CloseFile();
            Select(null);
        }
    }

    private void ShowTextOf(CodeFile newFile)
    {
        File = newFile;
        savedText = newFile.Text;
        HasUnsavedEdits = false;
        SaveProblem = null;
        TextVersion += 1;
    }

    private void ShowProblem(Exception error)
    {
        File = null;
        HasUnsavedEdits = false;
        SaveProblem = null;
        FileProblem = error.Message;
        Help.CloseFile();
        Select(null);
    }

    // MARK: Editing

    /// <summary>Called after each change that the user makes.</summary>
    public void Edit(string newText)
    {
        // Someone who types on wants to stay in this file for now.
        waitingForSave = [];
        File = File?.ReplaceText(newText);
        string text = File?.Text ?? "";
        HasUnsavedEdits = text != savedText;
        if (!HasUnsavedEdits)
        {
            SaveProblem = null;
        }
        Help.Edited(text);
    }

    /// <summary>
    /// Writes the edits to disk. Returns false when that did not work, and then `SaveProblem` says why.
    /// `replacesOtherVersion` also writes over changes that another app made in the meantime.
    /// </summary>
    public bool Save(bool replacesOtherVersion = false)
    {
        if (Folder is not { } folder || File is not { } file || !HasUnsavedEdits)
        {
            return true;
        }
        try
        {
            if (!replacesOtherVersion)
            {
                string textOnDisk = folder.Open(file.Path).Text;
                if (textOnDisk != savedText && textOnDisk != file.Text)
                {
                    SaveProblem = ChangedElsewhere(file.Path);
                    return false;
                }
            }
            folder.Save(file);
        }
        catch (Exception error) when (IsFileProblem(error))
        {
            SaveProblem = error.Message;
            return false;
        }
        savedText = file.Text;
        HasUnsavedEdits = false;
        SaveProblem = null;
        Help.Saved();
        WindowThread.Start(() => ReloadChanges());
        FinishWaiting();
        return true;
    }

    /// <summary>Throws the edits away and shows what is on disk.</summary>
    public void DiscardEdits()
    {
        HasUnsavedEdits = false;
        SaveProblem = null;
        ReloadOpenFile();
        FinishWaiting();
    }

    private void FinishWaiting()
    {
        List<Action> actions = waitingForSave;
        waitingForSave = [];
        foreach (Action action in actions)
        {
            action();
        }
    }

    private static string ChangedElsewhere(string path)
    {
        return $"Something else changed {FileTree.NameOf(path)} while you were editing it.";
    }

    // MARK: Definitions

    /// <summary>Opens the place where the name at this position is defined.</summary>
    public void GoToDefinition(TextPosition position)
    {
        if (OpenPath is { } openPath)
        {
            WindowThread.Start(() => GoToDefinition(position, openPath));
        }
    }

    private async Task GoToDefinition(TextPosition position, string startPath)
    {
        CodeLocation? location = await Help.DefinitionAt(position);
        if (location is null || Folder is not { } folder)
        {
            SystemSounds.Beep.Play();
            return;
        }
        if (OpenPath != startPath)
        {
            // The user went somewhere else in the meantime.
            return;
        }
        EarlierPlaces = EarlierPlaces.Push(new EarlierPlace(startPath, position.Line + 1));
        int lineNumber = location.Range.Start.Line + 1;
        Open(PathIn(folder, location.File), new LineRange(lineNumber, lineNumber));
    }

    /// <summary>Points out one line of the open file.</summary>
    public void ShowLine(int lineNumber)
    {
        if (File is { } file)
        {
            Select(null);
            int line = Math.Min(lineNumber, file.Lines.Count);
            SelectedLines = new LineRange(line, line);
        }
    }

    public bool CanGoBack => !EarlierPlaces.IsEmpty;

    /// <summary>Goes back to where the user was before the last jump to a definition.</summary>
    public void GoBack()
    {
        if (!CanGoBack)
        {
            return;
        }
        EarlierPlaces = EarlierPlaces.Pop(out EarlierPlace place);
        Open(place.Path, new LineRange(place.LineNumber, place.LineNumber));
    }

    /// <summary>The path inside the project, or the full path for a file somewhere else.</summary>
    private static string PathIn(CodeFolder folder, string file)
    {
        string pathInProject = Path.GetRelativePath(RealPath.Of(folder.Folder), RealPath.Of(file));
        // On another disk there is no way from one to the other, and then the result is a full path.
        bool isAboveProject = pathInProject.Split(Path.DirectorySeparatorChar)[0] == "..";
        bool isOutside = isAboveProject || Path.IsPathRooted(pathInProject);
        return isOutside ? file : pathInProject.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Called after the user turned language servers on or off.</summary>
    public void LanguageServerSettingChanged()
    {
        Help.StopAllServers();
        if (Folder is { } folder && File is { } file)
        {
            Help.Open(file.Path, file.Text, folder.Folder);
        }
    }

    // MARK: Searching

    /// <summary>What the user searches for, or null when it is too short to be useful.</summary>
    public string? SearchedText
    {
        get
        {
            string text = SearchText.Trim();
            return text.Length >= ShortestSearch ? text : null;
        }
    }

    /// <summary>Files with the text in their name come before files with the text in a folder's name.</summary>
    private ValueList<string> FindNamesWith(string text)
    {
        List<string> inName = [];
        List<string> inFolder = [];
        foreach (string path in Files)
        {
            if (!path.ContainsIgnoringCase(text))
            {
                continue;
            }
            bool isInName = FileTree.NameOf(path).ContainsIgnoringCase(text);
            (isInName ? inName : inFolder).Add(path);
        }
        return inName.Concat(inFolder).Take(MaxNameMatches).ToValueList();
    }

    /// <summary>Runs again after each typed letter. The view cancels the search before it.</summary>
    public async Task Search(CancellationToken cancellationToken)
    {
        if (usesSampleData)
        {
            return;
        }
        if (Folder is not { } folder || SearchedText is not { } searchedText)
        {
            Results = null;
            NameMatches = [];
            return;
        }
        // Wait until the user stops typing for a moment.
        await Task.Delay(SearchDelay, cancellationToken);
        NameMatches = FindNamesWith(searchedText);
        bool matchesCase = MatchesCase;
        try
        {
            ValueList<FileMatches> found = await Task.Run(
                () => folder.Search(searchedText, matchesCase, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            Results = found;
            ListProblem = null;
        }
        catch (Exception error)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                Results = null;
                ListProblem = error.Message;
            }
        }
    }

    /// <summary>The selected lines, as they get sent to the agent.</summary>
    public CodeSelection? Selection
    {
        get => File is { } file && SelectedLines is { } lines ? file.Selection(lines) : null;
    }

    /// <summary>Shows made-up data, for screenshots.</summary>
    public void ShowSample(
        ValueList<string> files, FileChanges changes, IReadOnlyList<string> openPaths, CodeFile file,
        LineRange? selectedLines, string searchText, ValueList<FileMatches>? results)
    {
        usesSampleData = true;
        Files = files;
        Tree = new FileTree(files);
        Changes = changes;
        OpenFolders = [.. FileTree.FoldersAbove(file.Path)];
        File = file;
        foreach (string path in openPaths)
        {
            Tabs = Tabs.Open(path);
        }
        Tabs = Tabs.Open(file.Path);
        Select(selectedLines);
        SearchText = searchText;
        Results = results;
    }
}

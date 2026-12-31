namespace Crosscode;

/// <summary>What the code view and the list of changes show.</summary>
public sealed partial class AppModel
{
    // MARK: Code

    public void ShowView(MainViewKind newView)
    {
        if (newView == MainViewKind.Chat && SelectedSession is { IsCodeThread: true } session)
        {
            // Threads from the editor stay there. The project stays the same, for when the user goes back.
            OpenNewSession(session.ProjectId);
        }
        View = newView;
        // From a page such as Settings, this goes back to the conversations.
        if (SelectedSession is null)
        {
            Page = new AppPage.NewSession();
        }
    }

    /// <summary>Shows the changes next to a chat, or in the place of the code for a thread from the editor.</summary>
    public void ShowChanges()
    {
        if (Page is AppPage.PluginDraft)
        {
            // The files of a new plugin already have a place next to the chat.
            Plugins.BuilderPart = PluginBrowserBuilderPart.Files;
            return;
        }
        if (SelectedSession is { IsCodeThread: true })
        {
            Code.Save();
            IsShowingChangesOverCode = true;
            return;
        }
        View = MainViewKind.Chat;
        Plugins.ClosePanel();
        IsShowingChanges = true;
    }

    public void HideChanges()
    {
        if (View == MainViewKind.Chat)
        {
            IsShowingChanges = false;
        }
        else
        {
            IsShowingChangesOverCode = false;
        }
    }

    public void ShowOrHideChanges()
    {
        if (AreChangesOnScreen)
        {
            HideChanges();
        }
        else
        {
            ShowChanges();
        }
    }

    /// <summary>
    /// The code view shows the project's own folder, also when a session works in a copy.
    /// All threads are then about the same files.
    /// </summary>
    public CodeBrowserPlace? CodePlace
    {
        get
        {
            if (Project(SelectedSession?.ProjectId ?? NewSession.ProjectId) is not { } project)
            {
                return null;
            }
            return new CodeBrowserPlace(project.Id, new CodeFolder(project.Folder, project.UsesGit));
        }
    }

    /// <summary>The lines that the next new thread will be about.</summary>
    public CodeSelection? AttachedCode
    {
        get => View == MainViewKind.Code && Code.IsAskingAboutSelection ? Code.Selection : null;
    }

    /// <summary>The file that the next message is about when no text is selected.</summary>
    public OpenFile? OpenedFile
    {
        get
        {
            if (View != MainViewKind.Code || AreChangesOnScreen || Code.File is not { } file)
            {
                return null;
            }
            return new OpenFile(file.Path, file.Text);
        }
    }

    /// <summary>True when the code view is on screen with a file in it.</summary>
    public bool IsShowingFile
    {
        get
        {
            if (View != MainViewKind.Code || AreChangesOnScreen || Code.OpenPath is null)
            {
                return false;
            }
            return Page is AppPage.NewSession or AppPage.Session;
        }
    }

    public void SearchCode()
    {
        ShowView(MainViewKind.Code);
        Code.Show(CodePlace);
        Code.IsSearchRequested = true;
    }

    public void ShowCodeOf(Guid projectId)
    {
        OpenNewSession(projectId);
        ShowView(MainViewKind.Code);
    }

    /// <param name="path">A path inside the project, or a full path for a file somewhere else.</param>
    /// <param name="lines">Lines to point out. Null for none.</param>
    public void OpenFile(string path, LineRange? lines = null)
    {
        ShowView(MainViewKind.Code);
        IsShowingChangesOverCode = false;
        Code.Show(CodePlace);
        Code.Open(path, lines);
    }

    /// <summary>Lists the files that the session's agent works with, so that their names become links.</summary>
    public async Task LoadFileNames(Guid sessionId, CancellationToken cancellationToken = default)
    {
        if (UsesSampleData || Session(sessionId) is not { } session || Project(session.ProjectId) is not { } project)
        {
            return;
        }
        string folder = project.Folder;
        if (session.Workspace is { } workspace && Directory.Exists(workspace.Folder))
        {
            folder = workspace.Folder;
        }
        var codeFolder = new CodeFolder(folder, project.UsesGit);
        // Sorting many files takes a moment, so it must not hold up the window.
        FileNames names = await Task.Run(() => FindFileNames(codeFolder, cancellationToken), CancellationToken.None);
        if (!cancellationToken.IsCancellationRequested)
        {
            FileNames[sessionId] = names;
        }
    }

    private static async Task<FileNames> FindFileNames(CodeFolder folder, CancellationToken cancellationToken)
    {
        ValueList<string> files = [];
        try
        {
            files = await folder.Files(cancellationToken);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException
            or OperationCanceledException)
        {
            // Without the list, full paths still become links.
        }
        return new FileNames(folder.Folder, files);
    }

    /// <summary>Opens a file that the user clicked in a message of this session.</summary>
    public void OpenFile(FileLink link, Guid sessionId)
    {
        if (link.Paths.IsEmpty || Session(sessionId) is not { } session
            || Project(session.ProjectId) is not { } project)
        {
            return;
        }
        string path = link.Paths[0];
        if (link.Paths.Count > 1)
        {
            // The search lists all files with this name, so that the user can choose.
            SearchCode();
            Code.SearchText = FileTree.NameOf(path);
            return;
        }
        bool isOutside = FilePaths.IsFullPath(path);
        bool isInProject = !isOutside && Path.Exists(FullPath(project.Folder, path));
        if (!isOutside && !isInProject && session.Workspace is { } workspace)
        {
            // The agent made this file in its own copy of the project.
            OpenFile(FullPath(workspace.Folder, path), link.Lines);
        }
        else
        {
            OpenFile(path, link.Lines);
        }
    }

    /// <summary>Paths inside a project always have "/" between the folders, and Windows uses "\".</summary>
    private static string FullPath(string folder, string path) => Path.GetFullPath(Path.Combine(folder, path));

    /// <summary>
    /// An agent that works in the project folder changes the same files that the code view shows.
    /// The user can't edit them until it is done, so that nobody's changes get lost.
    /// </summary>
    public bool IsAgentUsingCodeFolder
    {
        get
        {
            foreach (Guid sessionId in Activity.Keys)
            {
                bool isUsingFolder = Session(sessionId) is { } session
                    && session.ProjectId == Code.Place?.ProjectId && IsInProjectFolder(session);
                if (isUsingFolder)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public void ReloadCode()
    {
        if (View == MainViewKind.Code)
        {
            WindowThread.Start(() => Code.Reload());
        }
    }
}

namespace Crosscode;

/// <summary>Finds sessions, projects, changed files and branches.</summary>
public sealed partial class AppModel
{
    /// <summary>
    /// The sessions of the library by their id. Views that show one session depend on its entry here,
    /// so an answer in one session leaves the views of all others alone.
    /// </summary>
    private readonly ObservableMap<Guid, ChatSession> sessionsById = new();

    /// <summary>
    /// The same as in the library. Views that only need a project depend on this, and not on everything
    /// that agents say.
    /// </summary>
    private ValueList<Project> KnownProjects { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>The latest reading of the changed files. It never fails, so others can wait for it.</summary>
    private Task fileReading = Task.CompletedTask;

    private void RememberSessions(ValueList<ChatSession> sessions)
    {
        foreach (ChatSession session in sessions)
        {
            if (!ReferenceEquals(sessionsById[session.Id], session))
            {
                sessionsById[session.Id] = session;
            }
        }
        List<Guid> knownIds = sessionsById.Keys;
        if (knownIds.Count == sessions.Count)
        {
            return;
        }
        HashSet<Guid> currentIds = sessions.Select(session => session.Id).ToHashSet();
        foreach (Guid id in knownIds)
        {
            if (!currentIds.Contains(id))
            {
                sessionsById[id] = null;
            }
        }
    }

    // MARK: Looking things up

    public ChatSession? Session(Guid id) => sessionsById[id];

    /// <summary>
    /// Gives the newest version of a session each time it is called. Once the session is gone it gives
    /// the last version, because its view can still be on screen for a moment.
    /// </summary>
    public Func<ChatSession> LiveSession(Guid id)
    {
        ChatSession lastVersion = Session(id) ?? throw new ArgumentException("There is no session with this id.");
        return () =>
        {
            lastVersion = Session(id) ?? lastVersion;
            return lastVersion;
        };
    }

    public ChatSession? SelectedSession
    {
        get
        {
            if (Page is AppPage.Session sessionPage)
            {
                return Session(sessionPage.Id);
            }
            if (Page is AppPage.PluginDraft draftPage && PluginDraft(draftPage.Id) is { } draft)
            {
                return Session(draft.SessionId);
            }
            return null;
        }
    }

    public Project? Project(Guid? id)
    {
        if (id is null)
        {
            return null;
        }
        if (KnownProjects.FirstOrDefault(project => project.Id == id) is { } knownProject)
        {
            return knownProject;
        }
        // A plugin that the user is making has a project of its own, which is not in any list.
        return PluginDrafts.FirstOrDefault(draft => draft.Project.Id == id)?.Project;
    }

    public WorkEnvironment? EnvironmentFor(ChatSession session)
    {
        return Project(session.ProjectId)?.Environments.FirstOrDefault(entry => entry.Id == session.EnvironmentId);
    }

    public bool IsWorking(Guid sessionId) => Activity.ContainsKey(sessionId);

    public void ReloadFiles()
    {
        if (UsesSampleData)
        {
            return;
        }
        if (SelectedSession is not { Workspace: { } workspace } session)
        {
            Files = [];
            return;
        }
        if (IsWorking(session.Id))
        {
            // Reading changes while an agent is writing could get in its way.
            return;
        }
        if (workspace.IsProjectFolder && !session.HasChanges)
        {
            // The user's own edits in the folder are not changes to review.
            Files = [];
            return;
        }
        // Git refuses to read the same folder twice at once, so wait for the reading before this one.
        fileReading = ReadFiles(session.Id, workspace, fileReading);
    }

    private async Task ReadFiles(Guid sessionId, Workspace workspace, Task earlierReading)
    {
        await earlierReading;
        if (IsWorking(sessionId))
        {
            return;
        }
        try
        {
            ValueList<FileDiff> newFiles = await ReadUncommittedDiff(workspace);
            // The user may have opened another session in the meantime.
            if (SelectedSession?.Id == sessionId)
            {
                Files = newFiles;
            }
        }
        catch (Exception error)
        {
            Files = [];
            ErrorMessage = error.Message;
        }
    }

    /// <summary>
    /// Like all work of the core here, this runs away from the window's thread. Otherwise the window
    /// would stand still while a long answer of git is read.
    /// </summary>
    private Task<ValueList<FileDiff>> ReadUncommittedDiff(
        Workspace workspace, CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => new Worktree(workspace, Storage).UncommittedDiff(cancellationToken), CancellationToken.None);
    }

    // MARK: Branches

    /// <summary>
    /// The project that a new session would be about. The code view can show another one than the chat view.
    /// </summary>
    public Project? NewSessionProject
    {
        get
        {
            Guid? projectId = View == MainViewKind.Code ? Code.Place?.ProjectId : NewSession.ProjectId;
            return Project(projectId);
        }
    }

    /// <summary>Reads which branches there are. The user can also change them outside Crosscode.</summary>
    /// <param name="chosenProject">Null means the project of the next new session.</param>
    public async Task ReloadBranches(Project? chosenProject = null, CancellationToken cancellationToken = default)
    {
        Project? project = chosenProject ?? NewSessionProject;
        if (project is null || !project.UsesGit || UsesSampleData)
        {
            return;
        }
        ValueList<Branch> newBranches = [];
        try
        {
            newBranches = await Task.Run(
                () => new Git(project.Folder).Branches(cancellationToken), CancellationToken.None);
        }
        catch (CrosscodeError)
        {
            // A folder that was moved or deleted has no branches to choose from.
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        Branches[project.Id] = newBranches;
        ForgetUnusableStartBranch(project.Id);
    }

    /// <summary>Another branch than the one that is open now, or null when the user did not choose one.</summary>
    public string? StartBranchOf(Guid projectId) => NewSession.StartBranches.GetValueOrDefault(projectId);

    public void SetStartBranch(Branch branch, Guid projectId)
    {
        SetStartBranch(branch.IsCurrent ? null : branch.Name, projectId);
    }

    private void SetStartBranch(string? name, Guid projectId)
    {
        ValueMap<Guid, string> branches = NewSession.StartBranches;
        NewSession = NewSession with
        {
            StartBranches = name is null ? branches.Removing(projectId) : branches.Setting(projectId, name)
        };
    }

    public void SetNewSessionWorkPlace(WorkPlace place, Guid? projectId)
    {
        NewSession = NewSession with { WorkPlace = place };
        if (projectId is { } id)
        {
            ForgetUnusableStartBranch(id);
        }
    }

    /// <summary>The project folder can't open a branch that another worktree has open.</summary>
    public bool CanStartFrom(Branch branch)
    {
        return NewSessionWorkPlace == WorkPlace.SeparateCopy || !branch.IsOpenElsewhere;
    }

    /// <summary>The chosen branch may be deleted or opened since the user chose it.</summary>
    private void ForgetUnusableStartBranch(Guid projectId)
    {
        if (StartBranchOf(projectId) is not { } name)
        {
            return;
        }
        Branch? branch = Branches[projectId]?.FirstOrDefault(entry => entry.Name == name);
        if (branch is not null && !branch.IsCurrent && CanStartFrom(branch))
        {
            return;
        }
        SetStartBranch(name: null, projectId);
    }
}

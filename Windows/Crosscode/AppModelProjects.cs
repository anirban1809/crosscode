namespace Crosscode;

/// <summary>Projects, their environments, the user's groups, and the Settings page.</summary>
public sealed partial class AppModel
{
    // MARK: Projects

    public void AddProject(Project project)
    {
        if (Library.Projects.IndexWhere(known => IsSameFolder(known.Folder, project.Folder)) is { } index)
        {
            // The user may have added it again to start or stop using git.
            Project knownProject = Library.Projects[index] with { UsesGit = project.UsesGit };
            Library = Library with { Projects = Library.Projects.Replacing(index, knownProject) };
            UseForNewSession(knownProject);
            Save();
            return;
        }
        Library = Library with { Projects = Library.Projects.Adding(project) };
        UseForNewSession(project);
        Save();
    }

    /// <summary>Windows does not care about upper and lower case in a path.</summary>
    private static bool IsSameFolder(string folder, string otherFolder)
    {
        return string.Equals(folder, otherFolder, StringComparison.OrdinalIgnoreCase);
    }

    private void UseForNewSession(Project? project)
    {
        NewSession = NewSession with
        {
            ProjectId = project?.Id,
            EnvironmentId = project?.Environments.FirstOrDefault()?.Id
        };
    }

    private void ChooseFirstProject() => UseForNewSession(Library.Projects.FirstOrDefault());

    /// <summary>Looks for projects of other agents that are not in Crosscode yet.</summary>
    public async Task<ValueList<FoundProject>> FindProjectsToImport(CancellationToken cancellationToken = default)
    {
        if (UsesSampleData)
        {
            return FoundSampleProjects;
        }
        // Reads many files, so it must not hold up the window.
        ValueList<FoundProject> foundProjects = await Task.Run(
            () => new ProjectFinder().Find(cancellationToken), CancellationToken.None);
        return foundProjects.RemovingWhere(
            found => Library.Projects.Any(known => IsSameFolder(known.Folder, found.Project.Folder)));
    }

    public void ImportProjects(IReadOnlyList<FoundProject> projects, bool includesVariables)
    {
        List<Project> newProjects = [];
        foreach (FoundProject found in projects)
        {
            newProjects.Add(includesVariables ? found.Project : WithoutVariables(found.Project));
        }
        Library = Library with { Projects = Library.Projects.AddingAll(newProjects) };
        if (NewSession.ProjectId is null)
        {
            ChooseFirstProject();
        }
        Save();
        Page = new AppPage.Projects();
    }

    private static Project WithoutVariables(Project project)
    {
        return project with
        {
            Environments = project.Environments.Select(entry => entry with { Variables = [] }).ToValueList()
        };
    }

    // MARK: Environments

    /// <param name="environment">Null means a new environment.</param>
    /// <param name="projectId">The project that it belongs to.</param>
    public void OpenEnvironment(WorkEnvironment? environment, Guid projectId)
    {
        pageBeforeEnvironment = Page;
        Page = new AppPage.Environment(projectId, environment);
    }

    /// <summary>Goes back to the page where the environment was opened.</summary>
    public void CloseEnvironment() => Page = pageBeforeEnvironment;

    /// <summary>Adds an environment, or replaces the one with the same id.</summary>
    public void SaveEnvironment(WorkEnvironment environment, Guid projectId)
    {
        ChangeEnvironments(projectId, environments =>
        {
            int? index = environments.IndexWhere(entry => entry.Id == environment.Id);
            return index is null ? environments.Adding(environment) : environments.Replacing(index.Value, environment);
        });
    }

    public void RemoveEnvironment(Guid environmentId, Guid projectId)
    {
        ChangeEnvironments(
            projectId, environments => environments.RemovingWhere(entry => entry.Id == environmentId));
    }

    private void ChangeEnvironments(
        Guid projectId, Func<ValueList<WorkEnvironment>, ValueList<WorkEnvironment>> change)
    {
        if (Library.Projects.IndexWhere(project => project.Id == projectId) is not { } index)
        {
            return;
        }
        Project project = Library.Projects[index];
        Project changedProject = project with { Environments = change(project.Environments) };
        Library = Library with { Projects = Library.Projects.Replacing(index, changedProject) };
        Save();
    }

    // MARK: Settings

    public bool IsShowingSettings => Page is AppPage.Settings;

    /// <summary>Does nothing when Settings is open already, so the user stays on the same settings page.</summary>
    public void OpenSettings()
    {
        if (!IsShowingSettings)
        {
            pageBeforeSettings = Page;
            Page = new AppPage.Settings(SettingsPage.Appearance);
        }
    }

    /// <summary>Goes back to the page where Settings was opened.</summary>
    public void CloseSettings() => Page = pageBeforeSettings;

    // MARK: Groups

    /// <param name="name">What the user calls the group.</param>
    /// <param name="sessionId">A session to put in it right away. Null for an empty group.</param>
    public void AddGroup(string name, Guid? sessionId)
    {
        var group = new SessionGroup(name);
        Library = Library with { Groups = Library.Groups.Adding(group) };
        if (sessionId is { } id)
        {
            UpdateSession(id, session => session with { GroupId = group.Id });
        }
        Save();
    }

    public void RenameGroup(Guid groupId, string name)
    {
        if (Library.Groups.IndexWhere(group => group.Id == groupId) is not { } index)
        {
            return;
        }
        Library = Library with { Groups = Library.Groups.Updating(index, group => group with { Name = name }) };
        Save();
    }

    /// <summary>Removes the group. Its sessions stay, without a group.</summary>
    public void RemoveGroup(Guid groupId)
    {
        List<ChatSession> sessions = [];
        foreach (ChatSession session in Library.Sessions)
        {
            sessions.Add(session.GroupId == groupId ? session with { GroupId = null } : session);
        }
        Library = Library with
        {
            Groups = Library.Groups.RemovingWhere(group => group.Id == groupId),
            Sessions = sessions.ToValueList()
        };
        Save();
    }

    /// <param name="sessionId">The session to move.</param>
    /// <param name="groupId">Null takes the session out of its group.</param>
    public void MoveToGroup(Guid sessionId, Guid? groupId)
    {
        UpdateSession(sessionId, session => session with { GroupId = groupId });
        Save();
    }
}

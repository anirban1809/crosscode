namespace Crosscode;

/// <summary>Chooses which terminal belongs to what is on screen.</summary>
public sealed partial class AppModel
{
    /// <summary>Pages such as Settings have no terminal.</summary>
    public bool HasTerminal => Page is AppPage.NewSession or AppPage.Session;

    /// <summary>The project of the session on screen, or else the chosen project.</summary>
    public Project? TerminalProject => Project(SelectedSession?.ProjectId ?? NewSession.ProjectId);

    public TerminalSession Terminal
    {
        get
        {
            Project? project = TerminalProject;
            ChatSession? session = SelectedSession;
            Guid? environmentId = session is null ? NewSession.EnvironmentId : session.EnvironmentId;
            WorkEnvironment? environment = project?.Environments.FirstOrDefault(entry => entry.Id == environmentId);
            ValueMap<string, string> variables = environment?.VariableValues ?? ValueMap<string, string>.Empty;
            return Terminals.Session(TerminalFolder(session, project), variables);
        }
    }

    /// <summary>A session that works in its own copy of the project has its terminal there too.</summary>
    private string TerminalFolder(ChatSession? session, Project? project)
    {
        string?[] folders = [session?.Workspace?.Folder, project?.Folder];
        foreach (string? folder in folders)
        {
            if (folder is not null && (UsesSampleData || Directory.Exists(folder)))
            {
                return folder;
            }
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>Commands in the terminal use the same files as the code view and the list of changes.</summary>
    public void TerminalKeyboardChanged(bool isInTerminal)
    {
        if (isInTerminal)
        {
            Code.Save();
            return;
        }
        ReloadFiles();
        ReloadCode();
        WindowThread.Start(() => ReloadBranches());
    }

    /// <summary>Stops the terminal of a session that is gone, unless something else still uses the folder.</summary>
    public void StopUnusedTerminalOf(ChatSession session)
    {
        if (session.Workspace is not { IsProjectFolder: false } workspace)
        {
            return;
        }
        bool isShared = Library.Sessions.Any(other => other.Workspace?.Folder == workspace.Folder);
        if (!isShared)
        {
            Terminals.Stop(workspace.Folder);
        }
    }
}

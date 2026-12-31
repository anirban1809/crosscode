namespace Crosscode;

/// <summary>Starts, opens, names and removes sessions.</summary>
public sealed partial class AppModel
{
    /// <summary>Sessions that are getting a better title, next to their normal work.</summary>
    private readonly Dictionary<Guid, CancellationTokenSource> titleWork = [];

    // MARK: Sessions

    public void OpenNewSession(Guid? projectId = null, Guid? groupId = null)
    {
        DiscardHandoff();
        if (projectId is { } id)
        {
            ChooseProject(id);
        }
        NewSession = NewSession with { GroupId = groupId };
        Page = new AppPage.NewSession();
    }

    public void ChooseProject(Guid projectId)
    {
        if (NewSession.ProjectId != projectId)
        {
            Guid? environmentId = Project(projectId)?.Environments.FirstOrDefault()?.Id;
            NewSession = NewSession with { ProjectId = projectId, EnvironmentId = environmentId };
        }
    }

    /// <summary>
    /// Opens the start of a new session about the selected text. It will stand below this session.
    /// Nothing is made yet, so the user can still go back without leaving an empty session behind.
    /// </summary>
    public void HandOffSelectedText(Guid sessionId)
    {
        if (Session(sessionId) is not { } session || SelectedText[sessionId] is not { } selection)
        {
            return;
        }
        ClearSelectedText(sessionId);
        OpenNewSession(session.ProjectId, session.GroupId);
        ChooseWorkPlaceForHandoff(session);

        // There is only one level, so a sub-session of a sub-session stands next to it.
        Guid mainSessionId = session.Id;
        if (session.ParentId is { } parentId && Session(parentId) is not null)
        {
            mainSessionId = parentId;
        }
        var quote = new QuotedText(selection.Quote.Text, session.Title);
        NewSession = NewSession with
        {
            EnvironmentId = session.EnvironmentId,
            Agent = session.Agent,
            PermissionMode = session.PermissionMode,
            Handoff = new Handoff(mainSessionId, quote)
        };
    }

    /// <summary>The new session works in the same kind of place, unless it could not start there.</summary>
    private void ChooseWorkPlaceForHandoff(ChatSession session)
    {
        if (IsInProjectFolder(session))
        {
            // The main session may still be working, or have changes that wait for a review.
            bool isTaken = ReasonFolderIsTaken(session.ProjectId) is not null;
            NewSession = NewSession with { WorkPlace = isTaken ? WorkPlace.SeparateCopy : WorkPlace.ProjectFolder };
            SetStartBranch(name: null, session.ProjectId);
        }
        else
        {
            NewSession = NewSession with { WorkPlace = WorkPlace.SeparateCopy };
            // The new copy then has everything that the main session committed.
            SetStartBranch(session.Workspace?.BranchName, session.ProjectId);
        }
    }

    /// <summary>Goes back to a normal new session, with the usual choices.</summary>
    public void DiscardHandoff()
    {
        if (NewSession.Handoff is null)
        {
            return;
        }
        ForgetChoicesForNewSession();
    }

    private void ForgetChoicesForNewSession()
    {
        NewSession = NewSession with { Handoff = null, Agent = null, PermissionMode = null, WorkPlace = null };
        if (NewSession.ProjectId is { } projectId)
        {
            SetStartBranch(name: null, projectId);
        }
    }

    /// <summary>The view that a session was started in.</summary>
    public MainViewKind HomeViewOf(ChatSession session)
    {
        return session.IsCodeThread ? MainViewKind.Code : MainViewKind.Chat;
    }

    /// <summary>Opens a session in the view that it was started in.</summary>
    public void OpenSession(Guid sessionId)
    {
        // Also when this session is open already, behind a question about selected lines.
        Code.Select(null);
        Page = new AppPage.Session(sessionId);
        if (Session(sessionId) is { } session)
        {
            View = HomeViewOf(session);
        }
    }

    public void StartNewSession()
    {
        string message = NewSession.Message.Trim();
        bool isAboutCode = AttachedCode is not null || OpenedFile is not null;
        if (isAboutCode && Code.Place?.ProjectId is { } codeProjectId)
        {
            // The code can be from another project than the last new session.
            ChooseProject(codeProjectId);
        }
        if (message.Length == 0 || MakeNewSession(MakeFirstTitle(message)) is not { } session)
        {
            return;
        }
        CodeSelection? selection = AttachedCode;
        QuotedText? quote = NewSession.Handoff?.Quote;
        bool hasSelection = selection is not null || quote is not null;
        OpenFile? fileToSend = hasSelection ? null : OpenedFile;
        ValueList<DraftImage> images = NewSession.Images;
        ClearNewSession();
        Open(session, message, images, selection: selection, quote: quote, openFile: fileToSend);
    }

    /// <summary>Starts a session with a plugin in it. The agent gets nothing until the user sends a message.</summary>
    public void StartNewSession(PluginMention mention)
    {
        bool isAboutCode = AttachedCode is not null || OpenedFile is not null;
        if (isAboutCode && Code.Place?.ProjectId is { } codeProjectId)
        {
            ChooseProject(codeProjectId);
        }
        if (MakeNewSession(mention.Manifest.Name) is not { } session)
        {
            // Without a project there is no session yet. On its own page, the plugin can ask for one.
            OpenPlugin(mention.Manifest.Id);
            return;
        }
        // What the user added to their message is for the first one to the agent.
        DraftImages[session.Id] = NewSession.Images;
        AttachedText[session.Id] = NewSession.Handoff?.Quote;
        RewoundCode[session.Id] = AttachedCode;
        ClearNewSession();
        Library = Library with { Sessions = Library.Sessions.Inserting(0, session) };
        IsShowingChanges = false;
        Page = new AppPage.Session(session.Id);
        OpenInChat(mention, session.Id);
    }

    /// <summary>
    /// Makes a session with the choices from the page of a new session.
    /// Null when there is no project or agent to work with.
    /// </summary>
    private ChatSession? MakeNewSession(string title)
    {
        if (NewSession.ProjectId is not { } projectId || NewSessionAgent is not { } agent)
        {
            return null;
        }
        return new ChatSession(title, projectId, NewSession.EnvironmentId, agent, NewSessionMode)
        {
            PermissionMode = NewSessionPermissionMode,
            WorkPlace = NewSessionWorkPlace,
            StartBranch = StartBranchOf(projectId),
            GroupId = NewSession.GroupId,
            ParentId = NewSession.Handoff?.ParentId,
            StartedInCodeView = View == MainViewKind.Code
        };
    }

    /// <summary>The next new session starts with the usual choices again.</summary>
    private void ClearNewSession()
    {
        Code.Select(null);
        NewSession = NewSession with { Message = "", Images = [] };
        ForgetChoicesForNewSession();
    }

    /// <summary>
    /// Adds a session and sends its first message. It is shown on its own page, unless otherPage has a place for it.
    /// </summary>
    private void Open(
        ChatSession session, string message, ValueList<DraftImage> images, AppPage? otherPage = null,
        CodeSelection? selection = null, QuotedText? quote = null, OpenFile? openFile = null)
    {
        Library = Library with { Sessions = Library.Sessions.Inserting(0, session) };
        IsShowingChanges = false;
        Page = otherPage ?? new AppPage.Session(session.Id);
        Send(message, session.Id, images, selection, quote, openFile);
        ImproveTitle(session, message, selection, quote, openFile);
    }

    /// <summary>
    /// The first line of the message. The session has this title until a model has written a better one.
    /// </summary>
    private static string MakeFirstTitle(string message)
    {
        const int maxCharacters = 46;
        return TitleWriter.CutAtWord(message.Lines()[0], maxCharacters);
    }

    /// <summary>Has a small model name the session, while the agent already works on the message.</summary>
    private void ImproveTitle(
        ChatSession session, string message, CodeSelection? selection, QuotedText? quote, OpenFile? openFile)
    {
        if (ChooseSmallModel(session) is not { } choice)
        {
            return;
        }
        string context = "";
        if (selection is not null)
        {
            context = selection.ExplanationForAgent;
        }
        else if (quote is not null)
        {
            context = quote.ExplanationForAgent;
        }
        else if (openFile is not null)
        {
            context = $"The user has {openFile.Path} open.";
        }
        var thisWork = new CancellationTokenSource();
        titleWork[session.Id] = thisWork;
        WindowThread.Start(() => WriteTitle(session, message, context, choice, thisWork.Token));
    }

    /// <summary>
    /// The model for small jobs next to this session. Null when its agent has none.
    /// Only the provider that the user chose for this session gets to see the conversation.
    /// </summary>
    private AgentChoice? ChooseSmallModel(ChatSession session)
    {
        HarnessKind harness = session.Agent.Harness;
        AgentModel? smallModel = Harness(harness)?.SmallModelFor(session.Agent);
        return smallModel is null ? null : new AgentChoice(harness, smallModel.Id);
    }

    private async Task WriteTitle(
        ChatSession session, string message, string context, AgentChoice choice, CancellationToken cancellationToken)
    {
        ValueMap<string, string> variables = VariablesFor(session);
        try
        {
            (string title, ValueList<UsageLimit> limits) = await Task.Run(
                () => titleWriter.WriteTitle(message, context, choice, variables, cancellationToken),
                CancellationToken.None);
            RecordUsage(limits, choice.Harness);
            // The user may have renamed the session in the meantime, and that name counts.
            if (Session(session.Id)?.Title == session.Title)
            {
                RenameSession(session.Id, title);
            }
        }
        catch (Exception)
        {
            // The session keeps its first title, which is good enough to work with.
            // Any real trouble with the agent also shows up in the chat itself.
        }
        titleWork.Remove(session.Id);
    }

    private ValueMap<string, string> VariablesFor(ChatSession session)
    {
        return EnvironmentFor(session)?.VariableValues ?? ValueMap<string, string>.Empty;
    }

    public void RenameSession(Guid sessionId, string title)
    {
        UpdateSession(sessionId, session => session with { Title = title });
        Save();
    }

    /// <summary>Takes a session off the list. Its branch and files stay on disk.</summary>
    public void RemoveFromList(Guid sessionId)
    {
        Stop(sessionId);
        titleWork.GetValueOrDefault(sessionId)?.Cancel();
        workWaitingForSignIn.Remove(sessionId);
        ClearSuggestions(sessionId);
        bool isOnScreen = SelectedSession?.Id == sessionId;
        ChatSession? removedSession = Session(sessionId);
        Library = Library with { Sessions = Library.Sessions.RemovingWhere(session => session.Id == sessionId) };
        if (removedSession is not null)
        {
            Storage.RemoveImages(removedSession.Items);
            Plugins.CloseInChat(removedSession.Items);
            StopUnusedTerminalOf(removedSession);
        }
        Save();
        if (isOnScreen)
        {
            Page = new AppPage.NewSession();
        }
    }

    public void SetPermissionMode(PermissionMode mode, Guid sessionId)
    {
        UpdateSession(sessionId, session => session with { PermissionMode = mode });
        Save();
    }

    public void SetAgent(AgentChoice agent, Guid sessionId)
    {
        if (Session(sessionId) is not { } session)
        {
            return;
        }
        ChatSession changedSession = session with { Agent = agent };
        if (session.Agent.Harness != agent.Harness)
        {
            // The waiting message was for the earlier agent.
            workWaitingForSignIn.Remove(sessionId);
            changedSession = changedSession with
            {
                // One agent can't open another agent's conversation, so it gets a copy.
                AgentSessionId = null,
                ContextUsage = null,
                Items = session.Items.AddSwitch(agent.Harness)
            };
        }
        UpdateSession(sessionId, _ => changedSession);
        Save();
    }
}

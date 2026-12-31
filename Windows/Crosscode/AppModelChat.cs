using System.Threading.Channels;

namespace Crosscode;

/// <summary>Sends the user's messages to the agent, and shows the answers.</summary>
public sealed partial class AppModel
{
    /// <summary>Long conversations are cut to this size when another agent takes over.</summary>
    private const int MaxTranscriptCharacters = 12_000;

    /// <summary>Sessions that are getting suggestions, after an answer.</summary>
    private readonly Dictionary<Guid, CancellationTokenSource> suggestionWork = [];

    /// <summary>The open file that each session's agent got last, so that the same text is not sent twice.</summary>
    private readonly Dictionary<Guid, OpenFile> sentFiles = [];

    // MARK: Selected text

    /// <summary>
    /// Only one message can have selected text. Selecting nothing, such as with a click, clears it.
    /// </summary>
    /// <param name="text">The text that is selected.</param>
    /// <param name="ranges">Where it is in the message, as it is shown.</param>
    /// <param name="itemId">The message that the text is in.</param>
    /// <param name="sessionId">The session of that message.</param>
    public void SelectText(string text, ValueList<TextSpan> ranges, Guid itemId, Guid sessionId)
    {
        string trimmedText = text.Trim();
        SelectedText[sessionId] = trimmedText.Length == 0
            ? null
            : new SelectedText(itemId, ranges, new QuotedText(trimmedText));
    }

    public void ClearSelectedText(Guid sessionId) => SelectedText[sessionId] = null;

    /// <summary>
    /// Makes the next message in this chat about the selected text. It replaces text that was added before.
    /// </summary>
    public void AttachSelectedText(Guid sessionId)
    {
        if (SelectedText[sessionId] is { } selection)
        {
            AttachedText[sessionId] = selection.Quote;
            ClearSelectedText(sessionId);
        }
    }

    public void DetachText(Guid sessionId) => AttachedText[sessionId] = null;

    // MARK: Talking to the agent

    /// <summary>Does nothing while the session is working.</summary>
    public void Send(
        string message, Guid sessionId, ValueList<DraftImage>? images = null, CodeSelection? selection = null,
        QuotedText? quote = null, OpenFile? openFile = null)
    {
        if (IsWorking(sessionId))
        {
            return;
        }
        ValueList<AttachedImage> savedImages;
        try
        {
            savedImages = Storage.SaveImages(images ?? []);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not save your pictures: {error.Message}";
            // Puts the message back in the box, so that the user can try again.
            Drafts[sessionId] = message;
            DraftImages[sessionId] = images;
            return;
        }
        ClearSuggestions(sessionId);
        // The agent has to see the same code as the user.
        Code.Save();
        // The copy for a new agent must not repeat the message being sent now.
        ValueList<ChatItem> earlierItems = Session(sessionId)?.Items ?? [];
        if (selection is not null)
        {
            Append(new ChatItemContent.Code(selection), sessionId);
        }
        // Showing the same file above every reply would only fill up the chat.
        if (openFile is not null && openFile.Path != earlierItems.LatestFilePath())
        {
            Append(new ChatItemContent.OpenFile(openFile.Path), sessionId);
        }
        if (quote is not null)
        {
            Append(new ChatItemContent.Quote(quote), sessionId);
        }
        if (!savedImages.IsEmpty)
        {
            Append(new ChatItemContent.Images(savedImages), sessionId);
        }
        var messageItem = new ChatItem(new ChatItemContent.User(message));
        UpdateSession(sessionId, session => session with
        {
            Items = session.Items.Adding(messageItem),
            UpdatedAt = DateTimeOffset.Now
        });
        if (IsFolderTaken(sessionId))
        {
            return;
        }
        var newMessage = new NewMessage(message, messageItem.Id, earlierItems)
        {
            ImagePaths = savedImages.Select(image => image.Path).ToValueList(),
            Selection = selection,
            Quote = quote,
            OpenFile = openFile,
            Plugin = ChatPluginFor(message)
        };
        Run(sessionId, "Getting ready", token => AnswerNewMessage(newMessage, sessionId, token), recordsFiles: true);
    }

    /// <summary>What the user sent, with everything that goes with it.</summary>
    /// <param name="Text">The message as the user typed it.</param>
    /// <param name="ItemId">The entry of the message in the chat.</param>
    /// <param name="EarlierItems">The conversation before this message.</param>
    private sealed record NewMessage(string Text, Guid ItemId, ValueList<ChatItem> EarlierItems)
    {
        public ValueList<string> ImagePaths { get; init; } = [];
        public CodeSelection? Selection { get; init; }
        public QuotedText? Quote { get; init; }
        public OpenFile? OpenFile { get; init; }
        /// <summary>Null when the message uses no chat plugin.</summary>
        public ChatPluginMessage? Plugin { get; init; }
    }

    private async Task AnswerNewMessage(NewMessage message, Guid sessionId, CancellationToken cancellationToken)
    {
        string textForAgent = message.Plugin?.TextForAgent
            ?? await AddSkill(message.Text, sessionId, cancellationToken);
        if (message.Quote is not null)
        {
            textForAgent = $"{message.Quote.ExplanationForAgent}\n\n{textForAgent}";
        }
        textForAgent = await AddCode(message.Selection, textForAgent, sessionId, cancellationToken);
        textForAgent = await AddOpenFile(message.OpenFile, textForAgent, sessionId, cancellationToken);
        Workspace workspace = await PrepareWorkspace(sessionId, cancellationToken);
        await RecordFilesBeforeChange(sessionId, workspace, cancellationToken);
        await RecordFilesBeforeAnswer(message.ItemId, sessionId, workspace, cancellationToken);
        // A plugin says before it is installed whether it changes files. One that doesn't has no use for steps.
        bool canEditFiles = message.Plugin?.CanEditFiles ?? true;
        if (Session(sessionId)?.Mode == SessionMode.Steps && canEditFiles)
        {
            await AnswerInSteps(textForAgent, message.ImagePaths, sessionId, workspace, cancellationToken);
            return;
        }
        await AnswerInChat(
            textForAgent, message.ImagePaths, message.EarlierItems, canEditFiles, sessionId, workspace,
            cancellationToken);
        if (message.OpenFile is not null)
        {
            // Only now is it certain that the agent got it.
            sentFiles[sessionId] = message.OpenFile;
        }
        SuggestNextActions(sessionId);
    }

    public void Stop(Guid sessionId) => runningWork.GetValueOrDefault(sessionId)?.Cancel();

    // MARK: Suggestions

    /// <summary>
    /// Has a small model suggest what to ask next. "Step by step" has its own buttons for that.
    /// </summary>
    private void SuggestNextActions(Guid sessionId)
    {
        if (!AppSettings.SuggestsActions || Session(sessionId) is not { } session
            || ChooseSmallModel(session) is not { } choice)
        {
            return;
        }
        var thisWork = new CancellationTokenSource();
        suggestionWork[sessionId] = thisWork;
        WindowThread.Start(() => WriteSuggestions(session, choice, thisWork.Token));
    }

    private async Task WriteSuggestions(ChatSession session, AgentChoice choice, CancellationToken cancellationToken)
    {
        ValueMap<string, string> variables = VariablesFor(session);
        try
        {
            (ValueList<string> newSuggestions, ValueList<UsageLimit> limits) = await Task.Run(
                () => suggestionWriter.WriteSuggestions(session.Items, choice, variables, cancellationToken),
                CancellationToken.None);
            RecordUsage(limits, choice.Harness);
            // The user may have sent another message in the meantime.
            if (!cancellationToken.IsCancellationRequested)
            {
                Suggestions[session.Id] = newSuggestions;
            }
        }
        catch (Exception)
        {
            // The answer is complete without suggestions, so there is nothing to tell the user.
        }
    }

    private void ClearSuggestions(Guid sessionId)
    {
        suggestionWork.GetValueOrDefault(sessionId)?.Cancel();
        suggestionWork.Remove(sessionId);
        Suggestions[sessionId] = null;
    }

    /// <summary>Puts a suggestion in the message box. The user can still change it before sending it.</summary>
    public void UseSuggestion(string suggestion, Guid sessionId) => Drafts[sessionId] = suggestion;

    // MARK: Code that goes with a message

    private async Task<string> AddCode(
        CodeSelection? selection, string message, Guid sessionId, CancellationToken cancellationToken)
    {
        if (selection is null)
        {
            return message;
        }
        if (Session(sessionId) is { Workspace: null } session && MayHaveOtherFiles(session))
        {
            // The agent is about to get its own copy, made from a commit, or another branch.
            bool hasEdits = await HasUncommittedEdits(selection.Path, session, cancellationToken);
            selection = selection with { HasUncommittedEdits = hasEdits };
        }
        return $"{selection.ExplanationForAgent}\n\n{message}";
    }

    private async Task<string> AddOpenFile(
        OpenFile? openFile, string message, Guid sessionId, CancellationToken cancellationToken)
    {
        if (openFile is null || Session(sessionId) is not { } session || Project(session.ProjectId) is null)
        {
            return message;
        }
        bool hasUncommittedEdits =
            MayHaveOtherFiles(session) && await HasUncommittedEdits(openFile.Path, session, cancellationToken);
        // Without an agent session, the agent does not remember the earlier messages.
        bool wasSentBefore =
            session.AgentSessionId is not null && sentFiles.GetValueOrDefault(sessionId) == openFile;
        return $"{openFile.ExplanationForAgent(hasUncommittedEdits, wasSentBefore)}\n\n{message}";
    }

    private async Task<bool> HasUncommittedEdits(string path, ChatSession session, CancellationToken cancellationToken)
    {
        if (Project(session.ProjectId) is not { } project)
        {
            return false;
        }
        var folder = new CodeFolder(project.Folder, project.UsesGit);
        return await Task.Run(
            () => folder.HasUncommittedEdits(path, session.StartBranch, cancellationToken), CancellationToken.None);
    }

    /// <summary>
    /// In the project folder, the agent sees the same files as the user,
    /// unless the folder is about to switch to another branch.
    /// </summary>
    private bool MayHaveOtherFiles(ChatSession session)
    {
        bool isAboutToSwitch = session.Workspace is null && session.StartBranch is not null;
        return !IsInProjectFolder(session) || isAboutToSwitch;
    }

    // MARK: Sharing the project folder

    /// <summary>
    /// Sessions that work in the project folder share it. Two of them can't change it
    /// at the same time, because nobody could tell whose changes are whose.
    /// Returns the reason why this session has to wait, or null when it can start.
    /// </summary>
    private string? ReasonToWait(Guid sessionId)
    {
        if (Session(sessionId) is not { } session || !IsInProjectFolder(session))
        {
            return null;
        }
        return ReasonFolderIsTaken(session.ProjectId, ignoredId: sessionId);
    }

    /// <summary>Null when no session is using the project folder.</summary>
    private string? ReasonFolderIsTaken(Guid projectId, Guid? ignoredId = null)
    {
        foreach (ChatSession other in Library.Sessions)
        {
            if (other.Id == ignoredId || other.ProjectId != projectId || !IsInProjectFolder(other))
            {
                continue;
            }
            if (IsWorking(other.Id))
            {
                return $"\"{other.Title}\" is working in this folder. Wait until it is done, then try again.";
            }
            if (other.HasChanges)
            {
                return $"\"{other.Title}\" has changes in this folder. Keep or discard those first, then try again.";
            }
        }
        return null;
    }

    /// <summary>Checked before any work starts, so that of two sessions the first one gets the folder.</summary>
    private bool IsFolderTaken(Guid sessionId)
    {
        if (ReasonToWait(sessionId) is not { } reason)
        {
            return false;
        }
        Append(new ChatItemContent.Problem(reason), sessionId);
        Save();
        return true;
    }

    /// <summary>True when the session works in the project folder, or will once it starts.</summary>
    public bool IsInProjectFolder(ChatSession session) => session.WorksInProjectFolder(Project(session.ProjectId));

    /// <summary>
    /// In the project folder, the user may have edited files since the last change.
    /// Recording them first keeps them out of the agent's changes, and safe from "Discard".
    /// </summary>
    private async Task RecordFilesBeforeChange(
        Guid sessionId, Workspace workspace, CancellationToken cancellationToken)
    {
        if (!workspace.IsProjectFolder || Session(sessionId)?.HasChanges == true)
        {
            return;
        }
        await Task.Run(
            () => new Worktree(workspace, Storage).CommitAll("Before a change", cancellationToken),
            CancellationToken.None);
    }

    /// <summary>Gets the session's folder ready, the first time it is needed.</summary>
    private async Task<Workspace> PrepareWorkspace(Guid sessionId, CancellationToken cancellationToken)
    {
        if (Session(sessionId) is not { } session || Project(session.ProjectId) is not { } project)
        {
            throw new CrosscodeError("This session's project is no longer in Crosscode.");
        }
        if (session.Workspace is not null)
        {
            return session.Workspace;
        }

        Workspace workspace;
        if (IsInProjectFolder(session))
        {
            if (session.StartBranch is { } startBranch)
            {
                Activity[sessionId] = $"Switching to {startBranch}";
                await Task.Run(
                    () => new Git(project.Folder).SwitchBranch(startBranch, cancellationToken), CancellationToken.None);
                ReloadCode();
            }
            Activity[sessionId] = "Reading the project folder";
            workspace = await Task.Run(
                () => Workspace.UseFolder(project, Storage, cancellationToken), CancellationToken.None);
        }
        else
        {
            Activity[sessionId] = "Making a copy of the project";
            string branchPrefix = AppSettings.BranchPrefix;
            workspace = await Task.Run(
                () => Workspace.Create(
                    session.Title, project.Folder, Storage, branchPrefix, session.StartBranch, cancellationToken),
                CancellationToken.None);
        }
        UpdateSession(sessionId, current => current with { Workspace = workspace });
        return workspace;
    }

    // MARK: One answer

    /// <param name="canEditFiles">False when this one answer must not change files, whatever the session allows.</param>
    private async Task AnswerInChat(
        string message, ValueList<string> imagePaths, ValueList<ChatItem> earlierItems, bool canEditFiles,
        Guid sessionId, Workspace workspace, CancellationToken cancellationToken)
    {
        if (Session(sessionId) is not { } session)
        {
            return;
        }
        ValueList<FileDiff> filesBefore = await ReadUncommittedDiff(workspace, cancellationToken);
        string fullMessage = AddInstructions(AddTranscript(earlierItems, message, session), session);
        var turn = new ChatTurn(
            fullMessage, CanEditFiles: canEditFiles && session.Mode != SessionMode.Ask, workspace.Folder,
            session.Agent.ModelId, session.AgentSessionId)
        {
            Effort = session.Agent.Effort,
            ExtraEnvironment = VariablesFor(session),
            ImagePaths = imagePaths,
            Permissions = PermissionsFor(session),
            ShouldKeepChecklist = true
        };

        Activity[sessionId] = "Thinking";
        // Keeps the events in the order in which the agent sent them.
        Channel<ChatEvent> events = Channel.CreateUnbounded<ChatEvent>();
        Task showing = ShowEvents(events.Reader, sessionId);
        ChatReply reply;
        try
        {
            IChatAgent agent = AgentFactory.MakeAgent(session.Agent.Harness);
            reply = await Task.Run(
                () => agent.Chat(turn, chatEvent => events.Writer.TryWrite(chatEvent), cancellationToken),
                CancellationToken.None);
        }
        finally
        {
            // Show everything the agent said before showing what went wrong.
            events.Writer.TryComplete();
            await showing;
        }

        RecordUsage(reply.Limits, session.Agent.Harness);
        UpdateSession(sessionId, current => current with
        {
            AgentSessionId = reply.SessionId,
            ContextUsage = reply.ContextUsage
        });

        ValueList<FileDiff> filesNow = await ReadUncommittedDiff(workspace, cancellationToken);
        if (filesNow != filesBefore)
        {
            await ShowNewChanges(filesNow, sessionId, workspace, cancellationToken);
        }
    }

    /// <summary>An agent that joins later has not seen the conversation, so include it once.</summary>
    private static string AddTranscript(ValueList<ChatItem> items, string message, ChatSession session)
    {
        string transcript = items.Transcript(MaxTranscriptCharacters);
        if (session.AgentSessionId is not null || transcript.Length == 0)
        {
            return message;
        }
        return $"""
            Here is the conversation so far. The files already contain any changes it mentions.

            {transcript}

            The user now says:
            {message}
            """;
    }

    /// <summary>Tells an agent that is new to the session how to work in it.</summary>
    private static string AddInstructions(string message, ChatSession session)
    {
        if (session.Instructions is null || session.AgentSessionId is not null)
        {
            return message;
        }
        return $"""
            These are the instructions for this conversation. Follow them, and do not repeat them to the user.

            {session.Instructions}

            The user's message:
            {message}
            """;
    }

    /// <summary>
    /// Shows what the agent says, until it is done. This only changes what is on screen. The conversation
    /// is saved once, when the work ends.
    /// </summary>
    private async Task ShowEvents(ChannelReader<ChatEvent> events, Guid sessionId)
    {
        bool isMessageOpen = false;
        await foreach (ChatEvent chatEvent in events.ReadAllAsync())
        {
            if (Session(sessionId) is { } session)
            {
                ValueList<ChatItem> items = session.Items.Apply(chatEvent, ref isMessageOpen);
                UpdateSession(sessionId, _ => session with { Items = items });
            }
            if (IsWorking(sessionId))
            {
                Activity[sessionId] = DescribeActivity(chatEvent);
            }
        }
    }

    private static string DescribeActivity(ChatEvent chatEvent) => chatEvent switch
    {
        ChatEvent.ToolStarted started => started.Tool.Title,
        ChatEvent.TextAdded => "Writing",
        _ => "Thinking"
    };

    // MARK: Changes after an answer

    private void OpenChangesIfWanted()
    {
        if (Page is AppPage.PluginDraft)
        {
            // The preview of the plugin is there.
            return;
        }
        if (AppSettings.OpensChanges)
        {
            IsShowingChanges = true;
        }
    }

    /// <summary>Adds the changed files to the chat, and shows them next to it.</summary>
    private void ShowChangedFiles(ValueList<FileDiff> changedFiles, Guid sessionId)
    {
        UpdateSession(sessionId, session => session with { HasChanges = !changedFiles.IsEmpty });
        if (SelectedSession?.Id == sessionId)
        {
            Files = changedFiles;
            OpenChangesIfWanted();
        }
    }

    private static ChatItemContent.Changes ListChanges(ValueList<FileDiff> changedFiles)
    {
        return new ChatItemContent.Changes(changedFiles.Select(file => new ChangedFile(file)).ToValueList());
    }

    private async Task ShowNewChanges(
        ValueList<FileDiff> changedFiles, Guid sessionId, Workspace workspace, CancellationToken cancellationToken)
    {
        Append(ListChanges(changedFiles), sessionId);
        ShowChangedFiles(changedFiles, sessionId);

        if (!AppSettings.RunsChecks || Session(sessionId) is not { } session
            || EnvironmentFor(session) is not { } environment)
        {
            return;
        }
        if (environment.CheckCommand.Length > 0)
        {
            Activity[sessionId] = $"Running {environment.CheckCommand}";
        }
        CheckResult? check = await Task.Run(
            () => StepEngine.RunCommand(
                environment.CheckCommand, workspace.Folder, environment.VariableValues, cancellationToken),
            CancellationToken.None);
        if (check is not null)
        {
            Append(new ChatItemContent.Check(check), sessionId);
        }
    }

    public void AskToFix(CheckResult check, Guid sessionId)
    {
        const int maxOutputCharacters = 4_000;
        string output = check.Output.Last(maxOutputCharacters);
        Send($"`{check.Command}` failed. Please fix it.\n\n```\n{output}\n```", sessionId);
    }
}

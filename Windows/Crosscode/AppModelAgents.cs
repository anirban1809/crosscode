namespace Crosscode;

/// <summary>What Crosscode knows about the agents, signing in to them, and installing programs.</summary>
public sealed partial class AppModel
{
    // MARK: Harnesses

    public void RefreshHarnesses()
    {
        foreach (HarnessKind kind in HarnessKinds.All)
        {
            WindowThread.Start(() => RefreshHarness(kind));
        }
    }

    private async Task RefreshHarness(HarnessKind kind)
    {
        HarnessInfo info = await Task.Run(() => HarnessChecker.Check(kind));
        if (Harnesses.IndexWhere(known => known.Kind == kind) is not { } index)
        {
            return;
        }
        if (info.Limits.IsEmpty)
        {
            // Claude Code only reports this while it works, so keep the last known value.
            info = info with { Limits = Harnesses[index].Limits };
        }
        Harnesses = Harnesses.Replacing(index, info);
    }

    public HarnessInfo? Harness(HarnessKind kind) => Harnesses.FirstOrDefault(harness => harness.Kind == kind);

    /// <summary>Empty when the effort of this agent's model can't be changed.</summary>
    public ValueList<EffortLevel> EffortLevelsOf(AgentChoice agent)
    {
        return Harness(agent.Harness)?.ModelWithId(agent.ModelId)?.EffortLevels ?? [];
    }

    /// <summary>The agent for a new session: the user's choice, or the first one that is ready.</summary>
    public AgentChoice? NewSessionAgent => NewSession.Agent ?? DefaultAgent;

    public bool IsAgentReady => NewSessionAgent is { } agent && Harness(agent.Harness)?.IsReady == true;

    /// <summary>Comes from the Settings page.</summary>
    public SessionMode NewSessionMode => AppSettings.Mode;

    public PermissionMode NewSessionPermissionMode
    {
        get
        {
            if (NewSession.PermissionMode is { } mode)
            {
                return mode;
            }
            if (AttachedCode is null)
            {
                return AppSettings.PermissionMode;
            }
            // Most questions about selected code need no change, so ask before making one.
            return AppSettings.PermissionMode.Adjusted(HarnessKind.ClaudeCode, SessionMode.Ask);
        }
    }

    public WorkPlace NewSessionWorkPlace => NewSession.WorkPlace ?? AppSettings.WorkPlace;

    /// <summary>The agent from the Settings page, unless it was removed from this computer.</summary>
    public AgentChoice? DefaultAgent
    {
        get
        {
            if (AppSettings.Agent is { } agent && Harness(agent.Harness)?.IsReady == true)
            {
                return agent;
            }
            HarnessInfo? firstReady = Harnesses.FirstOrDefault(harness => harness.IsReady);
            return firstReady is null ? null : new AgentChoice(firstReady.Kind, firstReady.DefaultModel?.Id);
        }
    }

    public void SetDefaultAgent(AgentChoice agent)
    {
        AppSettings.Agent = agent;
        NewSession = NewSession with { Agent = null };
    }

    /// <summary>Another installed agent that can check this one's work.</summary>
    public HarnessInfo? ReviewerFor(ChatSession session)
    {
        return Harnesses.FirstOrDefault(harness => harness.IsReady && harness.Kind != session.Agent.Harness);
    }

    private void RecordUsage(ValueList<UsageLimit> limits, HarnessKind kind)
    {
        if (limits.IsEmpty || Harnesses.IndexWhere(harness => harness.Kind == kind) is not { } index)
        {
            return;
        }
        Harnesses = Harnesses.Updating(index, harness => harness with { Limits = limits });
    }

    // MARK: Signing in

    /// <param name="Harness">The agent that the user has to sign in to.</param>
    /// <param name="ChatItemId">The entry in the chat that asks the user to sign in.</param>
    /// <param name="FirstActivity">What the session shows when the work starts again.</param>
    /// <param name="Work">What stopped, from its start.</param>
    private sealed record WaitingWork(
        HarnessKind Harness, Guid ChatItemId, string FirstActivity, Func<CancellationToken, Task> Work);

    /// <summary>
    /// Work that stopped because the user was not signed in, for each session.
    /// It is not saved, so it is gone after the app closes.
    /// </summary>
    private readonly Dictionary<Guid, WaitingWork> workWaitingForSignIn = [];

    /// <summary>The session that sent the user to Settings to add a key.</summary>
    private Guid? sessionWaitingForKey;

    /// <summary>
    /// Signs in to an agent. The session's environment can have its own account.
    /// Afterwards, the message that this session could not answer is sent again.
    /// </summary>
    public void SignIn(HarnessKind harness, ChatSession? session = null)
    {
        if (harness.UsesApiKey())
        {
            sessionWaitingForKey = session?.Id;
            OpenSettings();
            Page = new AppPage.Settings(SettingsPage.Agents);
            return;
        }
        WorkEnvironment? environment = session is null ? null : EnvironmentFor(session);
        ValueMap<string, string> variables = environment?.VariableValues ?? ValueMap<string, string>.Empty;
        AgentSignIn.Start(harness, variables, () =>
        {
            // Another account can have other models.
            WindowThread.Start(() => RefreshHarness(harness));
            if (session is not null && ContinueAfterSignIn(harness, session.Id))
            {
                // The chat shows that the agent is working, so the dialog has nothing to add.
                AgentSignIn.Close();
            }
        });
    }

    /// <summary>
    /// Does the work again that stopped because the user was not signed in.
    /// Returns false when there is no such work, or when it can't start now.
    /// </summary>
    private bool ContinueAfterSignIn(HarnessKind harness, Guid sessionId)
    {
        bool hasWork = workWaitingForSignIn.TryGetValue(sessionId, out WaitingWork? waiting);
        if (!hasWork || waiting!.Harness != harness || IsWorking(sessionId))
        {
            return false;
        }
        if (IsFolderTaken(sessionId))
        {
            return false;
        }
        UpdateSession(sessionId, session => session with
        {
            Items = session.Items.RemovingWhere(item => item.Id == waiting.ChatItemId)
        });
        Run(sessionId, waiting.FirstActivity, waiting.Work, recordsFiles: true);
        return true;
    }

    /// <summary>Fails when OpenRouter does not accept the key, and then does not save it.</summary>
    public async Task SaveOpenRouterKey(string key, CancellationToken cancellationToken = default)
    {
        await Task.Run(() => new OpenRouterModels().CheckKey(key, cancellationToken), CancellationToken.None);
        OpenRouterKey.Shared.Save(key);
        await RefreshHarness(HarnessKind.OpenRouter);
        if (sessionWaitingForKey is { } sessionId && ContinueAfterSignIn(HarnessKind.OpenRouter, sessionId))
        {
            OpenSession(sessionId);
        }
        sessionWaitingForKey = null;
    }

    public void RemoveOpenRouterKey()
    {
        OpenRouterKey.Shared.Remove();
        WindowThread.Start(() => RefreshHarness(HarnessKind.OpenRouter));
    }

    // MARK: Installing programs

    /// <summary>Stops the installer that is running. Null when there is none.</summary>
    private CancellationTokenSource? installWork;

    public void OfferInstallation(HarnessKind kind)
    {
        Installation = new Installation(InstallRecipe.OfficialFor(kind));
    }

    public void OfferInstallation(LanguageServerKind server)
    {
        var offer = new Installation(Code.Help.InstallRecipeFor(server)) { NextServer = server };
        Installation = AskingForNeededProgram(offer, [server.Installation.NeededProgram]);
    }

    /// <param name="tool">The tool to install.</param>
    /// <param name="nextServer">
    /// The language server that the user wanted to install, when it needs this tool first. Null when there is none.
    /// </param>
    public void OfferInstallation(DeveloperTool tool, LanguageServerKind? nextServer = null)
    {
        var offer = new Installation(InstallRecipe.OfficialFor(tool)) { NextServer = nextServer };
        Installation = AskingForNeededProgram(offer, tool.NeededPrograms);
    }

    private static Installation AskingForNeededProgram(Installation offer, ValueList<NeededProgram> neededPrograms)
    {
        NeededProgram? missingProgram = neededPrograms.FirstOrDefault(program => program.IsMissing);
        return missingProgram is null
            ? offer
            : offer with { Phase = new InstallationPhase.NeedsProgram(missingProgram) };
    }

    /// <summary>Finds out which languages the project of a new session uses.</summary>
    public void ReadProjectLanguages()
    {
        if (!UsesSampleData)
        {
            string? folder = Project(NewSession.ProjectId)?.Folder;
            WindowThread.Start(() => DeveloperTools.ReadProject(folder));
        }
    }

    /// <summary>Runs the install command. The user has seen it and pressed Install.</summary>
    public void ConfirmInstallation()
    {
        if (Installation?.Recipe is not { } recipe)
        {
            return;
        }
        ShowInstallationPhase(new InstallationPhase.Running("Downloading..."));
        var thisWork = new CancellationTokenSource();
        installWork = thisWork;
        WindowThread.Start(() => InstallProgram(recipe, thisWork));
    }

    private async Task InstallProgram(InstallRecipe recipe, CancellationTokenSource thisWork)
    {
        InstallationPhase result;
        try
        {
            void ShowLine(string line) => WindowThread.Post(() => ShowInstallProgress(line, thisWork));
            await Task.Run(() => ProgramInstaller.Install(recipe, ShowLine, thisWork.Token), CancellationToken.None);
            await UseInstalledProgram(recipe, thisWork.Token);
            result = new InstallationPhase.Finished();
        }
        catch (OperationCanceledException) when (thisWork.IsCancellationRequested)
        {
            // The user closed the dialog, so there is nothing left to show.
            return;
        }
        catch (Exception error)
        {
            result = new InstallationPhase.Failed(error.Message);
        }
        // The user may have closed the dialog at the last moment, and opened it for something else.
        if (installWork == thisWork)
        {
            installWork = null;
            ShowInstallationPhase(result);
        }
    }

    /// <summary>Fails when the program is still missing after its installer ended.</summary>
    private async Task UseInstalledProgram(InstallRecipe recipe, CancellationToken cancellationToken)
    {
        bool isMissing;
        string programName;
        switch (recipe.Target)
        {
            case InstallTarget.Harness { Kind: var kind }:
                await RefreshHarness(kind);
                // OpenRouter works through the same program as Claude Code.
                if (kind == HarnessKind.ClaudeCode)
                {
                    await RefreshHarness(HarnessKind.OpenRouter);
                }
                isMissing = Harness(kind)?.Status is HarnessInfoStatus.NotInstalled;
                programName = kind.CommandName();
                break;
            case InstallTarget.LanguageServer { Kind: var server }:
                FoundLanguageServer? found = await Task.Run(
                    () => server.FindOnThisComputer(recipe.Folder, cancellationToken), CancellationToken.None);
                isMissing = found is null;
                programName = server.Commands[0].Program;
                break;
            case InstallTarget.Tool { Kind: var tool }:
                await DeveloperTools.Look();
                isMissing = DeveloperTools.IsMissing(tool);
                programName = tool.Programs[0];
                break;
            default:
                return;
        }
        if (isMissing)
        {
            throw new CrosscodeError($"The installer finished, but Crosscode can't find \"{programName}\".");
        }
        if (recipe.Target is InstallTarget.LanguageServer)
        {
            Code.Help.ServerWasInstalled();
            SetNextServer(null);
        }
        if (recipe.Target is InstallTarget.Tool installed && Installation?.NextServer is null)
        {
            SetNextServer(await FindMissingServer(installed.Kind, recipe.Folder, cancellationToken));
        }
    }

    /// <summary>Null when there is no language server for the tool, or when it is here already.</summary>
    private static async Task<LanguageServerKind?> FindMissingServer(
        DeveloperTool tool, string folder, CancellationToken cancellationToken)
    {
        if (tool.LanguageServer is not { } server)
        {
            return null;
        }
        FoundLanguageServer? found = await Task.Run(
            () => server.FindOnThisComputer(folder, cancellationToken), CancellationToken.None);
        // The user may have closed the dialog, and opened it for something else.
        cancellationToken.ThrowIfCancellationRequested();
        return found is null ? server : null;
    }

    private void SetNextServer(LanguageServerKind? server)
    {
        if (Installation is not null)
        {
            Installation = Installation with { NextServer = server };
        }
    }

    private void ShowInstallProgress(string line, CancellationTokenSource sender)
    {
        // Late lines must not replace the final result, or show up in another dialog.
        if (installWork == sender && Installation?.Phase is InstallationPhase.Running)
        {
            ShowInstallationPhase(new InstallationPhase.Running(line));
        }
    }

    private void ShowInstallationPhase(InstallationPhase phase)
    {
        if (Installation is not null)
        {
            Installation = Installation with { Phase = phase };
        }
    }

    public void CloseInstallation()
    {
        installWork?.Cancel();
        installWork = null;
        Installation = null;
    }
}

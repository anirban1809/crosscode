namespace Crosscode;

/// <summary>Opens, makes and installs plugins.</summary>
public sealed partial class AppModel
{
    // MARK: Looking things up

    /// <summary>The plugins that the user is making. The same as in the library.</summary>
    public ValueList<PluginDraft> PluginDrafts { get => Get(field); private set => Set(ref field, value); } = [];

    public PluginDraft? PluginDraft(Guid id) => PluginDrafts.FirstOrDefault(draft => draft.Id == id);

    /// <summary>Null for a normal session.</summary>
    public PluginDraft? PluginDraftOf(Guid sessionId)
    {
        return PluginDrafts.FirstOrDefault(draft => draft.SessionId == sessionId);
    }

    public InstalledPlugin? InstalledPlugin(string id) => Plugins.Installed.FirstOrDefault(plugin => plugin.Id == id);

    /// <summary>The installed plugins that the user may be typing the name of, such as "/rel".</summary>
    public ValueList<PluginManifest> PluginSuggestionsFor(string message)
    {
        if (!message.StartsWith('/'))
        {
            return [];
        }
        string typedText = message.ToLowerInvariant();
        return UsableManifests()
            .Where(manifest => manifest.TypedText.StartsWith(typedText, StringComparison.Ordinal))
            .ToValueList();
    }

    /// <summary>The plugin that this message opens, or null for a message to the agent.</summary>
    public PluginManifest? PluginTypedAs(string message)
    {
        string text = message.Trim().ToLowerInvariant();
        return PluginSuggestionsFor(text).FirstOrDefault(manifest => manifest.TypedText == text);
    }

    private List<PluginManifest> UsableManifests()
    {
        List<PluginManifest> manifests = [];
        foreach (InstalledPlugin plugin in Plugins.Installed)
        {
            if (plugin.Package is { } package)
            {
                manifests.Add(package.Manifest);
            }
        }
        return manifests;
    }

    /// <summary>The installed plugins that the user may be typing the name of, such as "@rel".</summary>
    public ValueList<PluginManifest> MentionSuggestionsFor(string message)
    {
        return PluginMention.SuggestionsFor(message, UsableManifests());
    }

    /// <summary>The plugin that this message uses in the chat, or null for an ordinary message.</summary>
    public PluginMention? PluginMentionIn(string message) => PluginMention.FindIn(message, UsableManifests());

    // MARK: About a plugin

    /// <summary>Shows what a plugin is for, who made it and which versions there are.</summary>
    public void OpenPluginInfo(string id)
    {
        ReloadPlugins();
        Plugins.InfoPart = PluginBrowserInfoPart.Readme;
        Page = new AppPage.PluginInfo(id);
        ReloadPluginVersions();
    }

    /// <summary>Reads the versions of the plugin that the user looks at. Does nothing on other pages.</summary>
    private void ReloadPluginVersions()
    {
        if (Page is AppPage.PluginInfo infoPage && !UsesSampleData)
        {
            Plugins.ForgetVersions();
            WindowThread.Start(() => ReadPluginVersions(infoPage));
        }
    }

    private async Task ReadPluginVersions(AppPage.PluginInfo infoPage)
    {
        ValueList<PluginVersion>? versions = null;
        string? problem = null;
        try
        {
            // Otherwise a plugin from before there were versions would have none.
            await Storage.KeepInstalledVersion(infoPage.Id);
            versions = await new PluginHistory(infoPage.Id, Storage).Versions();
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            problem = $"Crosscode could not read the versions: {error.Message}";
        }
        // The user may have opened another page in the meantime.
        if (Page == infoPage)
        {
            Plugins.Versions = versions;
            Plugins.VersionsProblem = problem;
        }
    }

    /// <summary>What this version changed. Null when that can't be read. The user then sees why.</summary>
    public async Task<ValueList<FileDiff>?> ChangesIn(PluginVersion version, string pluginId)
    {
        try
        {
            return await new PluginHistory(pluginId, Storage).ChangesIn(version);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not read what changed: {error.Message}";
            return null;
        }
    }

    /// <summary>Asks before it goes back, because an earlier version can have other permissions.</summary>
    public void AskToGoBack(PluginVersion version, string pluginId)
    {
        WindowThread.Start(async () =>
        {
            try
            {
                PluginPackage package = await new PluginHistory(pluginId, Storage).PackageOf(version);
                Plugins.Installation = new PluginBrowserInstallation(package, version);
            }
            catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
            {
                ErrorMessage = $"Crosscode could not read this version: {error.Message}";
            }
        });
    }

    /// <summary>Opens the draft of the plugin, with a request for the agent. The user still has to send it.</summary>
    public void AskForReadmeOf(string pluginId)
    {
        EditPlugin(pluginId);
        if (Page is not AppPage.PluginDraft draftPage || PluginDraft(draftPage.Id) is not { } draft)
        {
            return;
        }
        const string request = "Write a README.md for this plugin, and add \"pluginVersion\" to plugin.json. "
            + "PLUGIN_GUIDE.md says what belongs in them. The author is: ";
        if (string.IsNullOrEmpty(Drafts[draft.SessionId]))
        {
            Drafts[draft.SessionId] = request;
        }
    }

    // MARK: Opening

    public void OpenPlugins()
    {
        ReloadPlugins();
        Page = new AppPage.Plugins();
    }

    public void ReloadPlugins()
    {
        if (UsesSampleData)
        {
            return;
        }
        try
        {
            Plugins.Installed = Storage.InstalledPlugins();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The list stays as it was, which is most likely still right.
            ErrorMessage = $"Crosscode could not read your plugins: {error.Message}";
        }
    }

    /// <summary>
    /// Opens a plugin next to the chat on screen, when it is made for that. Otherwise it gets its own page.
    /// </summary>
    public void OpenPlugin(string id)
    {
        ReloadPlugins();
        if (InstalledPlugin(id)?.Package is not { } package)
        {
            ErrorMessage = InstalledPlugin(id)?.Problem ?? "This plugin is not installed any more.";
            return;
        }
        bool hasScreen = package.Manifest.Kind == PluginManifestKind.Ui;
        bool belongsNextToChat = hasScreen && package.Manifest.Place == PluginManifestPlace.Panel;
        if (belongsNextToChat && View == MainViewKind.Chat && Page is AppPage.Session sessionPage
            && Session(sessionPage.Id) is { } session)
        {
            IsShowingChanges = false;
            RunPlugin(package, session.ProjectId, PluginFolderOf(session.ProjectId, session), session.Id);
            return;
        }
        Guid? projectId = SelectedSession?.ProjectId ?? NewSession.ProjectId;
        Page = new AppPage.Plugin(id);
        if (hasScreen)
        {
            RunPlugin(package, projectId, PluginFolderOf(projectId), sessionId: null);
        }
    }

    /// <summary>Starts the open plugin again, for another project or after a problem.</summary>
    public void ReopenPlugin(Guid? projectId)
    {
        if (Page is AppPage.Plugin pluginPage && InstalledPlugin(pluginPage.Id)?.Package is { } package)
        {
            RunPlugin(package, projectId, PluginFolderOf(projectId), sessionId: null);
        }
    }

    /// <param name="package">The plugin to run.</param>
    /// <param name="projectId">The project that it works with.</param>
    /// <param name="folder">The files that it sees.</param>
    /// <param name="sessionId">The chat that it stands next to. Null when it has its own page.</param>
    private void RunPlugin(PluginPackage package, Guid? projectId, CodeFolder? folder, Guid? sessionId)
    {
        var actions = new PluginRunAppActions(
            DraftMessage: text => DraftMessage(text, sessionId, projectId),
            StartSession: text => DraftMessage(text, sessionId: null, projectId),
            OpenFile: (path, line) => OpenFileOfPlugin(path, line, projectId));
        var newRun = new PluginRun(package, projectId, actions);
        PluginServices services = MakePluginServices(
            package, package.Manifest.Id, folder, projectId,
            // The user agreed to all of its permissions when they installed it.
            isAccepted: _ => Task.FromResult(true));
        Plugins.Open(newRun, services, asPanel: sessionId is not null);
    }

    /// <param name="package">The plugin.</param>
    /// <param name="dataId">The name under which it keeps its values.</param>
    /// <param name="folder">The files that it sees.</param>
    /// <param name="projectId">The project that it works with.</param>
    /// <param name="isAccepted">Asks the user about something that they did not agree to yet.</param>
    /// <param name="session">The chat that it is in. Null means that it uses the agent of a new session.</param>
    private PluginServices MakePluginServices(
        PluginPackage package, string dataId, CodeFolder? folder, Guid? projectId,
        Func<PluginAccess, Task<bool>> isAccepted, ChatSession? session = null)
    {
        // Some users keep the key of their agent in the environment of the project.
        // Only the agent gets these variables, not the plugin.
        WorkEnvironment? environment = session is null
            ? Project(projectId)?.Environments.FirstOrDefault()
            : EnvironmentFor(session);
        return new PluginServices(
            package.Manifest.Allowed, dataId, Storage, folder, session?.Agent ?? NewSessionAgent, isAccepted,
            environment?.VariableValues);
    }

    /// <summary>The files that a plugin sees: those of the session's own copy, or else the project folder.</summary>
    private CodeFolder? PluginFolderOf(Guid? projectId, ChatSession? session = null)
    {
        if (Project(projectId) is not { } project)
        {
            return null;
        }
        string folder = project.Folder;
        if (session?.Workspace is { } workspace && Directory.Exists(workspace.Folder))
        {
            folder = workspace.Folder;
        }
        return new CodeFolder(folder, project.UsesGit);
    }

    /// <summary>
    /// Puts text in the message box, below what the user already typed. The user still has to send it.
    /// </summary>
    private void DraftMessage(string text, Guid? sessionId, Guid? projectId)
    {
        if (sessionId is { } id)
        {
            Drafts[id] = AddBelow(Drafts[id] ?? "", text);
            return;
        }
        OpenNewSession(projectId);
        View = MainViewKind.Chat;
        NewSession = NewSession with { Message = AddBelow(NewSession.Message, text) };
    }

    private static string AddBelow(string message, string text)
    {
        return message.Length == 0 ? text : $"{message}\n\n{text}";
    }

    private void OpenFileOfPlugin(string path, int? line, Guid? projectId)
    {
        if (Page is AppPage.Plugin)
        {
            // The editor shows the project of the next new session.
            OpenNewSession(projectId);
        }
        OpenFile(path, line is { } lineNumber ? new LineRange(lineNumber, lineNumber) : null);
    }

    // MARK: Chat plugins

    /// <summary>Starts a conversation with the instructions of the plugin.</summary>
    public void StartChat(PluginPackage package, IReadOnlyList<string> answers, Guid? projectId)
    {
        if (package.Manifest.FirstMessage(answers) is not { } message || NewSessionAgent is not { } agent
            || Project(projectId) is not { } project)
        {
            return;
        }
        SessionMode mode = package.Manifest.CanEditFiles == true ? SessionMode.Edit : SessionMode.Ask;
        var session = new ChatSession(
            package.Manifest.Name, project.Id, project.Environments.FirstOrDefault()?.Id, agent, mode)
        {
            PermissionMode = AppSettings.PermissionMode.Adjusted(agent.Harness, mode),
            WorkPlace = NewSessionWorkPlace,
            StartedInCodeView = false,
            Instructions = package.Instructions
        };
        View = MainViewKind.Chat;
        Open(session, message, images: []);
    }

    // MARK: Using a plugin in a chat

    /// <summary>Shows a plugin between the messages of a chat, where the user can work with it.</summary>
    public void OpenInChat(PluginMention mention, Guid sessionId)
    {
        var item = new ChatItem(new ChatItemContent.Plugin(PluginUse.Of(mention)));
        if (mention.Manifest.Kind == PluginManifestKind.Ui)
        {
            RunInChat(item, sessionId);
        }
        UpdateSession(sessionId, session => session with
        {
            Items = session.Items.Adding(item),
            UpdatedAt = DateTimeOffset.Now
        });
        Save();
    }

    /// <summary>Starts the plugin of this entry, also when it was running already.</summary>
    public void RunInChat(ChatItem item, Guid sessionId)
    {
        if (Session(sessionId) is not { } session || item.Content is not ChatItemContent.Plugin { Use: { } use })
        {
            return;
        }
        ReloadPlugins();
        if (InstalledPlugin(use.PluginId)?.Package is not { Manifest.Kind: PluginManifestKind.Ui } package)
        {
            // The entry in the chat says what is wrong.
            return;
        }
        Guid projectId = session.ProjectId;
        var actions = new PluginRunAppActions(
            DraftMessage: text => DraftMessage(text, sessionId, projectId),
            StartSession: text =>
            {
                CheckIsOnScreen(sessionId);
                DraftMessage(text, sessionId: null, projectId);
            },
            OpenFile: (path, line) =>
            {
                CheckIsOnScreen(sessionId);
                OpenFileOfPlugin(path, line, projectId);
            });
        var newRun = new PluginRun(package, projectId, actions, request: use.Request);
        PluginServices services = MakePluginServices(
            package, package.Manifest.Id, PluginFolderOf(projectId, session), projectId,
            // The user agreed to all of its permissions when they installed it.
            isAccepted: _ => Task.FromResult(true), session);
        Plugins.OpenInChat(newRun, services, item.Id);
    }

    /// <summary>
    /// A plugin in a chat goes on while the user is somewhere else. It must not take them away from there.
    /// </summary>
    private void CheckIsOnScreen(Guid sessionId)
    {
        if (SelectedSession?.Id != sessionId)
        {
            throw new CrosscodeError("This only works while the chat of the plugin is open. Try again now.");
        }
    }

    /// <summary>Takes the plugin out of the chat.</summary>
    public void CloseInChat(ChatItem item, Guid sessionId)
    {
        UpdateSession(sessionId, session => session with
        {
            Items = session.Items.RemovingWhere(other => other.Id == item.Id)
        });
        Plugins.CloseInChat([item]);
        Save();
    }

    /// <summary>
    /// Sends the answers from the form of a chat plugin. The message takes the place of the form.
    /// </summary>
    public void SendForm(PluginPackage package, IReadOnlyList<string> answers, ChatItem item, Guid sessionId)
    {
        if (package.Manifest.FirstMessage(answers) is not { } request || IsWorking(sessionId))
        {
            return;
        }
        CloseInChat(item, sessionId);
        Send(new PluginMention(package.Manifest, request).Message, sessionId);
    }

    /// <summary>A message that uses a chat plugin, ready for the agent.</summary>
    private sealed record ChatPluginMessage(string TextForAgent, bool CanEditFiles);

    /// <summary>Null for a message that uses no chat plugin.</summary>
    private ChatPluginMessage? ChatPluginFor(string message)
    {
        if (PluginMentionIn(message) is null)
        {
            return null;
        }
        // The files may have changed since the list was made.
        ReloadPlugins();
        if (PluginMentionIn(message) is not { Manifest.Kind: PluginManifestKind.Chat } mention
            || InstalledPlugin(mention.Manifest.Id)?.Package is not { } package)
        {
            return null;
        }
        return new ChatPluginMessage(
            mention.MessageForAgent(package.Instructions), package.Manifest.CanEditFiles == true);
    }

    // MARK: Making a plugin

    /// <summary>Starts a conversation in which the agent writes a new plugin.</summary>
    public void StartPlugin(
        string message, ValueList<DraftImage> images, AgentChoice? agent, Guid? previewProjectId)
    {
        string trimmedMessage = message.Trim();
        if (trimmedMessage.Length == 0 || agent is null)
        {
            return;
        }
        ChatSession session = MakePluginSession(MakeFirstTitle(trimmedMessage), agent);
        PluginDraft draft;
        try
        {
            draft = Storage.MakePluginDraft(session.Id, previewProjectId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not make a folder for the plugin: {error.Message}";
            return;
        }
        Library = Library with { PluginDrafts = PluginDrafts.Adding(draft) };
        View = MainViewKind.Chat;
        Open(
            session with { ProjectId = draft.Project.Id }, trimmedMessage, images,
            new AppPage.PluginDraft(draft.Id));
    }

    private static ChatSession MakePluginSession(string title, AgentChoice agent)
    {
        // The project is filled in once the draft has one.
        return new ChatSession(title, ProjectId: Guid.Empty, EnvironmentId: null, agent, SessionMode.Edit)
        {
            PermissionMode = PermissionMode.AcceptEdits,
            WorkPlace = WorkPlace.ProjectFolder,
            StartedInCodeView = false,
            Instructions = PluginGuide.Instructions
        };
    }

    public void OpenPluginDraft(Guid id)
    {
        if (PluginDraft(id) is { } draft && !UsesSampleData && !IsWorking(draft.SessionId))
        {
            try
            {
                Storage.UpdateGuideOf(draft);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // With an older guide the agent can still go on, so this is not worth a message.
            }
        }
        View = MainViewKind.Chat;
        Page = new AppPage.PluginDraft(id);
    }

    /// <summary>
    /// Goes on with the draft that this plugin was made from. Without one, a copy of the plugin is the draft.
    /// </summary>
    public void EditPlugin(string id)
    {
        if (PluginDrafts.FirstOrDefault(draft => draft.InstalledId == id) is { } earlierDraft)
        {
            OpenPluginDraft(earlierDraft.Id);
            return;
        }
        if (InstalledPlugin(id)?.Package is not { } package || NewSessionAgent is not { } agent)
        {
            return;
        }
        ChatSession session = MakePluginSession(package.Manifest.Name, agent);
        PluginDraft newDraft;
        try
        {
            newDraft = Storage.MakePluginDraft(session.Id, NewSession.ProjectId, copyOf: package);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not copy the plugin: {error.Message}";
            return;
        }
        Library = Library with
        {
            PluginDrafts = PluginDrafts.Adding(newDraft with { InstalledId = id }),
            Sessions = Library.Sessions.Inserting(0, session with { ProjectId = newDraft.Project.Id })
        };
        Save();
        OpenPluginDraft(newDraft.Id);
    }

    public void RemovePluginDraft(PluginDraft draft)
    {
        if (Page == new AppPage.PluginDraft(draft.Id))
        {
            Page = new AppPage.Plugins();
        }
        // Also stops the agent that works on it.
        RemoveFromList(draft.SessionId);
        Library = Library with { PluginDrafts = PluginDrafts.RemovingWhere(other => other.Id == draft.Id) };
        Save();
        try
        {
            Storage.RemovePluginDraft(draft);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not delete the files of the draft: {error.Message}";
        }
    }

    private void UpdatePluginDraft(Guid id, Func<PluginDraft, PluginDraft> change)
    {
        if (PluginDrafts.IndexWhere(draft => draft.Id == id) is { } index)
        {
            Library = Library with { PluginDrafts = PluginDrafts.Updating(index, change) };
        }
    }

    // MARK: Preview

    /// <summary>
    /// Shows the newest version of the plugin on screen. Does nothing on other pages.
    /// Without isForced, a plugin that did not change stays as it is.
    /// </summary>
    public void ReloadPluginPreview(bool isForced = false)
    {
        if (Page is not AppPage.PluginDraft draftPage || PluginDraft(draftPage.Id) is not { } draft
            || IsWorking(draft.SessionId))
        {
            return;
        }
        if (!PluginPackage.HasManifest(draft.Folder))
        {
            Plugins.ClosePreview(draft.Id);
            Plugins.Preview = new PluginBrowserPreview.Empty();
            return;
        }
        PluginPackage package;
        try
        {
            package = PluginPackage.Read(draft.Folder);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            Plugins.ClosePreview(draft.Id);
            Plugins.Preview = new PluginBrowserPreview.Broken(error.Message);
            return;
        }
        if (package == Plugins.Preview.Package && !isForced)
        {
            return;
        }
        Plugins.ClosePreview(draft.Id);
        Plugins.Preview = new PluginBrowserPreview.Ready(package);
        if (package.Manifest.Kind == PluginManifestKind.Ui)
        {
            RunPreview(package, draft);
        }
    }

    private void RunPreview(PluginPackage package, PluginDraft draft)
    {
        Guid? projectId = draft.PreviewProjectId;
        var newRun = new PluginRun(package, projectId, actions: null, Plugins.AcceptedAccessOf(draft.Id));
        PluginServices services = MakePluginServices(
            package, draft.DataId, PluginFolderOf(projectId), projectId, newRun.AskUser);
        Plugins.Open(newRun, services);
    }

    public void SetPreviewProject(Guid projectId, Guid draftId)
    {
        if (PluginDraft(draftId) is null)
        {
            return;
        }
        UpdatePluginDraft(draftId, draft => draft with { PreviewProjectId = projectId });
        Save();
        ReloadPluginPreview(isForced: true);
    }

    /// <summary>Sends the problem to the agent that writes the plugin.</summary>
    public void AskToFix(PluginProblem problem, PluginDraft draft)
    {
        string place = problem.Line is { } line ? $" in main.js, line {line}" : "";
        Send(
            $"The preview shows a problem{place}. Please fix it.\n\n```\n{problem.Message}\n```", draft.SessionId);
    }

    // MARK: Installing

    /// <summary>
    /// Installs exactly what the user saw in the dialog. The note says what changed, and can be empty.
    /// </summary>
    public void Install(PluginPackage package, string note)
    {
        Plugins.Installation = null;
        AppPage startPage = Page;
        WindowThread.Start(async () =>
        {
            string? problem;
            try
            {
                problem = await Storage.InstallVersion(package, note);
            }
            catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
            {
                ErrorMessage = $"Crosscode could not install the plugin: {error.Message}";
                return;
            }
            FinishInstalling(package, startPage);
            if (problem is not null)
            {
                ErrorMessage = $"The plugin is installed, but Crosscode could not keep it as a version: {problem}";
            }
        });
    }

    private void FinishInstalling(PluginPackage package, AppPage startPage)
    {
        // An earlier version must not go on with the permissions that it had.
        Plugins.CloseInChats(package.Manifest.Id);
        if (startPage is AppPage.PluginDraft draftPage)
        {
            UpdatePluginDraft(draftPage.Id, draft => draft with { InstalledId = package.Manifest.Id });
            Save();
        }
        ReloadPlugins();
        if (Page == new AppPage.PluginInfo(package.Manifest.Id))
        {
            ReloadPluginVersions();
        }
        else if (Page == startPage)
        {
            Page = new AppPage.Plugins();
        }
    }

    /// <summary>The draft that it was made from stays, so the user can install it again.</summary>
    public void RemovePlugin(string id)
    {
        Plugins.CloseInChats(id);
        try
        {
            Storage.RemovePlugin(id);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not remove the plugin: {error.Message}";
        }
        foreach (PluginDraft draft in PluginDrafts)
        {
            if (draft.InstalledId == id)
            {
                UpdatePluginDraft(draft.Id, current => current with { InstalledId = null });
            }
        }
        Save();
        OpenPlugins();
    }
}

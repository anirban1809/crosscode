using System.Text.Json;

namespace Crosscode;

/// <summary>
/// Holds everything the window shows, and starts the work behind each button.
/// Each topic has its own file. Everything here runs on the thread of the window.
/// </summary>
public sealed partial class AppModel : Observable
{
    // MARK: What the window shows

    /// <summary>
    /// The projects, groups and sessions. While an agent answers, this changes many times a second.
    /// Someone who needs only one session should read it with Session, which only changes with that session.
    /// </summary>
    public Library Library
    {
        get => Get(field);
        set
        {
            if (Set(ref field, value))
            {
                KnownProjects = value.Projects;
                PluginDrafts = value.PluginDrafts ?? [];
                RememberSessions(value.Sessions);
            }
        }
    } = new();

    public ValueList<HarnessInfo> Harnesses { get => Get(field); set => Set(ref field, value); } = LoadingHarnesses();

    /// <summary>The uncommitted changes in the session on screen.</summary>
    public ValueList<FileDiff> Files { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>What each busy session is doing right now.</summary>
    public ObservableMap<Guid, string> Activity { get; } = new();

    /// <summary>
    /// What agents want to do and need permission for, for each session. The first one is on screen.
    /// </summary>
    public ObservableMap<Guid, ValueList<PermissionRequest>> PermissionRequests { get; } = new();

    public AppPage Page
    {
        get => Get(field);
        set
        {
            bool isOtherPage = Set(ref field, value);
            ReloadFiles();
            if (isOtherPage)
            {
                Plugins.Close();
                IsShowingChangesOverCode = false;
                Code.Select(null);
                Code.Save();
            }
        }
    } = new AppPage.NewSession();

    public MainViewKind View
    {
        get => Get(field);
        set
        {
            Set(ref field, value);
            if (!UsesSampleData)
            {
                AppSettings.MainView = value;
            }
            Code.Save();
        }
    } = AppSettings.MainView;

    /// <summary>Whether the changes are open next to a chat in the chat view.</summary>
    public bool IsShowingChanges { get => Get(field); set => Set(ref field, value); }

    /// <summary>Whether the changes of an editor thread are open, in the place of the code.</summary>
    private bool IsShowingChangesOverCode { get => Get(field); set => Set(ref field, value); }

    public bool AreChangesOnScreen => View == MainViewKind.Chat ? IsShowingChanges : IsShowingChangesOverCode;

    public AppSheet? Sheet { get => Get(field); set => Set(ref field, value); }
    public Installation? Installation { get => Get(field); set => Set(ref field, value); }
    public string? ErrorMessage { get => Get(field); set => Set(ref field, value); }

    /// <summary>
    /// The projects whose environments are open on the projects page. They stay open while the user
    /// edits an environment on its own page.
    /// </summary>
    public ObservableMap<Guid, bool> OpenProjects { get; } = new();

    private AppPage pageBeforeEnvironment = new AppPage.Projects();
    private AppPage pageBeforeSettings = new AppPage.NewSession();
    private AppPage pageBeforeSkills = new AppPage.NewSession();

    // MARK: What the user is about to send

    /// <summary>Text the user typed but has not sent, for each session.</summary>
    public ObservableMap<Guid, string> Drafts { get; } = new();

    /// <summary>Pictures the user added but has not sent, for each session.</summary>
    public ObservableMap<Guid, ValueList<DraftImage>> DraftImages { get; } = new();

    /// <summary>
    /// Text that is selected in a conversation right now, for each session. The user can add it
    /// to their next message, or hand it off to a new chat.
    /// </summary>
    public ObservableMap<Guid, SelectedText> SelectedText { get; } = new();

    /// <summary>Text the user added to their next message, for each session.</summary>
    public ObservableMap<Guid, QuotedText> AttachedText { get; } = new();

    /// <summary>
    /// The code that a rewound message was about, for each session. It is sent again with the next message.
    /// </summary>
    public ObservableMap<Guid, CodeSelection> RewoundCode { get; } = new();

    /// <summary>The files that the messages of each session can link to.</summary>
    public ObservableMap<Guid, FileNames> FileNames { get; } = new();

    /// <summary>What the user may want to ask next, for each session with a new answer.</summary>
    public ObservableMap<Guid, ValueList<string>> Suggestions { get; } = new();

    public NewSessionChoices NewSession { get => Get(field); set => Set(ref field, value); } = new();

    /// <summary>The branches of each project that a new session was opened for.</summary>
    public ObservableMap<Guid, ValueList<Branch>> Branches { get; } = new();

    // MARK: The parts with their own state

    public SkillBrowser SkillBrowser { get; } = new();
    public PluginBrowser Plugins { get; } = new();
    public CodeBrowser Code { get; } = new();
    public TerminalStore Terminals { get; } = new();
    public AgentSignIn AgentSignIn { get; } = new();
    public DeveloperTools DeveloperTools { get; } = new();

    /// <summary>True while showing made-up data for screenshots, which has no files on disk.</summary>
    public bool UsesSampleData { get; set; }
    public ValueList<FoundProject> FoundSampleProjects { get; set; } = [];
    public ValueList<Skill> SampleSkills { get; set; } = [];

    public Storage Storage { get; } = Storage.Standard();

    private readonly StepEngine engine;
    private readonly TitleWriter titleWriter = new();
    private readonly SuggestionWriter suggestionWriter = new();
    private bool hasStarted;

    public AppModel()
    {
        engine = new StepEngine(Storage);
    }

    private static ValueList<HarnessInfo> LoadingHarnesses()
    {
        return HarnessKinds.All.Select(kind => new HarnessInfo(kind, new HarnessInfoStatus.Loading())).ToValueList();
    }

    // MARK: Opening and closing

    public void Start()
    {
        if (hasStarted)
        {
            return;
        }
        hasStarted = true;

        try
        {
            Library savedLibrary = Storage.Load();
            List<ChatSession> sessions = [];
            foreach (ChatSession session in savedLibrary.Sessions)
            {
                sessions.Add(LeaveAskOnly(CloseInterruptedWork(session)));
            }
            Library = savedLibrary with { Sessions = sessions.ToValueList() };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorMessage = $"Crosscode could not read its saved sessions: {error.Message}";
        }
        ChooseFirstProject();
        // The message box suggests them, and chats from before can have one in them.
        ReloadPlugins();
        RefreshHarnesses();
        WindowThread.Start(DeveloperTools.Look);
    }

    /// <summary>Work that was running when the app closed is not running any more.</summary>
    private static ChatSession CloseInterruptedWork(ChatSession session)
    {
        List<CodingTask> plans = [];
        foreach (CodingTask plan in session.Plans)
        {
            List<Step> steps = [];
            foreach (Step step in plan.Steps)
            {
                bool wasInterrupted = step.Status == StepStatus.Writing;
                steps.Add(wasInterrupted ? step with { Status = StepStatus.Failed } : step);
            }
            plans.Add(plan with { Steps = steps.ToValueList() });
        }
        return session with { Items = session.Items.CloseOpenWork(), Plans = plans.ToValueList() };
    }

    /// <summary>
    /// A session has no menu for its mode, which comes from the Settings page. After the user chose
    /// "Edit files" there, a session from before that could still never change a file.
    /// It now asks before each change instead.
    /// </summary>
    private static ChatSession LeaveAskOnly(ChatSession session)
    {
        // A plan that is not finished still needs its own mode.
        if (AppSettings.Mode != SessionMode.Edit || session.Mode == SessionMode.Edit || session.ActivePlan is not null)
        {
            return session;
        }
        PermissionMode choice = session.PermissionMode ?? PermissionModes.Standard;
        return session with
        {
            PermissionMode = choice.Adjusted(HarnessKind.ClaudeCode, session.Mode),
            Mode = SessionMode.Edit
        };
    }

    public void StopEverything()
    {
        List<CancellationTokenSource> allWork =
            [.. runningWork.Values, .. titleWork.Values, .. suggestionWork.Values];
        foreach (CancellationTokenSource work in allWork)
        {
            work.Cancel();
        }
        SkillBrowser.StopWriting();
        installWork?.Cancel();
        Plugins.Close();
        Plugins.CloseAllInChats();
        AgentSignIn.Close();
        Terminals.StopAll();
        Code.Help.StopAllServers();
    }

    /// <summary>Not called for each piece of an answer, because it writes the whole library to disk.</summary>
    public void Save()
    {
        if (UsesSampleData)
        {
            return;
        }
        try
        {
            Storage.Save(Library);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Crosscode could not save your sessions: {error.Message}";
        }
    }
}

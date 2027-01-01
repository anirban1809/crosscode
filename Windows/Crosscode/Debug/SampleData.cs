namespace Crosscode;

/// <summary>What a screenshot shows. See screenshots.ps1.</summary>
public enum SampleDataScene
{
    Chat,
    Steps,
    Models,
    OpenRouter,
    WorkPlace,
    Branches,
    Context,
    Effort,
    Permissions,
    AddMenu,
    PermissionRequest,
    Pictures,
    Projects,
    Settings,
    SettingsSessions,
    SettingsEditor,
    SettingsAgents,
    SettingsLanguages,
    SettingsFiles,
    MissingLanguage,
    InstallLanguage,
    Environment,
    Project,
    Importing,
    Code,
    Thread,
    Reply,
    Handoff,
    SignInNeeded,
    SignIn,
    Rewind,
    Commands,
    Skills,
    SkillEditor,
    NewSkill,
    Plugins,
    NewPlugin,
    PluginBuilder,
    PluginPermission,
    PluginProblem,
    PluginInstall,
    Plugin,
    PluginPanel,
    ChatPlugin,
    PluginMentions,
    PluginInChat,
    PluginFormInChat,
    PluginInfo,
    PluginVersions,
    Checklist,
    ShortTurns
}

/// <summary>Made-up projects and sessions, only used for screenshots.</summary>
public static partial class SampleData
{
    /// <summary>Rust and a few others are missing, so that the pictures show how to install them.</summary>
    private static readonly ValueMap<string, InstalledTool> SampleTools = ValueMap<string, InstalledTool>.Empty
        .Setting("Git", new InstalledTool("2.56.1", @"C:\Program Files\Git\cmd\git.exe"))
        .Setting("Go", new InstalledTool("1.27.5", @"C:\Program Files\Go\bin\go.exe"))
        .Setting("Node.js", new InstalledTool("26.15.1", @"C:\Program Files\nodejs\node.exe"))
        .Setting("Python", new InstalledTool("3.15.2", @"C:\Users\sam\.local\bin\python.exe"));

    /// <summary>The user sees these paths, so they look like real ones. The folder does not exist.</summary>
    private const string ProjectsFolder = @"C:\Users\Sam\code";
    /// <summary>Where the sessions with their own copy work. It is not shown, and does not exist either.</summary>
    private const string CopyFolder = @"C:\sample";

    public static void Fill(AppModel model, SampleDataScene scene)
    {
        model.UsesSampleData = true;
        model.Harnesses = Harnesses;

        Project parcelApi = MakeProject("parcel-api",
        [
            new WorkEnvironment("Default", "go test ./..."),
            new WorkEnvironment("With test database", "go test -tags db ./...")
            {
                Variables =
                [
                    new WorkEnvironmentVariable("DATABASE_URL", "postgres://localhost/parcels"),
                    new WorkEnvironmentVariable("LOG_LEVEL", "debug")
                ]
            }
        ]);
        Project storefront = MakeProject("storefront",
        [
            new WorkEnvironment("Default", "npm test"),
            new WorkEnvironment("Browser tests", "npm run test:browser")
            {
                Variables = [new WorkEnvironmentVariable("BASE_URL", "http://localhost:3000")]
            }
        ]);
        Project labelPrinter = MakeProject("label-printer", [new WorkEnvironment("Default", "cargo test")]);
        var release = new SessionGroup("Spring release");
        var cleanup = new SessionGroup("Cleanup");

        ChatSession retries = RetriesSession(parcelApi, release);
        ChatSession speed = MakeSession("Speed up the order list", storefront, HarnessKind.ClaudeCode, 1, release);
        ChatSession addresses =
            MakeSession("Why do some addresses fail?", parcelApi, HarnessKind.ClaudeCode, minutesAgo: 3_100) with
            {
                Items = [new ChatItem(new ChatItemContent.Agent("The addresses have no house number."))]
            };
        model.Library = new Library
        {
            Projects = [parcelApi, storefront, labelPrinter],
            Groups = [release, cleanup],
            Sessions =
            [
                retries,
                WebhookSession(parcelApi, release),
                speed,
                MakeSession("Show delivery dates in local time", storefront, HarnessKind.Codex, 190, release) with
                {
                    Items =
                    [
                        new ChatItem(new ChatItemContent.Notice(
                            "Changes committed to crosscode/show-delivery-dates-7c1e02."))
                    ]
                },
                MakeSession("Upgrade to Go 1.26", parcelApi, HarnessKind.Codex, 1_500, cleanup) with
                {
                    Items = [new ChatItem(new ChatItemContent.Agent("The project builds with Go 1.26."))]
                },
                MakeSession("Remove unused CSS", storefront, HarnessKind.ClaudeCode, 1_900, cleanup) with
                {
                    HasChanges = true
                },
                addresses,
                MakeSession("Support A6 label paper", labelPrinter, HarnessKind.Codex, minutesAgo: 4_600) with
                {
                    Items = [new ChatItem(new ChatItemContent.Problem("Codex stopped."))]
                }
            ]
        };
        model.Activity[speed.Id] = "Reading OrderList.tsx";
        model.Branches[parcelApi.Id] =
        [
            new Branch("main", IsCurrent: true),
            new Branch("crosscode/retry-failed-carrier-calls-4f2a91", IsOpenElsewhere: true),
            new Branch("address-checks"),
            new Branch("release/2026-spring")
        ];
        model.NewSession = model.NewSession with
        {
            ProjectId = parcelApi.Id,
            EnvironmentId = parcelApi.Environments[0].Id,
            Agent = new AgentChoice(HarnessKind.ClaudeCode, "opus")
        };
        model.View = MainViewKind.Chat;

        ShowScene(scene, model, retries, addresses);
        foreach (ChatSession session in model.Library.Sessions)
        {
            model.FileNames[session.Id] = new FileNames(parcelApi.Folder, Files);
        }
    }

    private static void ShowScene(
        SampleDataScene scene, AppModel model, ChatSession retries, ChatSession addresses)
    {
        Project parcelApi = model.Library.Projects[0];
        switch (scene)
        {
            case SampleDataScene.Chat:
                model.Page = new AppPage.Session(retries.Id);
                model.Files = DiffParser.Parse(RetriesDiff);
                model.IsShowingChanges = true;
                break;
            case SampleDataScene.Context or SampleDataScene.Rewind or SampleDataScene.AddMenu:
                model.Page = new AppPage.Session(retries.Id);
                break;
            case SampleDataScene.SignInNeeded or SampleDataScene.SignIn:
                ShowSignIn(model, addresses.Id, isOpen: scene == SampleDataScene.SignIn);
                break;
            case SampleDataScene.Steps:
                // The session that works step by step is the second one.
                model.Page = new AppPage.Session(model.Library.Sessions[1].Id);
                model.Files = DiffParser.Parse(WebhookDiff);
                model.IsShowingChanges = true;
                break;
            case SampleDataScene.PermissionRequest:
                ShowPermissionRequest(model, retries.Id);
                break;
            case SampleDataScene.Models or SampleDataScene.OpenRouter or SampleDataScene.WorkPlace
                or SampleDataScene.Branches or SampleDataScene.Effort or SampleDataScene.Permissions:
                ShowNewSession(model, usesOpenRouter: scene == SampleDataScene.OpenRouter);
                break;
            case SampleDataScene.ShortTurns:
                ShowShortTurns(model, retries.Id);
                break;
            case SampleDataScene.Checklist:
                ShowChecklist(model, retries.Id);
                break;
            case SampleDataScene.Pictures:
                ShowPictures(model, retries.Id);
                break;
            case SampleDataScene.Projects:
                model.OpenProjects[parcelApi.Id] = true;
                model.Page = new AppPage.Projects();
                break;
            case SampleDataScene.Settings:
                model.Page = new AppPage.Settings(SettingsPage.Appearance);
                break;
            case SampleDataScene.SettingsSessions:
                model.Page = new AppPage.Settings(SettingsPage.Sessions);
                break;
            case SampleDataScene.SettingsEditor:
                model.Page = new AppPage.Settings(SettingsPage.Editor);
                break;
            case SampleDataScene.SettingsAgents:
                model.Page = new AppPage.Settings(SettingsPage.Agents);
                break;
            case SampleDataScene.SettingsLanguages:
                model.DeveloperTools.ShowSamples(SampleTools, []);
                model.Page = new AppPage.Settings(SettingsPage.Languages);
                break;
            case SampleDataScene.MissingLanguage:
            case SampleDataScene.InstallLanguage:
                DeveloperTool rust = DeveloperTool.All.First(tool => tool.Name == "Rust");
                model.DeveloperTools.ShowSamples(SampleTools, [rust]);
                model.Page = new AppPage.NewSession();
                if (scene == SampleDataScene.InstallLanguage)
                {
                    model.Installation = new Installation(InstallRecipe.OfficialFor(rust));
                }
                break;
            case SampleDataScene.SettingsFiles:
                model.Page = new AppPage.Settings(SettingsPage.Files);
                break;
            case SampleDataScene.Environment:
                model.Page = new AppPage.Projects();
                model.OpenEnvironment(parcelApi.Environments[1], parcelApi.Id);
                break;
            case SampleDataScene.Project:
                model.Page = new AppPage.Projects();
                model.Sheet = AppSheet.NewProject;
                break;
            case SampleDataScene.Importing:
                model.FoundSampleProjects = FoundProjects;
                model.Page = new AppPage.ImportProjects();
                break;
            case SampleDataScene.Code:
                AddSession(model, CodeQuestion(parcelApi));
                model.Page = new AppPage.NewSession();
                ShowCode(model, selectsLines: true);
                break;
            case SampleDataScene.Thread:
                ChatSession thread = CodeQuestion(parcelApi);
                AddSession(model, thread);
                model.Page = new AppPage.Session(thread.Id);
                ShowCode(model, selectsLines: false);
                break;
            case SampleDataScene.Reply:
                ShowReply(model, parcelApi);
                break;
            case SampleDataScene.Handoff:
                ShowHandoff(model, parcelApi);
                break;
            case SampleDataScene.Commands:
                // The list opens when the message changes, so Screenshot.cs types the "/".
                model.SampleSkills = MakeSkills();
                model.Page = new AppPage.Session(retries.Id);
                break;
            case SampleDataScene.Skills or SampleDataScene.SkillEditor or SampleDataScene.NewSkill:
                ShowSkills(model, scene, retries.Id);
                break;
            case SampleDataScene.Plugins or SampleDataScene.NewPlugin or SampleDataScene.PluginBuilder
                or SampleDataScene.PluginPermission or SampleDataScene.PluginProblem
                or SampleDataScene.PluginInstall or SampleDataScene.Plugin or SampleDataScene.PluginPanel
                or SampleDataScene.ChatPlugin or SampleDataScene.PluginMentions
                or SampleDataScene.PluginInChat or SampleDataScene.PluginFormInChat
                or SampleDataScene.PluginInfo or SampleDataScene.PluginVersions:
                PluginSamples.Show(scene, model);
                break;
        }
    }

    // MARK: Making projects and sessions

    private static Project MakeProject(string name, ValueList<WorkEnvironment> environments)
    {
        return new Project(name, $@"{ProjectsFolder}\{name}", environments);
    }

    private static ChatSession MakeSession(
        string title, Project project, HarnessKind harness, double minutesAgo, SessionGroup? group = null)
    {
        return new ChatSession(
            title, project.Id, project.Environments.FirstOrDefault()?.Id, new AgentChoice(harness), SessionMode.Edit)
        {
            GroupId = group?.Id,
            UpdatedAt = DateTimeOffset.Now.AddMinutes(-minutesAgo)
        };
    }

    /// <summary>Puts a session at the top of the list.</summary>
    private static void AddSession(AppModel model, ChatSession session)
    {
        model.Library = model.Library with { Sessions = model.Library.Sessions.Inserting(0, session) };
    }

    private static void ReplaceItems(AppModel model, Guid sessionId, ValueList<ChatItem> items)
    {
        if (model.Library.Sessions.IndexWhere(session => session.Id == sessionId) is { } index)
        {
            model.Library = model.Library with
            {
                Sessions = model.Library.Sessions.Updating(index, session => session with { Items = items })
            };
        }
    }

    // MARK: Scenes with more to prepare

    private static void ShowPermissionRequest(AppModel model, Guid sessionId)
    {
        model.Page = new AppPage.Session(sessionId);
        model.Activity[sessionId] = "Thinking";
        model.PermissionRequests[sessionId] =
        [
            new PermissionRequest(
                "1", PermissionRequestKind.Command, "Run this command?", "Run the tests of the carrier package",
                "go test ./carrier/... -run TestRetry -count 1\nls .."),
            new PermissionRequest("2", PermissionRequestKind.Other, "Read go.mod?")
        ];
    }

    private static void ShowNewSession(AppModel model, bool usesOpenRouter)
    {
        model.Page = new AppPage.NewSession();
        model.NewSession = model.NewSession with
        {
            Message = "Add a health check endpoint that also tests the database connection"
        };
        if (usesOpenRouter)
        {
            // The other agents would fill the visible part of the list.
            model.Harnesses = [OpenRouter];
            model.NewSession = model.NewSession with
            {
                Agent = new AgentChoice(HarnessKind.OpenRouter, "moonshotai/kimi-k3.2-flash")
            };
        }
    }

    private static void ShowSignIn(AppModel model, Guid sessionId, bool isOpen)
    {
        const string message =
            "Claude Code stopped: Failed to authenticate: this login reached its time limit and cannot be renewed.";
        ReplaceItems(model, sessionId,
        [
            new ChatItem(new ChatItemContent.User("Why do some addresses fail?")),
            new ChatItem(new ChatItemContent.SignInNeeded(HarnessKind.ClaudeCode, message))
        ]);
        model.Page = new AppPage.Session(sessionId);
        if (isOpen)
        {
            model.AgentSignIn.ShowSample(HarnessKind.ClaudeCode, new Uri("https://claude.ai/oauth/authorize"));
        }
    }

    /// <summary>Messages with pictures in the chat, and one that is not sent yet.</summary>
    private static void ShowPictures(AppModel model, Guid sessionId)
    {
        var picture = new DraftImage("login page.png", ReadAppIcon());
        DraftImage secondPicture = picture with { Id = Guid.NewGuid() };
        // The chat shows pictures from files, so these need a place on disk.
        var storage = new Storage(Path.Combine(SampleFolder, "pictures"));
        ValueList<AttachedImage> sentImages = storage.SaveImages([picture, secondPicture]);
        ReplaceItems(model, sessionId,
        [
            new ChatItem(new ChatItemContent.Images(sentImages)),
            new ChatItem(new ChatItemContent.User("Which of these looks better?")),
            new ChatItem(new ChatItemContent.Images([sentImages[0]])),
            new ChatItem(new ChatItemContent.User("And what about this one?")),
            new ChatItem(new ChatItemContent.Agent("They are the same picture."))
        ]);
        model.DraftImages[sessionId] = [picture, secondPicture];
        model.Drafts[sessionId] = "Make it look like these";
        model.Page = new AppPage.Session(sessionId);
    }

    private static byte[] ReadAppIcon()
    {
        var address = new Uri("pack://application:,,,/Assets/app-icon.png");
        using Stream icon = Application.GetResourceStream(address)!.Stream;
        using var copy = new MemoryStream();
        icon.CopyTo(copy);
        return copy.ToArray();
    }

    private static void ShowReply(AppModel model, Project project)
    {
        ChatSession question = LongReply(project);
        AddSession(model, question);
        model.Page = new AppPage.Session(question.Id);
        SelectPart(model, question);
        model.Suggestions[question.Id] =
        [
            "Show me how the retries work", "Add webhooks to the carrier client", "Run the server and test it"
        ];
    }

    private static void ShowHandoff(AppModel model, Project project)
    {
        ChatSession question = LongReply(project);
        ChatSession subSession =
            MakeSession("Explain the import queue", project, HarnessKind.ClaudeCode, minutesAgo: 1) with
            {
                ParentId = question.Id,
                Items = [new ChatItem(new ChatItemContent.Agent("Imports have their own queue."))]
            };
        AddSession(model, subSession);
        AddSession(model, question);
        SelectPart(model, question);
        model.HandOffSelectedText(question.Id);
    }

    /// <summary>Selects from the middle of one list item to the middle of another.</summary>
    private static void SelectPart(AppModel model, ChatSession session)
    {
        if (session.Items[^1] is not { Content: ChatItemContent.Agent answer } item)
        {
            return;
        }
        string shownText = MarkdownFormatter.Format(answer.Text, AppSettings.StandardChatTextSize).Text;
        int start = shownText.IndexOf("They have their own", StringComparison.Ordinal);
        int end = shownText.IndexOf("They run at night.", StringComparison.Ordinal);
        model.SelectText(shownText[start..end], [new TextSpan(start, end - start)], item.Id, session.Id);
    }

    /// <summary>The question that asks whether to go back to the first message.</summary>
    public static Question? RewindQuestionFor(AppModel model)
    {
        if (model.SelectedSession is not { } session || session.Items.IsEmpty)
        {
            return null;
        }
        return RewindQuestion.Make(
            session.Items[0].Id, session, files: ["carrier/client.go", "carrier/client_test.go"], aboutFiles: "",
            model);
    }
}

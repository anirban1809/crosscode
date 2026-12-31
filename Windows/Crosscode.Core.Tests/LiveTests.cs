using System.Collections.Concurrent;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// These talk to the real agents and use a little of your plan, so they only run
/// when you name a git project to try them on. The project needs a file called
/// carrier/client.go with a StatusError type. In PowerShell:
/// <code>
/// $env:CROSSCODE_LIVE_PROJECT = "C:\path\to\project"
/// dotnet run --project Crosscode.Core.Tests -- -class "*LiveTests"
/// </code>
/// CROSSCODE_HOME sets where the task and its files are kept.
/// CROSSCODE_LIVE_AGENT=antigravity tries only that agent, and leaves your other plans alone.
/// </summary>
public class LiveTests
{
    private const string WhySkipped = "Set CROSSCODE_LIVE_PROJECT to try the real agents.";

    private static readonly string? LiveProject = Environment.GetEnvironmentVariable("CROSSCODE_LIVE_PROJECT");
    private static readonly string? LiveAgent = Environment.GetEnvironmentVariable("CROSSCODE_LIVE_AGENT");

    private static readonly ValueMap<string, string> NoVariables = ValueMap<string, string>.Empty;
    private static readonly EffortLevel LowEffort = new("low");

    /// <summary>Refuses everything that the agent asks.</summary>
    private static readonly TurnPermissions DenyAll = new(
        AskUser: (_, _) => Task.FromResult(PermissionAnswer.Deny));

    /// <summary>Agents change files without asking, and everything else is allowed.</summary>
    private static readonly TurnPermissions AllowAll = new(
        PermissionMode.AcceptEdits, (_, _) => Task.FromResult(PermissionAnswer.Allow));

    public static bool IsOn => !string.IsNullOrEmpty(LiveProject);
    public static bool IsOnForClaudeCode => IsOn && LiveHarnesses.Contains(HarnessKind.ClaudeCode);

    private static HarnessKind[] LiveHarnesses =>
        HarnessKinds.All.Where(harness => LiveAgent is null || harness.RawValue() == LiveAgent).ToArray();

    // MARK: What to try each test with

    public static TheoryData<HarnessKind> Harnesses => new(LiveHarnesses);

    /// <summary>Codex can't ask for permission.</summary>
    public static TheoryData<HarnessKind> HarnessesThatAsk =>
        new(LiveHarnesses.Where(harness => harness != HarnessKind.Codex));

    public static MatrixTheoryData<HarnessKind, HarnessKind> HarnessesAndOwners => new(LiveHarnesses, HarnessKinds.All);

    public static MatrixTheoryData<HarnessKind, bool> HarnessesAndSkillPlaces => new(LiveHarnesses, [false, true]);

    /// <summary>A mode, the answer of the user, and what should happen.</summary>
    public sealed record ModeCase(PermissionMode Mode, PermissionAnswer Answer, bool Asks, bool WritesFile);

    private static readonly ModeCase[] ModeCases = [
        new(PermissionMode.Manual, PermissionAnswer.Allow, Asks: true, WritesFile: true),
        new(PermissionMode.Manual, PermissionAnswer.Deny, Asks: true, WritesFile: false),
        new(PermissionMode.AcceptEdits, PermissionAnswer.Deny, Asks: false, WritesFile: true),
        new(PermissionMode.Auto, PermissionAnswer.Deny, Asks: false, WritesFile: true),
        new(PermissionMode.DontAsk, PermissionAnswer.Allow, Asks: false, WritesFile: false),
        new(PermissionMode.BypassPermissions, PermissionAnswer.Deny, Asks: false, WritesFile: true),
        new(PermissionMode.Plan, PermissionAnswer.Allow, Asks: true, WritesFile: true),
        new(PermissionMode.Plan, PermissionAnswer.Deny, Asks: true, WritesFile: false)
    ];

    public static TheoryData<HarnessKind, ModeCase> HarnessesAndModes
    {
        get
        {
            var data = new TheoryData<HarnessKind, ModeCase>();
            foreach (HarnessKind harness in LiveHarnesses.Where(harness => harness != HarnessKind.Codex))
            {
                foreach (ModeCase modeCase in ModeCases)
                {
                    data.Add(harness, modeCase);
                }
            }
            return data;
        }
    }

    // MARK: Questions without a conversation

    [Fact(Skip = WhySkipped, SkipUnless = nameof(IsOn))]
    public async Task ListsModels()
    {
        foreach (HarnessKind kind in LiveHarnesses)
        {
            HarnessInfo info = await HarnessChecker.Check(kind);
            Print(kind, info.Status, info.Limits, string.Join(", ", info.Models.Select(model => model.Id)));
        }
    }

    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task ListsSkills(HarnessKind harness)
    {
        ValueList<Skill> skills = await SkillFinder.Find(harness, LiveProject!);
        Print(harness, string.Join(", ", skills.Select(skill => $"{skill.Name} ({skill.Origin.RawValue()})")));
        Assert.All(skills, skill => Assert.NotNull(skill.File));
    }

    /// <summary>Each agent has to follow a skill that only one agent has.</summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(HarnessesAndOwners))]
    public async Task UsesTheSkillOfAnotherAgent(HarnessKind harness, HarnessKind owner)
    {
        using var folder = new TestFolder();
        string settingsFolder = owner switch
        {
            HarnessKind.ClaudeCode or HarnessKind.OpenRouter => ".claude",
            HarnessKind.Codex => ".codex",
            HarnessKind.Antigravity => ".agent",
            HarnessKind.OpenCode => ".opencode",
            HarnessKind.GrokBuild => ".grok",
            HarnessKind.Kiro => ".kiro",
            _ => ".agents"
        };
        string skillFolder = Path.Combine(folder.Path, settingsFolder, "skills", "secret-word");
        Directory.CreateDirectory(skillFolder);
        File.WriteAllText(
            Path.Combine(skillFolder, "SKILL.md"),
            "---\nname: secret-word\ndescription: Says the secret word\n---\nReply with only the word PINEAPPLE.");
        await new Git(folder.Path).Run(["init", "--quiet"]);

        ValueList<Skill> skills = await SkillFinder.Find(owner, folder.Path);
        Assert.Contains(skills, skill => skill.Name == "secret-word" && skill.Origin == SkillOrigin.Project);
        string message = SkillUse.Prepare("/secret-word", harness, skills);
        AgentModel model = await SmallModelOf(harness);
        string answer = "";
        var turn = new ChatTurn(message, CanEditFiles: false, folder.Path, model.Id, SessionId: null)
        {
            Permissions = DenyAll
        };
        await AgentFactory.MakeAgent(harness).Chat(turn, chatEvent =>
        {
            if (chatEvent is ChatEvent.TextFinished finished)
            {
                Volatile.Write(ref answer, finished.Text);
            }
        });
        Print(harness, "with a skill of", owner.Name(), Volatile.Read(ref answer));
        Assert.Contains("PINEAPPLE", Volatile.Read(ref answer));
    }

    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(HarnessesAndSkillPlaces))]
    public async Task WritesASkill(HarnessKind harness, bool isForOneProject)
    {
        AgentModel model = await SmallModelOf(harness);
        string request = isForOneProject ? "how to add a new carrier" : "check my writing for long sentences";
        (SkillText text, _) = await new SkillWriter().Write(
            request, new SkillText(), isForOneProject ? LiveProject : null, new AgentChoice(harness, model.Id),
            NoVariables, _ => { });
        Print(harness, isForOneProject, "\n" + text.WholeFile);
        Assert.NotEmpty(text.Name);
        if (isForOneProject)
        {
            Assert.Contains("carrier/", text.Instructions);
        }
    }

    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task WritesATitle(HarnessKind harness)
    {
        AgentModel model = await SmallModelOf(harness);
        string[] messages = [
            "hey can you look at why the login page keeps bouncing people back after they sign in with google? "
                + "only on safari",
            "Write a haiku about the retry code in carrier/client.go",
            "why is this here?"
        ];
        foreach (string message in messages)
        {
            (string title, _) = await new TitleWriter().WriteTitle(
                message, "The user has carrier/client.go open.", new AgentChoice(harness, model.Id), NoVariables);
            Print(harness, model.Id, title);
            Assert.NotEmpty(title);
        }
    }

    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task FinishesASmallTask(HarnessKind harness)
    {
        Storage storage = Storage.Standard();
        var engine = new StepEngine(storage);
        HarnessInfo info = await HarnessChecker.Check(harness);
        var choice = new AgentChoice(harness, info.DefaultModel?.Id, LowEffort);

        Workspace workspace = await Workspace.Create("Live test", LiveProject!, storage);
        const string request =
            "Add a method IsServerError() bool to StatusError in carrier/client.go. "
            + "It is true for codes 500 and above. No tests, one step only.";
        var task = new CodingTask(
            "Live test", request, workspace.Folder, workspace.BranchName, choice,
            CommandSuggester.CheckCommand(LiveProject!));
        (task, _) = await engine.Plan(task, activity => Print(harness, activity));
        Assert.NotEmpty(task.Steps);

        (task, _) = await engine.WriteStep(task, 0, activity => Print(harness, activity));
        ValueList<FileDiff> files = await engine.Diff(task, 0);
        Assert.Equal("carrier/client.go", Assert.Single(files).Path);
        Assert.True(task.Steps[0].Check?.Passed);
        Assert.NotEmpty(task.Steps[0].Explanations);

        task = await engine.AcceptStep(task, 0);
        Assert.Equal(StepStatus.Accepted, task.Steps[0].Status);
    }

    // MARK: Conversations

    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task TellsHowFullTheContextIs(HarnessKind harness)
    {
        AgentModel model = await SmallModelOf(harness);
        var turn = new ChatTurn("Reply with only: ok", CanEditFiles: false, LiveProject!, model.Id, SessionId: null)
        {
            Permissions = DenyAll
        };
        ChatReply reply = await AgentFactory.MakeAgent(harness).Chat(turn, _ => { });
        ContextUsage? usage = reply.ContextUsage;
        Assert.NotNull(usage);
        Print(harness, usage.UsedTokens, usage.MaxTokens, usage.Parts);
        Assert.InRange(usage.UsedTokens, 1, usage.MaxTokens - 1);
    }

    /// <summary>Asks a question, then a follow-up that only makes sense if the agent remembers.</summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task RemembersTheConversation(HarnessKind harness)
    {
        ICodingAgent agent = AgentFactory.MakeAgent(harness);
        HarnessInfo info = await HarnessChecker.Check(harness);
        var firstTurn = new ChatTurn(
            "Which file defines StatusError? Answer in one short sentence.", CanEditFiles: false, LiveProject!,
            info.DefaultModel?.Id, SessionId: null)
        {
            Effort = LowEffort,
            // Antigravity searches with commands, and asks before it runs one.
            Permissions = new TurnPermissions(AskUser: (_, _) => Task.FromResult(PermissionAnswer.Allow))
        };
        (ChatReply first, ValueList<ChatItem> items) = await Collect(agent, firstTurn);
        Assert.Contains("client.go", items.Transcript(1_000));

        ChatTurn secondTurn = firstTurn with
        {
            Message = "What is the name of the type I just asked about? Answer with only its name.",
            SessionId = first.SessionId
        };
        (_, items) = await Collect(agent, secondTurn);
        Assert.Contains("StatusError", items.Transcript(1_000));
    }

    /// <summary>Plays an agent without a checklist tool. Claude Code has none unless Crosscode turns it on.</summary>
    [Fact(Skip = WhySkipped, SkipUnless = nameof(IsOnForClaudeCode))]
    public async Task TicksOffALongTaskInMessages()
    {
        using var folder = new WorkFolder();
        const string message =
            "Create the files a.txt, b.txt, c.txt and d.txt, one at a time, each with its own name as text. "
            + "Then read all of them again to check them.";
        var turn = new ChatTurn(message, CanEditFiles: true, folder.Path, "haiku", SessionId: null)
        {
            Permissions = AllowAll,
            ShouldKeepChecklist = true
        };
        turn = turn with { Message = turn.MessageWithChecklistRequest, ShouldKeepChecklist = false };

        var events = new ConcurrentQueue<ChatEvent>();
        await new ClaudeCodeAgent().Chat(turn, events.Enqueue);
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.User(turn.Message))];
        bool isMessageOpen = false;
        var doneCounts = new SortedSet<int>();
        foreach (ChatEvent chatEvent in events)
        {
            items = items.Apply(chatEvent, ref isMessageOpen);
            if (items.LatestChecklist() is { } current)
            {
                doneCounts.Add(current.DoneCount);
            }
        }
        Checklist? checklist = items.LatestChecklist();
        Assert.NotNull(checklist);
        Print(HarnessKind.ClaudeCode, "in messages", string.Join(", ", doneCounts), checklist.Items);
        Assert.Equal(checklist.Items.Count, checklist.DoneCount);
        // More than two means that it did not tick everything off at the end.
        Assert.True(doneCounts.Count > 2);
    }

    /// <summary>A task with several parts gets a checklist, without the user asking for one.</summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task TicksOffALongTask(HarnessKind harness)
    {
        using var folder = new WorkFolder();
        AgentModel model = await SmallModelOf(harness);
        const string message =
            "Build a small website here in plain HTML, one file at a time: a home page, an about page, a contact page, "
            + "a shared style sheet, and a README that describes them. Then read each file again and fix mistakes. "
            + "Keep every file under 15 lines.";
        var turn = new ChatTurn(message, CanEditFiles: true, folder.Path, model.Id, SessionId: null)
        {
            Permissions = AllowAll,
            ShouldKeepChecklist = true
        };
        (_, ValueList<ChatItem> items) = await Collect(AgentFactory.MakeAgent(harness), turn);
        Checklist? checklist = items.LatestChecklist();
        Assert.NotNull(checklist);
        Print(harness, model.Id, checklist.Items);
        Assert.True(checklist.Items.Count > 1);
        Assert.Equal(checklist.Items.Count, checklist.DoneCount);
    }

    /// <summary>Also checks that all programs accept the effort setting.</summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(Harnesses))]
    public async Task SeesAPicture(HarnessKind harness)
    {
        AgentModel model = await SmallModelOf(harness);
        using var folder = new TestFolder();
        var picture = new DraftImage("a.png", TestPicture.Make(200, 200));
        ValueList<AttachedImage> images = new Storage(folder.Path).SaveImages([picture]);
        var turn = new ChatTurn(
            "What color is this picture? Answer with one word.", CanEditFiles: false, LiveProject!, model.Id,
            SessionId: null)
        {
            Effort = LowEffort,
            ImagePaths = images.Select(image => image.Path).ToValueList()
        };
        (_, ValueList<ChatItem> items) = await Collect(AgentFactory.MakeAgent(harness), turn);
        Print(harness, model.Id, items.Transcript(200));
        Assert.Contains("red", items.Transcript(1_000), StringComparison.OrdinalIgnoreCase);
    }

    // MARK: Permissions

    /// <summary>Checks that each mode asks when it should, and that the answer counts.</summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(HarnessesAndModes))]
    public async Task FollowsThePermissionMode(HarnessKind harness, ModeCase modeCase)
    {
        using var folder = new WorkFolder();
        AgentModel model = await SmallModelOf(harness);
        var askedKinds = new ConcurrentQueue<PermissionRequestKind>();
        const string message =
            "Create the file b.txt with the word hi, using the Write tool. If you are in plan mode, make a one-line "
            + "plan without helpers, then leave plan mode and do it.";
        var turn = new ChatTurn(message, CanEditFiles: true, folder.Path, model.Id, SessionId: null)
        {
            Effort = LowEffort,
            Permissions = new TurnPermissions(modeCase.Mode, AnswerAndRemember(modeCase.Answer, askedKinds))
        };
        await Collect(AgentFactory.MakeAgent(harness), turn);

        Print(harness, modeCase, string.Join(", ", askedKinds));
        Assert.Equal(modeCase.Asks, !askedKinds.IsEmpty);
        Assert.Equal(modeCase.WritesFile, File.Exists(Path.Combine(folder.Path, "b.txt")));
    }

    /// <summary>
    /// A step has to end with an answer in a fixed form, also when the agent asked for permission first.
    /// </summary>
    [Theory(Skip = WhySkipped, SkipUnless = nameof(IsOn), SkipTestWithoutData = true)]
    [MemberData(nameof(HarnessesThatAsk))]
    public async Task AsksWhileWritingAStep(HarnessKind harness)
    {
        using var folder = new WorkFolder();
        AgentModel model = await SmallModelOf(harness);
        var askedKinds = new ConcurrentQueue<PermissionRequestKind>();
        const string prompt =
            "Create the file b.txt with the word hi, using the Write tool. Then give a short summary.";
        const string schema =
            """{"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}""";
        var turn = new AgentTurn(prompt, schema, CanEditFiles: true, folder.Path, model.Id, SessionId: null)
        {
            Effort = LowEffort,
            Permissions = new TurnPermissions(
                PermissionMode.Manual, AnswerAndRemember(PermissionAnswer.Allow, askedKinds))
        };
        AgentReply reply = await AgentFactory.MakeAgent(harness).Run(turn, _ => { });
        Assert.Equal([PermissionRequestKind.Edit], askedKinds);
        string answer = System.Text.Encoding.UTF8.GetString(reply.Answer);
        Assert.NotNull(Json.ReadObject(answer).Text("summary"));
    }

    // MARK: Helpers

    /// <summary>Remembers what the agent asked, and gives the same answer each time.</summary>
    private static PermissionHandler AnswerAndRemember(
        PermissionAnswer answer, ConcurrentQueue<PermissionRequestKind> askedKinds)
    {
        return (request, _) =>
        {
            askedKinds.Enqueue(request.Kind);
            return Task.FromResult(answer);
        };
    }

    private static async Task<AgentModel> SmallModelOf(HarnessKind harness)
    {
        HarnessInfo info = await HarnessChecker.Check(harness);
        Assert.NotNull(info.SmallModel);
        return info.SmallModel;
    }

    private static async Task<(ChatReply Reply, ValueList<ChatItem> Items)> Collect(IChatAgent agent, ChatTurn turn)
    {
        var events = new ConcurrentQueue<ChatEvent>();
        ChatReply reply = await agent.Chat(turn, events.Enqueue);
        ValueList<ChatItem> items = [];
        bool isMessageOpen = false;
        foreach (ChatEvent chatEvent in events)
        {
            items = items.Apply(chatEvent, ref isMessageOpen);
        }
        return (reply, items);
    }

    /// <summary>The results are worth reading, also when all is well.</summary>
    private static void Print(HarnessKind harness, params object?[] details)
    {
        Console.WriteLine($"LIVE {harness.Name()} {string.Join(" ", details)}");
    }

    /// <summary>
    /// Antigravity never asks for permission in the temporary folder of the system, so this is another place.
    /// </summary>
    private sealed class WorkFolder : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(Storage.Standard().Folder, $"live-test-{Guid.NewGuid()}");

        public WorkFolder()
        {
            Directory.CreateDirectory(Path);
        }

        public void Dispose() => PathTools.DeleteFolder(Path);
    }
}

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crosscode.AcpTestHelper;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// Tests for OpenCode, Grok Build, Muse Code and Kiro. The lines from the programs are shortened copies of what
/// OpenCode 2.7.0, Grok Build 1.0.122, Muse Code 1.5.5 and Kiro 3.14.0 printed.
/// </summary>
public class AcpAgentTests
{
    private const string CanResume = """{"loadSession":true,"sessionCapabilities":{"resume":{}}}""";
    private const string PlainSession = """{"sessionId":"s1"}""";

    public static TheoryData<PermissionMode> AllModes => new(PermissionModes.All);

    private static ChatTurn MakeTurn(PermissionMode mode, PermissionHandler? askUser = null)
    {
        return new ChatTurn("Do it", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            Permissions = new TurnPermissions(mode, askUser)
        };
    }

    private static List<string> MessagesIn(AcpScriptOutcome outcome)
    {
        List<string> messages = [];
        foreach (JsonObject parameters in outcome.ParametersOf("session/prompt"))
        {
            messages.Add(string.Concat(parameters.Objects("prompt").Select(part => part.Text("text"))));
        }
        return messages;
    }

    // Answers in a fixed form

    private const string Schema =
        """{"type":"object","properties":{"title":{"type":"string"}},"required":["title"]}""";

    [Theory]
    [InlineData("""{"title":"Fix it"}""")]
    [InlineData("Here it is:\n```json\n{\"title\":\"Fix it\"}\n```\nDone.")]
    [InlineData(""" {"title":"Fix it","more":{"a":1}} """)]
    public void FindsTheAnswer(string message)
    {
        byte[]? data = AcpAgent.FindAnswer(["""{"title":"Old"}""", message], Schema);
        Assert.NotNull(data);
        Assert.Equal("Fix it", Json.ReadObject(Encoding.UTF8.GetString(data)).Text("title"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Fix it")]
    [InlineData("""{"name":"Fix it"}""")]
    [InlineData("""{"title":""")]
    [InlineData("} {")]
    public void DoesNotGuessAnAnswer(string message)
    {
        Assert.Null(AcpAgent.FindAnswer([message], Schema));
    }

    [Fact]
    public void PlansStepsWithoutChangingFiles()
    {
        var turn = new AgentTurn("x", Schema, CanEditFiles: false, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            Permissions = new TurnPermissions(PermissionMode.BypassPermissions)
        };
        ChatTurn workTurn = new AcpAgent(new MuseRules()).MakeWorkTurn(turn);
        Assert.False(workTurn.CanEditFiles);
        Assert.Equal(PermissionMode.Manual, workTurn.Permissions.Mode);
        Assert.Contains("--disable-write", new MuseRules().Arguments(workTurn, PermissionMode.Manual));
    }

    // OpenCode

    private sealed record OpenCodeRule(string Action, string Resource, string Effect);

    private sealed record OpenCodeAgent(List<OpenCodeRule> Permissions);

    private sealed record OpenCodeSettings(List<OpenCodeRule> Permissions, Dictionary<string, OpenCodeAgent> Agents)
    {
        /// <summary>The last rule that fits counts.</summary>
        public string? EffectOf(string action, string agent, string resource = "x")
        {
            OpenCodeRule? rule = Agents[agent].Permissions.LastOrDefault(rule =>
            {
                bool fitsAction = rule.Action == "*" || rule.Action == action;
                bool fitsResource = rule.Resource == "*" || rule.Resource == resource;
                return fitsAction && fitsResource;
            });
            return rule?.Effect;
        }
    }

    private static OpenCodeSettings ReadOpenCodeSettings(PermissionMode mode)
    {
        string text = new OpenCodeRules().Environment(mode)["OPENCODE_CONFIG_CONTENT"];
        // The names have to be in lower case, so this does not use the forgiving options for the web.
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        return JsonSerializer.Deserialize<OpenCodeSettings>(text, options)!;
    }

    /// <summary>
    /// OpenCode allows everything by default, and a project can have rules for single agents.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllModes))]
    public void OpenCodeHasToAsk(PermissionMode mode)
    {
        OpenCodeSettings settings = ReadOpenCodeSettings(mode);
        Assert.Equal(new OpenCodeRule("*", "*", "ask"), settings.Permissions[0]);
        foreach (string agent in new[] { "build", "plan", "general", "explore" })
        {
            Assert.Equal("ask", settings.EffectOf("shell", agent));
            Assert.Equal("ask", settings.EffectOf("a tool of the future", agent));
            Assert.Equal("allow", settings.EffectOf("read", agent));
            Assert.Equal("ask", settings.EffectOf("read", agent, resource: "*.env"));
            Assert.Equal("deny", settings.EffectOf("question", agent));
            Assert.Equal(mode == PermissionMode.Plan ? "deny" : "ask", settings.EffectOf("edit", agent));
        }
    }

    [Fact]
    public void ReadsOpenCodeModels()
    {
        ValueList<AgentModel> models =
            HarnessChecker.ReadOpenCodeModels("opencode/big-pickle\r\nopenrouter/meta/llama\r\nNo models here\r\n");
        Assert.Equal(["opencode/big-pickle", "openrouter/meta/llama"], models.Select(model => model.Id));
        Assert.Equal(["big-pickle", "meta/llama"], models.Select(model => model.Name));
        Assert.Equal([true, false], models.Select(model => model.IsDefault));
        // Another model could cost money.
        var info = new HarnessInfo(HarnessKind.OpenCode, new HarnessInfoStatus.Ready()) { Models = models };
        var choice = new AgentChoice(HarnessKind.OpenCode, "openrouter/meta/llama");
        Assert.Equal("openrouter/meta/llama", info.SmallModelFor(choice)?.Id);
    }

    private static string[] OpenCodeQuestion(string file)
    {
        string path = AcpScript.Quoted(file);
        string start = AcpScript.Update(
            """
            "sessionUpdate":"tool_call","toolCallId":"c1","name":"write","title":"write","kind":"edit","status":"pending","locations":[],"rawInput":{}
            """);
        string question =
            $$$"""
            {"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c1","title":{{{path}}},"kind":"edit","status":"pending","locations":[{"path":{{{path}}}}],"rawInput":{"path":{{{path}}},"content":"hi"},"content":[{"type":"diff","path":{{{path}}},"oldText":null,"newText":"hi"}]},"options":[{"optionId":"once","kind":"allow_once"},{"optionId":"always","kind":"allow_always"},{"optionId":"reject","kind":"reject_once"}]}}
            """;
        return [start, question];
    }

    private static readonly AcpScript OpenCode = new(
        CanResume,
        """
        {"sessionId":"s1","modes":{"currentModeId":"build"},"configOptions":[{"id":"model","category":"model"},{"id":"effort","category":"thought_level","options":[{"value":"low"},{"value":"default"}]},{"id":"mode","category":"mode"}]}
        """);

    private static readonly AcpScript Grok = new(CanResume, PlainSession);

    [Fact]
    public async Task OpenCodeEditsFreelyInItsFolder()
    {
        using var folder = new TestFolder();
        using var otherFolder = new TestFolder();
        string[] prompt = [
            .. OpenCodeQuestion(Path.Combine(folder.Path, "b.txt")),
            .. OpenCodeQuestion(Path.Combine(otherFolder.Path, "hosts"))
        ];
        ChatTurn turn = MakeTurn(PermissionMode.AcceptEdits) with
        {
            Folder = folder.Path, ModelId = "opencode/big-pickle"
        };
        AcpScriptOutcome outcome =
            await OpenCode.Talk(turn, PermissionMode.AcceptEdits, new OpenCodeRules(), [prompt, []]);
        // Nobody can answer the second question, so it is refused.
        Assert.Equal(["once", "reject"], outcome.Decisions);
        Assert.Equal("build", outcome.ParametersOf("session/set_mode")[0].Text("modeId"));
        Assert.True(outcome.IsFinished);
    }

    /// <summary>OpenCode and Grok end their turn when something is refused. That is not a failure.</summary>
    [Fact]
    public async Task GoesOnAfterARefusal()
    {
        AcpScript program = OpenCode with { StopReasons = ["cancelled"] };
        AcpScriptOutcome outcome = await program.Talk(
            MakeTurn(PermissionMode.Manual), PermissionMode.Manual, new OpenCodeRules(),
            [OpenCodeQuestion("/tmp/b.txt"), [AcpScript.Text("I left it out.")]]);
        Assert.Equal(["reject"], outcome.Decisions);
        Assert.True(outcome.IsFinished);
        Assert.Equal(2, MessagesIn(outcome).Count);
        Assert.Equal(new ChatEvent.TextFinished("I left it out."), outcome.Events[^1]);
    }

    [Fact]
    public async Task ReportsATurnThatStoppedForAnotherReason()
    {
        AcpScript program = OpenCode with { StopReasons = ["cancelled"] };
        AcpScriptOutcome outcome = await program.Talk(
            MakeTurn(PermissionMode.Manual), PermissionMode.Manual, new OpenCodeRules(), [[]]);
        Assert.Contains("cancelled", outcome.Builder.Problem);
    }

    /// <summary>Small jobs ask for little effort, but not every model has that level.</summary>
    [Theory]
    [InlineData("low", true)]
    [InlineData("high", false)]
    public async Task LeavesOutAnEffortThatTheModelDoesNotHave(string effort, bool isSent)
    {
        ChatTurn turn = MakeTurn(PermissionMode.Manual) with { Effort = new EffortLevel(effort) };
        AcpScriptOutcome outcome = await OpenCode.Talk(turn, PermissionMode.Manual, new OpenCodeRules(), [[]]);
        Assert.Equal(isSent, outcome.Methods.Contains("session/set_config_option"));
    }

    // Grok Build

    [Fact]
    public void ReadsGrokModels()
    {
        const string line =
            """
            {"id":1,"result":{"_meta":{"modelState":{"currentModelId":"grok-4.6","availableModels":[{"modelId":"grok-4.5","name":"Grok 4.5"},{"modelId":"grok-4.6","name":"Grok 4.6","description":"Latest","_meta":{"reasoningEfforts":[{"id":"xhigh"},{"id":"high"},{"id":"low"}]}}]}}}}
            """;
        ValueList<AgentModel> models = HarnessChecker.ReadGrokModels(line);
        Assert.Equal(["Grok 4.5", "Grok 4.6"], models.Select(model => model.Name));
        Assert.Equal([false, true], models.Select(model => model.IsDefault));
        Assert.Equal(["low", "high", "xhigh"], models[1].EffortLevels.Select(level => level.Id));
        Assert.Empty(HarnessChecker.ReadGrokModels("{}"));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void GrokNeverUsesTheModeInItsOwnSettings(PermissionMode mode)
    {
        IReadOnlyList<string> arguments = new GrokRules().Arguments(MakeTurn(mode), mode);
        string expectedMode = "default";
        if (mode is PermissionMode.Plan or PermissionMode.Auto)
        {
            expectedMode = mode.RawValue();
        }
        Assert.Equal(["--permission-mode", expectedMode, "agent"], arguments.Take(3));
        Assert.DoesNotContain("--always-approve", arguments);
    }

    [Fact]
    public async Task GrokUsesTheSavedSignIn()
    {
        ChatTurn turn = MakeTurn(PermissionMode.Manual);
        AcpScript program = Grok with { SignInMethods = ["grok.com", "xai.api_key", "cached_token"] };
        AcpScriptOutcome outcome = await program.Talk(turn, PermissionMode.Manual, new GrokRules(), [[]]);
        Assert.Equal("cached_token", outcome.ParametersOf("authenticate")[0].Text("methodId"));
        Assert.Equal(["initialize", "authenticate", "session/new"], outcome.Methods.Take(3));

        // This one would open a page in the browser in the middle of a message.
        program = Grok with { SignInMethods = ["grok.com"] };
        AcpScriptOutcome signedOut = await program.Talk(turn, PermissionMode.Manual, new GrokRules(), [[]]);
        Assert.DoesNotContain("authenticate", signedOut.Methods);
    }

    private static readonly string[] GrokPlan =
    [
        AcpScript.Update(
            """
            "sessionUpdate":"tool_call","toolCallId":"c1","title":"exit_plan_mode","rawInput":{}
            """),
        AcpScript.Update(
            """
            "sessionUpdate":"tool_call_update","toolCallId":"c1","kind":"other","title":"Plan: Exit","rawInput":{"variant":"ExitPlanMode"}
            """),
        """{"id":0,"method":"_x.ai/exit_plan_mode","params":{"sessionId":"s1","toolCallId":"c1","planContent":"1. Add it."}}""",
        AcpScript.Update("\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"c1\",\"status\":\"failed\"")
    ];

    [Fact]
    public async Task GrokStartsAfterTheUserAgreesToThePlan()
    {
        AcpScript program = Grok with { StopReasons = ["cancelled"] };
        PermissionRequestKind? askedKind = null;
        ChatTurn turn = MakeTurn(PermissionMode.Plan, (request, _) =>
        {
            askedKind = request.Kind;
            return Task.FromResult(PermissionAnswer.Allow);
        });
        AcpScriptOutcome outcome = await program.Talk(
            turn, PermissionMode.Plan, new GrokRules(), [GrokPlan, [AcpScript.Text("Added.")]]);
        Assert.Equal(PermissionRequestKind.Plan, askedKind);
        Assert.Equal(
            [new ChatEvent.TextFinished("1. Add it."), new ChatEvent.TextFinished("Added.")],
            outcome.Events.Where(chatEvent => chatEvent is not ChatEvent.TextAdded));
        Assert.Equal(
            ["plan", "default"],
            outcome.ParametersOf("session/set_mode").Select(parameters => parameters.Text("modeId")));
        Assert.True(outcome.IsFinished);
    }

    [Fact]
    public async Task GrokStopsWhenTheUserRejectsThePlan()
    {
        AcpScript program = Grok with { StopReasons = ["cancelled"] };
        ChatTurn turn = MakeTurn(PermissionMode.Plan, (_, _) => Task.FromResult(PermissionAnswer.Deny));
        AcpScriptOutcome outcome = await program.Talk(turn, PermissionMode.Plan, new GrokRules(), [GrokPlan]);
        Assert.Single(MessagesIn(outcome));
        Assert.True(outcome.IsFinished);
    }

    /// <summary>Grok first says only the name of the tool, and what kind it is in the next line.</summary>
    [Fact]
    public async Task ShowsGrokToolsOnceTheirKindIsKnown()
    {
        string[] lines =
        [
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call","toolCallId":"c1","title":"write","rawInput":{"file_path":"/tmp/b.txt"}
                """),
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call_update","toolCallId":"c1","kind":"edit","title":"Write","locations":[{"path":"/tmp/b.txt"}]
                """),
            AcpScript.Update("\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"c1\",\"status\":\"completed\"")
        ];
        AcpScriptOutcome outcome = await Grok.Talk(
            MakeTurn(PermissionMode.Manual), PermissionMode.Manual, new GrokRules(), [lines]);
        Assert.Equal(
            new ChatEvent.ToolStarted(new ToolUse("c1", ToolUseKind.Edit, "Edited b.txt")), outcome.Events[0]);
        Assert.Equal(2, outcome.Events.Count);
    }

    /// <summary>Some agents only send the changed text when they are done.</summary>
    [Fact]
    public async Task SaysWhatAnEditDidOnceThatIsKnown()
    {
        string[] lines =
        [
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call","toolCallId":"c1","kind":"edit","title":"Edit","locations":[{"path":"/tmp/b.js"}]
                """),
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call_update","toolCallId":"c1","status":"completed","content":[{"type":"diff","path":"/tmp/b.js","oldText":"const limit = 20\n","newText":"const limit = 50\n"}]
                """)
        ];
        AcpScriptOutcome outcome = await Grok.Talk(
            MakeTurn(PermissionMode.Manual), PermissionMode.Manual, new GrokRules(), [lines]);
        Assert.Equal<ChatEvent>([
            new ChatEvent.ToolStarted(new ToolUse("c1", ToolUseKind.Edit, "Edited b.js")),
            new ChatEvent.ToolFinished("c1", Output: "", Failed: false, "Changed b.js: const limit = 50")
        ], outcome.Events);
    }

    [Fact]
    public async Task ShowsTheCommandOfOpenCode()
    {
        string[] lines =
        [
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call","toolCallId":"c1","title":"shell","kind":"execute","status":"pending","rawInput":{"cwd":"/tmp"}
                """),
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call_update","toolCallId":"c1","status":"in_progress","kind":"execute","title":"ls","rawInput":{"command":"ls","cwd":"/tmp"}
                """)
        ];
        AcpScriptOutcome outcome = await OpenCode.Talk(
            MakeTurn(PermissionMode.Manual), PermissionMode.Manual, new OpenCodeRules(), [lines]);
        Assert.Equal(
            [new ChatEvent.ToolStarted(new ToolUse("c1", ToolUseKind.Command, "Listed the files", "ls"))], outcome.Events);
    }

    // Muse Code

    [Fact]
    public void LeavesTheCommandOutOfTheOutput()
    {
        JsonObject fields = Json.ReadObject(
            """
            {"rawInput":{"command":"ls"},"content":[{"type":"content","content":{"type":"text","text":"```\nls\n```"}},{"type":"content","content":{"type":"text","text":"```\r\na.txt\r\n```"}}]}
            """)!;
        Assert.Equal("```\na.txt\n```", new AcpToolCall("c1", fields).Output);
    }

    [Fact]
    public void ReadsMuseModels()
    {
        ValueList<AgentModel> models =
            HarnessChecker.ReadMuseModels("muse-spark-1.3\nmuse-ember\n\nerror: missing meta credentials\n");
        Assert.Equal(["muse-spark-1.3", "muse-ember"], models.Select(model => model.Id));
        Assert.Equal([true, false], models.Select(model => model.IsDefault));
    }

    /// <summary>
    /// Muse Code edits files without asking in all of its modes, so only this option keeps it from editing.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllModes))]
    public void MuseOnlyWritesWhenTheModeAllowsIt(PermissionMode mode)
    {
        var rules = new MuseRules();
        ChatTurn asking = MakeTurn(mode) with { CanEditFiles = false };
        Assert.Contains("--disable-write", rules.Arguments(asking, asking.PermissionModeFor(HarnessKind.MuseCode)));

        ChatTurn editing = MakeTurn(mode);
        IReadOnlyList<string> arguments = rules.Arguments(editing, editing.PermissionModeFor(HarnessKind.MuseCode));
        bool mayWrite = mode is PermissionMode.AcceptEdits or PermissionMode.Auto or PermissionMode.BypassPermissions;
        Assert.Equal(!mayWrite, arguments.Contains("--disable-write"));
        Assert.Equal(mode == PermissionMode.BypassPermissions, arguments.Contains("--disable-sandbox"));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void TheUserAnswersTheQuestionsOfMuse(PermissionMode mode)
    {
        IReadOnlyDictionary<string, string> environment = new MuseRules().Environment(mode);
        bool isReviewerOff = environment.GetValueOrDefault("MUSE_DISABLE_APPROVAL_JUDGE") == "1";
        Assert.Equal(mode != PermissionMode.Auto, isReviewerOff);
    }

    [Fact]
    public async Task MuseIsToldToPlan()
    {
        var program = new AcpScript(CanResume, """{"sessionId":"s1","modes":{"currentModeId":"onRequest"}}""");
        AcpScriptOutcome outcome = await program.Talk(
            MakeTurn(PermissionMode.Plan), PermissionMode.Plan, new MuseRules(), [[]]);
        Assert.StartsWith("Only write a plan", MessagesIn(outcome)[0]);
        Assert.Equal("promptUnmatched", outcome.ParametersOf("session/set_mode")[0].Text("modeId"));
    }

    // Kiro

    private const string KiroSession =
        """
        {"sessionId":"s1","modes":{"currentModeId":"vibe"},"configOptions":[{"id":"mode","category":"mode"},{"id":"model","category":"model","options":[{"value":"auto","_meta":{}}]},{"id":"autopilot","currentValue":"on"}]}
        """;

    private static readonly AcpScript Kiro = new("{}", KiroSession);

    private static List<string?> KiroSettingsIn(AcpScriptOutcome outcome)
    {
        return outcome.ParametersOf("session/set_config_option").Select(setting => setting.Text("value")).ToList();
    }

    /// <summary>Kiro first says what it will do, and then asks with only the name of the tool.</summary>
    private static string[] KiroQuestion(string tool, string input, string file, int id = 0)
    {
        string path = AcpScript.Quoted(file);
        string start = AcpScript.Update(
            $$"""
            "sessionUpdate":"tool_call","toolCallId":"c{{id}}","title":"{{tool}}","kind":"edit","status":"in_progress","rawInput":{"path":{{path}},{{input}}},"locations":[{"path":{{path}}}]
            """);
        string emptyChange = AcpScript.Update(
            $$"""
            "sessionUpdate":"tool_call_update","toolCallId":"c{{id}}","status":"pending","content":[{"type":"diff","path":"","newText":"","oldText":""}]
            """);
        string question =
            $$$"""
            {"id":{{{id}}},"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c{{{id}}}","status":"pending","title":"{{{tool}}}"},"options":[{"optionId":"accept","kind":"allow_once"},{"optionId":"always-accept","kind":"allow_always"},{"optionId":"reject","kind":"reject_once"},{"optionId":"always-reject","kind":"reject_always"}],"_meta":{"kiro":{"askKind":"tool_call_approval"}} }}
            """;
        return [start, emptyChange, question];
    }

    [Fact]
    public void ReadsKiroModels()
    {
        const string output =
            """
            {"models":[{"model_name":"auto","description":"Chosen by task","model_id":"auto","rate_multiplier":1.0},{"model_name":"claude-opus-4.8","model_id":"claude-opus-4.8","rate_multiplier":2.2,"additional_fields":{"properties":{"output_config":{"properties":{"effort":{"enum":["max","low"]}}}}}}],"default_model":"auto"}
            """;
        ValueList<AgentModel> models = HarnessChecker.ReadKiroModels(output);
        Assert.Equal(["auto", "claude-opus-4.8"], models.Select(model => model.Id));
        Assert.Equal([true, false], models.Select(model => model.IsDefault));
        Assert.Equal("Chosen by task \u00B7 1x credits", models[0].Details);
        Assert.Equal("2.2x credits", models[1].Details);
        Assert.Empty(models[0].EffortLevels);
        Assert.Equal(["low", "max"], models[1].EffortLevels.Select(level => level.Id));
        Assert.Empty(HarnessChecker.ReadKiroModels("Not logged in."));
    }

    [Fact]
    public async Task KiroEditsFreelyInItsFolder()
    {
        using var folder = new TestFolder();
        using var otherFolder = new TestFolder();
        const string input = "\"text\":\"hi\"";
        string[] prompt = [
            .. KiroQuestion("Write File", input, Path.Combine(folder.Path, "b.txt")),
            .. KiroQuestion("Write File", input, Path.Combine(otherFolder.Path, "hosts"), id: 1)
        ];
        ChatTurn turn = MakeTurn(PermissionMode.AcceptEdits) with { Folder = folder.Path };
        AcpScriptOutcome outcome =
            await Kiro.Talk(turn, PermissionMode.AcceptEdits, new KiroRules(), [prompt, []]);
        // Nobody can answer the second question, so it is refused.
        Assert.Equal(["accept", "reject"], outcome.Decisions);
        Assert.Equal("vibe", outcome.ParametersOf("session/set_mode")[0].Text("modeId"));
        Assert.Equal(["on"], KiroSettingsIn(outcome));
        Assert.True(outcome.IsFinished);
    }

    [Fact]
    public async Task ShowsWhatKiroWantsToChange()
    {
        // The questions arrive on other threads.
        var asked = new ConcurrentQueue<PermissionRequest>();
        ChatTurn turn = MakeTurn(PermissionMode.Manual, (request, _) =>
        {
            asked.Enqueue(request);
            return Task.FromResult(PermissionAnswer.Deny);
        });
        string[] prompt = [
            .. KiroQuestion("Write File", "\"text\":\"hi\"", "/tmp/b.txt"),
            .. KiroQuestion("Replace in File", "\"oldStr\":\"a\",\"newStr\":\"b\"", "/tmp/c.txt", id: 1),
            .. KiroQuestion(
                "Replace in File", "\"oldStr\":\"a\",\"newStr\":\"b\",\"replace_all\":true", "/tmp/d.txt", id: 2)
        ];
        AcpScriptOutcome outcome = await Kiro.Talk(turn, PermissionMode.Manual, new KiroRules(), [prompt, []]);
        PermissionRequest[] questions = asked.ToArray();
        Assert.Equal(["Write b.txt?", "Edit c.txt?", "Replace in File?"], questions.Select(request => request.Title));
        Assert.Equal("hi", questions[0].Details);
        Assert.Equal("- a\n+ b", questions[1].Details);
        Assert.Contains("replace_all", questions[2].Details);
        Assert.Equal(["reject", "reject", "reject"], outcome.Decisions);
    }

    /// <summary>
    /// A rule that the user saved in Kiro can allow all edits. Kiro then only asks about the result.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KiroNeverEditsWhenItMayOnlyRead(bool isPlanning)
    {
        AcpScript program = Kiro with { StopReasons = ["cancelled"] };
        PermissionMode mode = isPlanning ? PermissionMode.Plan : PermissionMode.Manual;
        var askedKinds = new ConcurrentQueue<PermissionRequestKind>();
        ChatTurn turn = MakeTurn(mode, (request, _) =>
        {
            askedKinds.Enqueue(request.Kind);
            return Task.FromResult(PermissionAnswer.Deny);
        }) with { CanEditFiles = isPlanning };
        const string question =
            """
            {"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"turn_approval_1","status":"pending","title":"Review changes"},"options":[{"optionId":"accept","kind":"allow_once"},{"optionId":"reject","kind":"reject_once"}],"_meta":{"kiro":{"type":"turn_approval"}}}}
            """;
        // After planning, the user refuses to start. Otherwise, Crosscode asks Kiro to go on without the change.
        string[][] prompts = isPlanning ? [[question]] : [[question], []];
        AcpScriptOutcome outcome = await program.Talk(turn, mode, new KiroRules(), prompts);
        Assert.Equal(["reject"], outcome.Decisions);
        Assert.Equal(["off"], KiroSettingsIn(outcome));
        // The only thing to ask is whether to start after planning.
        PermissionRequestKind[] expectedKinds = isPlanning ? [PermissionRequestKind.Plan] : [];
        Assert.Equal(expectedKinds, askedKinds);
    }

    private static readonly string KiroPlan = AcpScript.Update(
        """
        "sessionUpdate":"tool_call","toolCallId":"c1","title":"Switch to Execution","kind":"other","status":"in_progress","rawInput":{"plan":"1. Add it."}
        """);

    /// <summary>Kiro does not wait for the user after its plan, so Crosscode has to stop it.</summary>
    [Fact]
    public async Task KiroWaitsUntilTheUserAgreesToThePlan()
    {
        AcpScript program = Kiro with { StopReasons = ["cancelled"], LineThatWaits = KiroPlan };
        PermissionRequestKind? askedKind = null;
        ChatTurn turn = MakeTurn(PermissionMode.Plan, (request, _) =>
        {
            askedKind = request.Kind;
            return Task.FromResult(PermissionAnswer.Allow);
        });
        AcpScriptOutcome outcome = await program.Talk(
            turn, PermissionMode.Plan, new KiroRules(), [[KiroPlan], [AcpScript.Text("Added.")]]);
        Assert.Equal(PermissionRequestKind.Plan, askedKind);
        Assert.Equal(
            [
                new ChatEvent.TextFinished("1. Add it."), new ChatEvent.TextAdded("Added."),
                new ChatEvent.TextFinished("Added.")
            ],
            outcome.Events);
        JsonObject stopRequest = Assert.Single(outcome.ParametersOf("session/cancel"));
        Assert.Equal("s1", stopRequest.Text("sessionId"));
        Assert.Equal(
            ["plan", "vibe"],
            outcome.ParametersOf("session/set_mode").Select(parameters => parameters.Text("modeId")));
        Assert.Equal(["off", "on"], KiroSettingsIn(outcome));
        Assert.True(outcome.IsFinished);
    }

    /// <summary>Kiro asks this when it is stuck. "Allow" and "Deny" are no answers to it.</summary>
    [Fact]
    public async Task DoesNotShowQuestionsThatNobodyCanRefuse()
    {
        const string question =
            """
            {"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{"toolCallId":"c1","title":"What would you like me to do?","status":"pending"},"options":[{"optionId":"cancel","kind":"allow_once"},{"optionId":"keep-iterating","kind":"allow_once"}]}}
            """;
        bool wasAsked = false;
        ChatTurn turn = MakeTurn(PermissionMode.Manual, (_, _) =>
        {
            wasAsked = true;
            return Task.FromResult(PermissionAnswer.Allow);
        });
        AcpScriptOutcome outcome =
            await Kiro.Talk(turn, PermissionMode.Manual, new KiroRules(), [[question], []]);
        Assert.False(wasAsked);
        Assert.Empty(outcome.Decisions);
        Assert.True(outcome.IsFinished);
    }

    /// <summary>
    /// Without a sign-in, Kiro says that it can't continue conversations. That is not the real problem.
    /// </summary>
    [Fact]
    public async Task KiroAsksToSignInFirst()
    {
        var program = new AcpScript("""{"loadSession":false}""", "{}") { SignInMethods = ["kiro-login"] };
        ChatTurn turn = MakeTurn(PermissionMode.Manual) with { SessionId = "s1" };
        AcpScriptOutcome outcome = await program.Talk(turn, PermissionMode.Manual, new KiroRules(), []);
        Assert.Equal(HarnessKind.Kiro, outcome.Builder.HarnessToSignIn);
        Assert.Equal("nobody is signed in", outcome.Builder.Problem);
        Assert.Equal(["initialize"], outcome.Methods);
    }

    /// <summary>
    /// Kiro can open a conversation before its models are loaded. The settings then arrive just before or after that.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitsForTheModelsOfKiro(bool arriveFirst)
    {
        // A conversation that goes on starts with only the model that it used before.
        const string session =
            """
            {"sessionId":"s1","modes":{},"configOptions":[{"id":"model","category":"model","options":[{"value":"old"}]}]}
            """;
        string models = AcpScript.Update(
            """
            "sessionUpdate":"config_option_update","configOptions":[{"id":"model","category":"model","options":[{"value":"m1","_meta":{}}]},{"id":"effortLevel","category":"thought_level","options":[{"value":"high"}]}]
            """);
        var program = new AcpScript("{}", session)
        {
            LinesBeforeSession = arriveFirst ? [models] : [],
            LinesAfterSession = arriveFirst ? [] : [models]
        };
        ChatTurn turn = MakeTurn(PermissionMode.Manual) with { ModelId = "m1", Effort = new EffortLevel("high") };
        AcpScriptOutcome outcome = await program.Talk(
            turn, PermissionMode.Manual, new KiroRules(), [[AcpScript.Text("Hi.")]]);
        Assert.Equal(["m1", "high"], KiroSettingsIn(outcome));
        Assert.True(outcome.IsFinished);
    }

    [Fact]
    public async Task SaysThatKiroCouldNotLoadItsModels()
    {
        ChatTurn turn = MakeTurn(PermissionMode.Manual) with { ModelId = "m1" };
        var rules = new KiroRules { TimeToWaitForModels = TimeSpan.FromMilliseconds(100) };
        var program = new AcpScript("{}", """{"sessionId":"s1","modes":{},"configOptions":[]}""");
        AcpScriptOutcome outcome = await program.Talk(turn, PermissionMode.Manual, rules, []);
        Assert.Contains("could not load its models", outcome.Builder.Problem);
        Assert.Equal(["initialize", "session/new"], outcome.Methods);
    }

    [Fact]
    public async Task ExplainsHowToUseAnotherKiroAccount()
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(folder, new LoginScenario("login",
        [
            new LoginStep(Print: "error: Already logged in, please logout with kiro-cli logout first"),
            new LoginStep(ExitCode: 1)
        ]));
        CrosscodeError error = await Assert.ThrowsAsync<CrosscodeError>(
            () => new AgentLogin(HarnessKind.Kiro).RunProgram(program, new Dictionary<string, string>(), _ => { }));
        Assert.Contains("kiro-cli logout", error.Message);
        Assert.Contains("sign in here again", error.Message);
    }

    // Modes, sign-in and skills

    [Fact]
    public void SaysWhichModesDoNotWork()
    {
        const PermissionMode manual = PermissionMode.Manual;
        Assert.False(manual.IsAvailable(HarnessKind.MuseCode, SessionMode.Edit));
        Assert.True(manual.IsAvailable(HarnessKind.MuseCode, SessionMode.Ask));
        Assert.Equal(PermissionMode.DontAsk, manual.Adjusted(HarnessKind.MuseCode, SessionMode.Edit));
        Assert.Equal(PermissionMode.AcceptEdits, manual.Adjusted(HarnessKind.MuseCode, SessionMode.Steps));
        Assert.Equal(
            PermissionMode.AcceptEdits, PermissionMode.Auto.Adjusted(HarnessKind.OpenCode, SessionMode.Edit));
        Assert.Equal(PermissionMode.AcceptEdits, PermissionMode.Auto.Adjusted(HarnessKind.Kiro, SessionMode.Edit));
        foreach (PermissionMode mode in PermissionModes.All)
        {
            Assert.True(mode.IsAvailable(HarnessKind.GrokBuild, SessionMode.Edit));
            Assert.Equal(mode != PermissionMode.Auto, mode.IsAvailable(HarnessKind.Kiro, SessionMode.Edit));
        }
    }

    [Fact]
    public void ShowsTheCodeToCompare()
    {
        var grokPage = new Uri("https://accounts.x.ai/oauth2/device?user_code=ABCD-1234");
        var musePage = new Uri("https://auth.meta.com/oauth/device/?code=EFGH-5678");
        Assert.Equal(new AgentLoginEvent.Page(grokPage), AgentLogin.ReadLine("  " + grokPage.AbsoluteUri));
        Assert.Equal("ABCD-1234", HarnessKind.GrokBuild.CodeToCompare(grokPage));
        Assert.Equal("EFGH-5678", HarnessKind.MuseCode.CodeToCompare(musePage));
        // The page of Claude Code has something else with this name.
        Assert.Null(HarnessKind.ClaudeCode.CodeToCompare(musePage));
    }

    /// <summary>Without arguments, these programs would start a conversation that never ends.</summary>
    [Theory]
    [InlineData(HarnessKind.OpenCode)]
    [InlineData(HarnessKind.GrokBuild)]
    public async Task DoesNotStartAProgramToSeeIfSomeoneIsSignedIn(HarnessKind harness)
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(folder, new(Arguments: null, [new(ExitCode: 1)]));
        Assert.False(await AgentLogin.IsSignedOut(harness, program));
    }

    [Theory]
    [InlineData(HarnessKind.OpenCode, ".opencode")]
    [InlineData(HarnessKind.GrokBuild, ".grok")]
    [InlineData(HarnessKind.MuseCode, ".agents")]
    [InlineData(HarnessKind.Kiro, ".kiro")]
    public void FindsSkillsInTheFoldersOfTheAgent(HarnessKind harness, string settingsFolder)
    {
        using var home = new TestFolder();
        string project = Path.Combine(home.Path, "project");
        MakeSkill(Path.Combine(project, settingsFolder), "Near");
        // Kiro does not read the skills of Claude Code.
        string sharedFolder = harness == HarnessKind.Kiro ? ".agents" : ".claude";
        MakeSkill(Path.Combine(home.Path, sharedFolder), "Far");

        List<Skill> skills = SkillFinder.ReadSkillFolders(harness, project, home.Path);
        Assert.Equal(["Near"], skills.Select(skill => skill.Details));
        Assert.Equal(harness, skills[0].Harness);

        // Muse Code ignores the skills of projects that it does not trust yet, and Kiro does not start skills
        // for other programs. Both get the instructions.
        string message = SkillUse.Prepare("/notes today", harness, skills);
        bool needsInstructions = harness is HarnessKind.MuseCode or HarnessKind.Kiro;
        Assert.Equal(needsInstructions, message.Contains("Write notes."));
        Assert.Equal(!needsInstructions, message == "/notes today");
    }

    private static void MakeSkill(string settingsFolder, string details)
    {
        string skillFolder = Path.Combine(settingsFolder, "skills", "notes");
        Directory.CreateDirectory(skillFolder);
        File.WriteAllText(
            Path.Combine(skillFolder, "SKILL.md"),
            $"---\nname: notes\ndescription: {details}\n---\nWrite notes.");
    }
}

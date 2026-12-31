using System.Text;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>The lines from the program are shortened copies of what the real one printed.</summary>
public class AntigravityTests
{
    // Models and usage

    [Fact]
    public void MakesOneModelOfAllEffortLevels()
    {
        const string output = "Fetching available models...\n"
            + "gemini-helium-high\tGemini Helium (High)\n"
            + "gemini-helium-xhigh\tGemini Helium (XHigh)\n"
            + "gemini-helium-low\tGemini Helium (Low)\n"
            + "gemini-4-hydrogen-medium\tGemini Hydrogen (Medium)\n"
            + "custom\tMy model";
        ValueList<AgentModel> models = HarnessChecker.ReadAntigravityModels(output);
        Assert.Equal(["gemini-helium", "gemini-4-hydrogen", "custom"], models.Select(model => model.Id));
        Assert.Equal(["Gemini Helium", "Gemini Hydrogen", "My model"], models.Select(model => model.Name));
        Assert.Equal(["low", "high", "xhigh"], models[0].EffortLevels.Select(level => level.Id));
        Assert.Empty(models[2].EffortLevels);
        Assert.Equal([true, false, false], models.Select(model => model.IsDefault));
        Assert.Empty(HarnessChecker.ReadAntigravityModels("Error: Please sign in to view available models."));

        var info = new HarnessInfo(HarnessKind.Antigravity, new HarnessInfoStatus.Ready()) { Models = models };
        Assert.Equal("gemini-helium", info.SmallModel?.Id);
    }

    [Fact]
    public void ReadsHowMuchIsUsed()
    {
        const string line =
            """
            {"command":{"name":"usage","data":{"groups":[{"buckets":[{"window":"weekly","remaining_fraction":0.75,"reset_time":"2027-01-06T09:14:10Z"}]},{"buckets":[{"window":"weekly","remaining_fraction":1},{"window":"unknown","remaining_fraction":0}]}]}}}
            """;
        ValueList<UsageLimit> limits = UsageLimit.ReadAntigravity(line);
        Assert.Equal(["Weekly"], limits.Select(limit => limit.Name));
        Assert.Equal([25], limits.Select(limit => limit.UsedPercent));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_799_226_850), limits[0].ResetsAt);
        Assert.Empty(UsageLimit.ReadAntigravity(""));
    }

    // Answers in a fixed form

    [Fact]
    public void AsksForAnAnswerInTheSameConversation()
    {
        var turn = new AgentTurn(
            "x", "{}", CanEditFiles: true, Path.GetTempPath(), ModelId: "gemini-helium", SessionId: null)
        {
            Effort = new EffortLevel("high")
        };
        Assert.Equal(
            ["--model", "gemini-helium", "--effort", "high", "--conversation", "s1"],
            AntigravityAgent.AnswerArguments(turn, "s1").TakeLast(6));

        AgentTurn quickTurn = turn with { IsQuickQuestion = true };
        Assert.Equal(["--effort", "low"], AntigravityAgent.AnswerArguments(quickTurn, null).TakeLast(2));
    }

    [Fact]
    public void ReadsTheAnswer()
    {
        var builder = new ReplyBuilder();
        AntigravityAgent.ReadAnswer("""{"event":"step_update","step_update":{"text_delta":"hi"}}""", builder);
        AntigravityAgent.ReadAnswer(
            """
            {"event":"result","result":{"conversation_id":"s1","status":"SUCCESS","response":"hi","structured_output":{"summary":"done"}}}
            """, builder);
        AgentReply reply = builder.MakeReply("Antigravity", new CommandResult(0, "", ""));
        Assert.Equal("s1", reply.SessionId);
        Assert.Equal("""{"summary":"done"}""", Encoding.UTF8.GetString(reply.Answer));

        AntigravityAgent.ReadAnswer(
            """{"event":"result","result":{"conversation_id":"","status":"ERROR","error":"invalid model"}}""", builder);
        Assert.Equal("invalid model", builder.Problem);
    }

    [Fact]
    public void PlanningAStepNeverEditsFiles()
    {
        var turn = new AgentTurn("x", "{}", CanEditFiles: false, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            Permissions = new TurnPermissions(PermissionMode.BypassPermissions)
        };
        ChatTurn chatTurn = AntigravityAgent.MakeChatTurn(turn);
        Assert.Equal(PermissionMode.Manual, chatTurn.PermissionModeFor(HarnessKind.Antigravity));
        Assert.False(chatTurn.CanEditFiles);
    }

    // Conversations

    /// <summary>What the real program answered, without the parts that Crosscode does not read.</summary>
    private static readonly AcpScript Program = new(
        """
        {"loadSession":true,"promptCapabilities":{"image":true},"sessionCapabilities":{"resume":{},"load":{}}}
        """,
        """
        {"sessionId":"s1","modes":{"currentModeId":"default"},"configOptions":[{"id":"model","category":"model"},{"id":"thought_level","category":"thought_level"},{"id":"mode","category":"mode"}]}
        """);

    private static ChatTurn MakeTurn(PermissionMode mode = PermissionMode.Manual, PermissionHandler? askUser = null)
    {
        return new ChatTurn("Do it", CanEditFiles: true, Path.GetTempPath(), ModelId: "gemini-helium", SessionId: null)
        {
            Effort = new EffortLevel("low"),
            Permissions = new TurnPermissions(mode, askUser)
        };
    }

    private static Task<AcpScriptOutcome> Talk(ChatTurn turn, params string[][] prompts)
    {
        PermissionMode mode = turn.PermissionModeFor(HarnessKind.Antigravity);
        return Program.Talk(turn, mode, new AntigravityRules(), prompts);
    }

    private const string WriteFile =
        """
        "toolCallId":"t1","kind":"edit","title":"File a.txt","locations":[{"path":"/x/a.txt"}],"rawInput":{"Path":"/x/a.txt"},"content":[{"type":"diff","path":"/x/a.txt","oldText":"one","newText":"two"}]
        """;
    private const string RunCommand =
        """
        "toolCallId":"t2","kind":"execute","title":"ls","rawInput":{"CommandLine":"ls","toolSummary":"List files"}
        """;

    private static string Question(string toolCall)
    {
        return $$$"""
            {"id":"7","method":"session/request_permission","params":{"sessionId":"s1","toolCall":{{{{toolCall}}}},"options":[{"optionId":"always","kind":"allow_always"},{"optionId":"allow","kind":"allow_once"},{"optionId":"deny","kind":"reject_once"}]}}
            """;
    }

    [Fact]
    public async Task ShowsMessagesAndTools()
    {
        AcpScriptOutcome outcome = await Talk(MakeTurn(), [
            AcpScript.Text("I will ", "m1"), AcpScript.Text("look.", "m1"),
            AcpScript.Update("\"sessionUpdate\":\"tool_call\"," + RunCommand),
            AcpScript.Update("\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"t2\",\"status\":\"in_progress\""),
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call_update","toolCallId":"t2","status":"completed","content":[{"type":"content","content":{"type":"text","text":"a.txt"}}]
                """),
            """
            {"method":"session/update","params":{"sessionId":"helper","update":{"sessionUpdate":"agent_message_chunk","messageId":"h","content":{"text":"hidden"}}}}
            """,
            AcpScript.Text("  Done.", "m2"),
            AcpScript.Update("\"sessionUpdate\":\"usage_update\",\"used\":120,\"size\":1000")
        ]);
        Assert.Equal<ChatEvent>([
            new ChatEvent.TextAdded("I will "), new ChatEvent.TextAdded("look."),
            new ChatEvent.TextFinished("I will look."),
            new ChatEvent.ToolStarted(new ToolUse("t2", ToolUseKind.Command, "List files", "ls")),
            new ChatEvent.ToolFinished("t2", "a.txt", Failed: false),
            new ChatEvent.TextAdded("Done."), new ChatEvent.TextFinished("Done.")
        ], outcome.Events);
        Assert.True(outcome.IsFinished);
        Assert.Equal("s1", outcome.Builder.SessionId);
        Assert.Equal(new ContextUsage(120, 1_000), outcome.Builder.ContextUsage);
        Assert.Equal([
            "initialize", "session/new", "session/set_config_option", "session/set_config_option",
            "session/set_mode", "session/prompt"
        ], outcome.Methods);
        // The model must come before the effort.
        Assert.Equal(
            ["gemini-helium", "low"],
            outcome.ParametersOf("session/set_config_option").Select(setting => setting.Text("value")));
    }

    [Fact]
    public async Task ContinuesAnEarlierConversation()
    {
        AcpScriptOutcome outcome = await Talk(MakeTurn() with { SessionId = "s1" }, [[]]);
        Assert.Equal("session/resume", outcome.Methods[1]);
        Assert.Equal("s1", outcome.ParametersOf("session/resume")[0].Text("sessionId"));
    }

    [Theory]
    [InlineData(PermissionMode.Plan, "plan")]
    [InlineData(PermissionMode.Manual, "default")]
    [InlineData(PermissionMode.AcceptEdits, "accept-edits")]
    [InlineData(PermissionMode.Auto, "auto")]
    [InlineData(PermissionMode.DontAsk, "default")]
    [InlineData(PermissionMode.BypassPermissions, "default")]
    public async Task UsesTheMatchingMode(PermissionMode mode, string name)
    {
        AcpScriptOutcome outcome = await Talk(MakeTurn(mode), [[]]);
        Assert.Equal([name], ModesIn(outcome));
        Assert.Equal(
            mode == PermissionMode.BypassPermissions,
            AntigravityAgent.ServerArguments(mode).Contains("--dangerously-skip-permissions"));
    }

    private static List<string?> ModesIn(AcpScriptOutcome outcome)
    {
        return outcome.ParametersOf("session/set_mode").Select(parameters => parameters.Text("modeId")).ToList();
    }

    [Fact]
    public async Task SendsTheUsersAnswer()
    {
        PermissionRequest? asked = null;
        AcpScriptOutcome allowed = await Talk(MakeTurn(PermissionMode.Manual, (request, _) =>
        {
            asked = request;
            return Task.FromResult(PermissionAnswer.Allow);
        }), [Question(RunCommand)]);
        Assert.NotNull(asked);
        // The program uses the same ids in every conversation, so "7" would not be enough.
        Assert.NotEqual("7", asked.Id);
        Assert.Equal(
            new PermissionRequest(asked.Id, PermissionRequestKind.Command, "Run this command?", "List files", "ls"),
            asked);
        // Not "always", because the user only agreed to this one.
        Assert.Equal(["allow"], allowed.Decisions);
        Assert.Single(allowed.ParametersOf("session/prompt"));

        // The program stops after a refusal, so Crosscode asks it to go on.
        AcpScriptOutcome denied = await Talk(MakeTurn(PermissionMode.Manual, (request, _) =>
        {
            asked = request;
            return Task.FromResult(PermissionAnswer.Deny);
        }), [Question(WriteFile)], [AcpScript.Text("Fine.", "m1")]);
        Assert.Equal(
            new PermissionRequest(asked.Id, PermissionRequestKind.Edit, "Edit a.txt?", "/x/a.txt", "- one\n+ two"),
            asked);
        Assert.Equal(["deny"], denied.Decisions);
        Assert.Equal(2, denied.ParametersOf("session/prompt").Count);
        Assert.Equal(new ChatEvent.TextFinished("Fine."), denied.Events[^1]);
    }

    /// <summary>Otherwise the agent would wait forever for an answer.</summary>
    [Fact]
    public async Task RefusesWhenTheQuestionCouldNotBeShown()
    {
        ChatTurn turn = MakeTurn(PermissionMode.Manual, (_, _) => throw new InvalidOperationException("No window"));
        AcpScriptOutcome outcome = await Talk(turn, [Question(RunCommand)], []);
        Assert.Equal(["deny"], outcome.Decisions);
        Assert.True(outcome.IsFinished);
    }

    [Fact]
    public async Task DoesNotContinueForever()
    {
        string[] refused = [Question(RunCommand)];
        AcpScriptOutcome outcome = await Talk(MakeTurn(), refused, refused, refused, refused);
        Assert.Equal(["deny", "deny", "deny", "deny"], outcome.Decisions);
        Assert.True(outcome.IsFinished);
    }

    [Theory]
    [InlineData(PermissionMode.Manual, false)]
    [InlineData(PermissionMode.DontAsk, true)]
    public async Task RefusesEditsWithoutAsking(PermissionMode mode, bool canEditFiles)
    {
        bool wasAsked = false;
        ChatTurn turn = MakeTurn(mode, (_, _) =>
        {
            wasAsked = true;
            return Task.FromResult(PermissionAnswer.Allow);
        });
        AcpScriptOutcome outcome = await Talk(turn with { CanEditFiles = canEditFiles }, [Question(WriteFile)], []);
        Assert.Equal(["deny"], outcome.Decisions);
        Assert.False(wasAsked);
    }

    [Theory]
    [InlineData(PermissionAnswer.Allow)]
    [InlineData(PermissionAnswer.Deny)]
    public async Task AsksBeforeItStartsWithAPlan(PermissionAnswer answer)
    {
        string plan = AcpScript.Update(
            """
            "sessionUpdate":"tool_call","toolCallId":"p","kind":"edit","title":"plan.md","rawInput":{"Content":"Do it.","ArtifactMetadata":{"RequestFeedback":false,"UserFacing":true}}
            """);
        bool isAllowed = answer == PermissionAnswer.Allow;
        string[][] prompts = isAllowed ? [[plan], [AcpScript.Text("Done.", "m1")]] : [[plan]];
        PermissionRequestKind? askedKind = null;
        AcpScriptOutcome outcome = await Talk(MakeTurn(PermissionMode.Plan, (request, _) =>
        {
            askedKind = request.Kind;
            return Task.FromResult(answer);
        }), prompts);
        Assert.Equal(PermissionRequestKind.Plan, askedKind);
        Assert.Equal(new ChatEvent.TextFinished("Do it."), outcome.Events[0]);
        Assert.Equal(isAllowed ? ["plan", "accept-edits"] : ["plan"], ModesIn(outcome));
        Assert.True(outcome.IsFinished);
    }

    /// <summary>
    /// Sometimes the agent starts with the work without waiting for an answer to its plan.
    /// </summary>
    [Fact]
    public async Task AsksWhenTheAgentStartsTooEarly()
    {
        List<PermissionRequestKind> asked = [];
        ChatTurn turn = MakeTurn(PermissionMode.Plan, (request, _) =>
        {
            asked.Add(request.Kind);
            return Task.FromResult(PermissionAnswer.Allow);
        });
        AcpScriptOutcome outcome = await Talk(
            turn, [AcpScript.Text("I will edit a.txt.", "m1"), Question(WriteFile)], [AcpScript.Text("Done.", "m2")]);
        Assert.Equal([PermissionRequestKind.Plan], asked);
        Assert.Equal(["deny"], outcome.Decisions);
        Assert.Equal("accept-edits", ModesIn(outcome)[^1]);
        Assert.Equal(new ChatEvent.TextFinished("Done."), outcome.Events[^1]);
    }

    [Fact]
    public void ExplainsWhyItStopped()
    {
        var builder = new ReplyBuilder();
        var turn = new ChatTurn("x", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: "gone");
        var conversation = new AcpConversation(
            turn, PermissionMode.Manual, new AntigravityRules(), builder, _ => { });
        Assert.Contains("initialize", conversation.MakeFirstLine());
        conversation.Read("""{"id":1,"error":{"code":-32603,"message":"Failed to read session gone"}}""");
        Assert.Equal("Failed to read session gone", builder.Problem);
        Assert.True(conversation.IsFinished);
    }

    [Fact]
    public void ShowsQuestionsItDoesNotKnow()
    {
        var toolCall = new AcpToolCall("t1", Json.ReadObject(
            """{"kind":"fetch","title":"Open page","rawInput":{"Url":"https://example.com"}}""")!);
        PermissionRequest request = AcpConversation.MakeQuestion(toolCall, "1", new AntigravityRules());
        Assert.Equal("Open page?", request.Title);
        Assert.Contains("https://example.com", request.Details);
    }
}

using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public class PermissionTests
{
    public static TheoryData<PermissionMode> AllModes => [.. PermissionModes.All];

    private static PermissionHandler AlwaysAnswer(PermissionAnswer answer) => (_, _) => Task.FromResult(answer);

    private static ChatTurn MakeTurn(PermissionMode mode, bool canEditFiles = true, bool canAsk = true)
    {
        PermissionHandler? askUser = canAsk ? AlwaysAnswer(PermissionAnswer.Allow) : null;
        return new ChatTurn("x", canEditFiles, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            Permissions = new TurnPermissions(mode, askUser)
        };
    }

    /// <summary>Null when there is no such option.</summary>
    private static string? ValueAfter(string name, List<string> arguments)
    {
        int index = arguments.IndexOf(name);
        return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : null;
    }

    // Choosing a mode

    [Theory]
    [MemberData(nameof(AllModes))]
    public void ClaudeCodeGetsTheChosenMode(PermissionMode mode)
    {
        List<string> arguments = ClaudeCodeAgent.ChatArguments(MakeTurn(mode));
        Assert.Equal(mode.RawValue(), ValueAfter("--permission-mode", arguments));
        Assert.Equal("host", ValueAfter("--permission-prompts", arguments));
        // Otherwise the agent could leave the mode that the user chose.
        Assert.Contains(arguments, argument => argument.Contains("EnterPlanMode"));
        Assert.Equal("stream-json", ValueAfter("--input-format", arguments));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void AskOnlyNeverGetsAModeThatEdits(PermissionMode mode)
    {
        ChatTurn turn = MakeTurn(mode, canEditFiles: false);
        List<string> arguments = ClaudeCodeAgent.ChatArguments(turn);
        Assert.Contains(ValueAfter("--permission-mode", arguments), new[] { "manual", "dontAsk" });
        Assert.Contains("Edit,Write,NotebookEdit", arguments);
        Assert.Contains("sandbox_mode=\"read-only\"", CodexAgent.ChatArguments(turn));
    }

    [Fact]
    public void RefusesWhenNobodyCanAnswer()
    {
        List<string> arguments = ClaudeCodeAgent.ChatArguments(MakeTurn(PermissionMode.Manual, canAsk: false));
        Assert.Equal("none", ValueAfter("--permission-prompts", arguments));
        Assert.DoesNotContain("--input-format", arguments);
    }

    [Theory]
    [InlineData(PermissionMode.Plan, "read-only")]
    [InlineData(PermissionMode.Manual, "read-only")]
    [InlineData(PermissionMode.DontAsk, "read-only")]
    [InlineData(PermissionMode.AcceptEdits, "workspace-write")]
    [InlineData(PermissionMode.Auto, "workspace-write")]
    [InlineData(PermissionMode.BypassPermissions, "danger-full-access")]
    public void CodexGetsTheMatchingSandbox(PermissionMode mode, string sandbox)
    {
        Assert.Contains($"sandbox_mode=\"{sandbox}\"", CodexAgent.ChatArguments(MakeTurn(mode)));
    }

    [Fact]
    public void CodexIsToldToPlan()
    {
        Assert.StartsWith("Only write a plan", CodexAgent.MakeMessage(MakeTurn(PermissionMode.Plan)));
        Assert.Equal("x", CodexAgent.MakeMessage(MakeTurn(PermissionMode.AcceptEdits)));
    }

    [Fact]
    public void EveryCombinationHasAModeThatWorks()
    {
        foreach (HarnessKind harness in HarnessKinds.All)
        {
            foreach (SessionMode sessionMode in SessionModes.All)
            {
                foreach (PermissionMode mode in PermissionModes.All)
                {
                    PermissionMode adjusted = mode.Adjusted(harness, sessionMode);
                    Assert.True(adjusted.IsAvailable(harness, sessionMode));
                    // Nobody gets this mode without choosing it.
                    Assert.True(adjusted != PermissionMode.BypassPermissions || mode == adjusted);
                }
            }
        }
        Assert.Equal(PermissionMode.Manual, PermissionMode.Plan.Adjusted(HarnessKind.ClaudeCode, SessionMode.Steps));
        Assert.Equal(PermissionMode.DontAsk, PermissionMode.Manual.Adjusted(HarnessKind.Codex, SessionMode.Edit));
    }

    [Theory]
    [InlineData(PermissionMode.Manual, "manual")]
    [InlineData(PermissionMode.Auto, "auto")]
    [InlineData(PermissionMode.Plan, "manual")]
    public void StepsUseTheModeOnlyWhileWriting(PermissionMode mode, string expected)
    {
        var turn = new AgentTurn("x", "{}", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            Permissions = new TurnPermissions(mode)
        };
        Assert.Equal(expected, ValueAfter("--permission-mode", ClaudeCodeAgent.Arguments(turn)));
        AgentTurn readingTurn = turn with { CanEditFiles = false };
        Assert.Equal("plan", ValueAfter("--permission-mode", ClaudeCodeAgent.Arguments(readingTurn)));
    }

    [Fact]
    public void OpensSessionsWithoutAChosenMode()
    {
        var session = new ChatSession(
            "Old", Guid.NewGuid(), EnvironmentId: null, new AgentChoice(HarnessKind.Codex), SessionMode.Edit);
        Assert.DoesNotContain("permissionMode", SavedCopy.TextOf(session));
        Assert.Null(SavedCopy.Of(session).PermissionMode);
    }

    // Asking

    private static JsonObject Question(string tool, JsonObject input)
    {
        return new JsonObject { ["tool_name"] = tool, ["input"] = input };
    }

    [Theory]
    [InlineData("Bash")]
    [InlineData("PowerShell")]
    public void ShowsTheWholeCommand(string tool)
    {
        string command = "echo " + new string('a', 5_000) + "; ls ..";
        PermissionRequest request = ClaudePermissions.MakeRequest(
            Question(tool, new JsonObject { ["command"] = command, ["description"] = "List" }), "1");
        Assert.Equal(
            new PermissionRequest("1", PermissionRequestKind.Command, "Run this command?", "List", command), request);
    }

    [Theory]
    [InlineData("/x/a.txt")]
    [InlineData(@"C:\x\a.txt")]
    public void ShowsWhatAnEditChanges(string path)
    {
        var input = new JsonObject { ["file_path"] = path, ["old_string"] = "one", ["new_string"] = "two\nthree" };
        PermissionRequest request = ClaudePermissions.MakeRequest(Question("Edit", input), "1");
        Assert.Equal("Edit a.txt?", request.Title);
        Assert.Equal(path, request.Note);
        Assert.Equal("- one\n+ two\n+ three", request.Details);
    }

    [Fact]
    public void ShowsAllValuesOfAnUnknownTool()
    {
        var input = new JsonObject { ["z"] = 1, ["a"] = new JsonObject { ["path"] = "x/<y>" } };
        PermissionRequest request = ClaudePermissions.MakeRequest(Question("Other", input), "1");
        Assert.Equal("Use Other?", request.Title);
        Assert.Equal("{\n  \"a\": {\n    \"path\": \"x/<y>\"\n  },\n  \"z\": 1\n}", request.Details);
    }

    [Fact]
    public void ShowsThePlanInTheConversation()
    {
        const string line =
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t","name":"ExitPlanMode","input":{"plan":"Do it."}}]}}""";
        List<ChatEvent> events = [];
        ClaudeCodeAgent.ReadChat(line, new ReplyBuilder(), events.Add);
        Assert.Equal([new ChatEvent.TextFinished("Do it.")], events);
    }

    /// <summary>
    /// Plays the part of Claude Code: asks a question, prints the answer, and
    /// then waits until its input closes.
    /// </summary>
    private static async Task<JsonObject> Talk(string tool, PermissionHandler askUser, bool canApprovePlans = true)
    {
        var question = new JsonObject
        {
            ["type"] = "control_request",
            ["request_id"] = "q1",
            ["request"] = new JsonObject
            {
                ["subtype"] = "can_use_tool",
                ["tool_name"] = tool,
                ["input"] = new JsonObject { ["command"] = "ls" }
            }
        };
        CommandRequest request = LineScript.Request("hello\n",
            LineScript.ReadLine(),
            LineScript.Print(question.ToLine()),
            LineScript.ReadLine(),
            LineScript.PrintLineThatWasRead(),
            LineScript.Print("""{"type":"result"}"""),
            LineScript.ReadLine(),
            LineScript.Print(
                """{"type":"control_response","response":{"subtype":"error","request_id":"context-usage"}}"""),
            LineScript.WaitUntilInputCloses());
        CommandResult result = await ClaudeCodeAgent.Start(
            request, new TurnPermissions(AskUser: askUser), canApprovePlans, onLine: _ => { });
        Assert.Equal(0, result.ExitCode);
        JsonObject? response = Json.ReadObject(result.Output.Lines()[1]).Object("response");
        Assert.Equal("q1", response.Text("request_id"));
        return response.Object("response")!;
    }

    [Fact]
    public async Task SendsTheUsersAnswer()
    {
        JsonObject allowed = await Talk("Bash", AlwaysAnswer(PermissionAnswer.Allow));
        Assert.Equal("allow", allowed.Text("behavior"));
        Assert.Equal("""{"command":"ls"}""", allowed.Object("updatedInput")!.ToLine());
        Assert.False(allowed.ContainsKey("updatedPermissions"));

        JsonObject denied = await Talk("Bash", AlwaysAnswer(PermissionAnswer.Deny));
        Assert.Equal("deny", denied.Text("behavior"));
    }

    [Fact]
    public async Task AnApprovedPlanMayEditFiles()
    {
        JsonObject answer = await Talk("ExitPlanMode", AlwaysAnswer(PermissionAnswer.Allow));
        JsonObject update = Assert.Single(answer.Objects("updatedPermissions"));
        Assert.Equal("""{"type":"setMode","mode":"acceptEdits","destination":"session"}""", update.ToLine());
    }

    [Fact]
    public async Task StepsDoNotAskAboutTheirPlan()
    {
        bool wasAsked = false;
        Task<PermissionAnswer> AskUser(PermissionRequest request, CancellationToken cancellationToken)
        {
            wasAsked = true;
            return Task.FromResult(PermissionAnswer.Allow);
        }
        JsonObject answer = await Talk("ExitPlanMode", AskUser, canApprovePlans: false);
        Assert.Equal("deny", answer.Text("behavior"));
        Assert.False(wasAsked, "The user should not see this.");
    }

    [Fact]
    public async Task ForgetsAQuestionThatTheAgentTookBack()
    {
        var wasTakenBack = new TaskCompletionSource();
        async Task<PermissionAnswer> AskUser(PermissionRequest request, CancellationToken cancellationToken)
        {
            using (cancellationToken.Register(wasTakenBack.SetResult))
            {
                await wasTakenBack.Task;
            }
            return PermissionAnswer.Allow;
        }

        var input = new LiveInput();
        using var sent = new MemoryStream();
        input.Open(sent, "");
        var permissions = new ClaudePermissions(input, canApprovePlans: true, AskUser);
        permissions.Read(
            """{"type":"control_request","request_id":"q1","request":{"subtype":"can_use_tool","tool_name":"Bash"}}""");
        permissions.Read("""{"type":"control_cancel_request","request_id":"q1"}""");
        await wasTakenBack.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // An answer would be sent right after this moment.
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        Assert.Equal(0, sent.Length);
    }
}

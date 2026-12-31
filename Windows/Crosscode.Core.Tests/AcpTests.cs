using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// An agent that differs from Antigravity in every way that AcpConversation has to handle.
/// The lines are shortened copies of what GitHub Copilot 1.0.49 printed.
/// </summary>
public class AcpTests
{
    private sealed class Rules : IAcpRules
    {
        public string AgentName => "Test agent";
        public HarnessKind? HarnessToSignIn => null;
        public bool HasModesForFewerQuestions => false;
        public string CommandField => "command";
        public string SummaryField => "description";

        public string? ModeId(PermissionMode mode) => mode == PermissionMode.Plan ? "plan" : "agent";
    }

    private const string CanLoad = """{"loadSession":true,"sessionCapabilities":{"list":{}}}""";
    private const string ModelSetting = """{"id":"llm","category":"model"}""";
    private const string ModeSetting = """{"id":"behavior","category":"mode"}""";

    private static AcpScript MakeProgram(string abilities = CanLoad, string settings = ModelSetting + "," + ModeSetting)
    {
        return new AcpScript(abilities, $$"""{"sessionId":"s1","configOptions":[{{settings}}]}""");
    }

    private static ChatTurn MakeTurn(PermissionMode mode = PermissionMode.Manual, PermissionHandler? askUser = null)
    {
        return new ChatTurn("Do it", CanEditFiles: true, Path.GetTempPath(), ModelId: "small", SessionId: null)
        {
            Permissions = new TurnPermissions(mode, askUser)
        };
    }

    private static Task<AcpScriptOutcome> Talk(AcpScript program, ChatTurn turn, params string[][] prompts)
    {
        return program.Talk(turn, turn.Permissions.Mode, new Rules(), prompts);
    }

    private static string StartEditOf(string file)
    {
        string path = AcpScript.Quoted(file);
        return AcpScript.Update(
            $$"""
            "sessionUpdate":"tool_call","toolCallId":"t1","title":"Creating a file","kind":"edit","status":"pending","rawInput":{"path":{{path}}},"locations":[{"path":{{path}}}],"content":[{"type":"diff","path":{{path}},"oldText":"","newText":"hi"}]
            """);
    }

    private static string Question(string toolCall)
    {
        return $$$"""
            {"id":0,"method":"session/request_permission","params":{"sessionId":"s1","toolCall":{{{{toolCall}}}},"options":[{"optionId":"yes","kind":"allow_once"},{"optionId":"no","kind":"reject_once"}]}}
            """;
    }

    private const string RunCommand =
        """
        "toolCallId":"t2","title":"List the files","kind":"execute","status":"pending","rawInput":{"command":"ls"}
        """;
    private const string CreateFile = "\"toolCallId\":\"t1\",\"title\":\"Create file\"";

    // Settings

    [Fact]
    public async Task UsesTheSettingsThatTheAgentOffers()
    {
        ChatTurn turn = MakeTurn() with { Effort = new EffortLevel("high") };
        AcpScriptOutcome outcome = await Talk(MakeProgram(), turn, [[]]);
        var settings = outcome.ParametersOf("session/set_config_option");
        // There is no request for the effort, because this agent has no setting for it.
        Assert.Equal(["llm", "behavior"], settings.Select(setting => setting.Text("configId")));
        Assert.Equal(["small", "agent"], settings.Select(setting => setting.Text("value")));
        Assert.DoesNotContain("session/set_mode", outcome.Methods);
        Assert.Null(outcome.Builder.Problem);
    }

    [Fact]
    public async Task DoesNotUseAnotherModelOrMode()
    {
        AcpScriptOutcome withoutModels = await Talk(MakeProgram(settings: ModeSetting), MakeTurn(), [[]]);
        Assert.Equal("it does not let Crosscode choose the model", withoutModels.Builder.Problem);
        Assert.DoesNotContain("session/prompt", withoutModels.Methods);

        AcpScriptOutcome withoutModes = await Talk(MakeProgram(settings: ModelSetting), MakeTurn(), [[]]);
        Assert.Equal("it does not offer the mode \"Manual\"", withoutModes.Builder.Problem);
        Assert.DoesNotContain("session/prompt", withoutModes.Methods);
    }

    [Fact]
    public async Task DoesNotSendPicturesThatTheAgentCanNotRead()
    {
        using var folder = new TestFolder();
        string picture = Path.Combine(folder.Path, "a.png");
        File.WriteAllText(picture, "x");
        AcpScriptOutcome outcome = await Talk(MakeProgram(), MakeTurn() with { ImagePaths = [picture] }, [[]]);
        Assert.Equal("it can't read pictures", outcome.Builder.Problem);
        Assert.Equal(["initialize"], outcome.Methods);
    }

    // Earlier conversations

    [Fact]
    public async Task LeavesOutTheMessagesThatTheAgentRepeats()
    {
        AcpScript program = MakeProgram() with
        {
            LinesBeforeSession = [AcpScript.Text("Old answer."), StartEditOf("/tmp/old.txt")]
        };
        AcpScriptOutcome outcome = await Talk(program, MakeTurn() with { SessionId = "s1" }, [AcpScript.Text("New.")]);
        Assert.Equal("session/load", outcome.Methods[1]);
        Assert.Equal([new ChatEvent.TextAdded("New."), new ChatEvent.TextFinished("New.")], outcome.Events);
        Assert.Equal("s1", outcome.Builder.SessionId);
    }

    [Fact]
    public async Task KeepsTheIdWhenTheAnswerDoesNotRepeatIt()
    {
        AcpScript program = MakeProgram() with
        {
            Session = $$"""{"configOptions":[{{ModelSetting}},{{ModeSetting}}]}"""
        };
        AcpScriptOutcome outcome = await Talk(program, MakeTurn() with { SessionId = "s1" }, [[]]);
        Assert.Equal("s1", outcome.ParametersOf("session/prompt")[0].Text("sessionId"));
        Assert.Equal("s1", outcome.Builder.SessionId);
    }

    [Fact]
    public async Task SaysWhenItCanNotContinue()
    {
        AcpScriptOutcome outcome = await Talk(MakeProgram(abilities: "{}"), MakeTurn() with { SessionId = "s1" }, [[]]);
        Assert.Equal("it can't continue an earlier conversation", outcome.Builder.Problem);
    }

    // Messages and tools

    [Fact]
    public async Task SeparatesMessagesThatHaveNoId()
    {
        AcpScriptOutcome outcome = await Talk(MakeProgram(), MakeTurn(), [
            StartEditOf("/tmp/a.txt"), AcpScript.Text("Info: "), AcpScript.Text("a.txt"),
            AcpScript.Update("\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"t1\",\"status\":\"completed\""),
            AcpScript.Text("Done.")
        ]);
        Assert.Equal<ChatEvent>([
            new ChatEvent.ToolStarted(new ToolUse("t1", ToolUseKind.Edit, "Wrote a.txt, 1 line")),
            new ChatEvent.TextAdded("Info: "), new ChatEvent.TextAdded("a.txt"),
            new ChatEvent.TextFinished("Info: a.txt"),
            new ChatEvent.ToolFinished("t1", Output: "", Failed: false),
            new ChatEvent.TextAdded("Done."), new ChatEvent.TextFinished("Done.")
        ], outcome.Events);
    }

    [Fact]
    public async Task WaitsForTheDetailsOfATool()
    {
        string failed = AcpScript.Update(
            "\"sessionUpdate\":\"tool_call_update\",\"toolCallId\":\"t2\",\"status\":\"failed\"");
        AcpScriptOutcome outcome = await Talk(MakeProgram(), MakeTurn(), [
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call","toolCallId":"t2","title":"bash","kind":"execute","status":"pending","rawInput":{}
                """),
            AcpScript.Update(
                """
                "sessionUpdate":"tool_call_update","toolCallId":"t2","status":"in_progress","rawInput":{"command":"ls","description":"List files"}
                """),
            failed, failed
        ]);
        Assert.Equal<ChatEvent>([
            new ChatEvent.ToolStarted(new ToolUse("t2", ToolUseKind.Command, "List files", "ls")),
            new ChatEvent.ToolFinished("t2", Output: "", Failed: true)
        ], outcome.Events);
    }

    // Permissions

    [Fact]
    public async Task AddsWhatTheQuestionLeavesOut()
    {
        // The question does not say what the new text is, or even that this is an edit.
        string[] lines = [StartEditOf("/tmp/a.txt"), Question(CreateFile)];
        PermissionRequest? asked = null;
        AcpScriptOutcome outcome = await Talk(MakeProgram(), MakeTurn(PermissionMode.Manual, (request, _) =>
        {
            asked = request;
            return Task.FromResult(PermissionAnswer.Allow);
        }), lines);
        Assert.NotNull(asked);
        Assert.Equal(
            new PermissionRequest(asked.Id, PermissionRequestKind.Edit, "Write a.txt?", "/tmp/a.txt", "hi"), asked);
        Assert.Equal(["yes"], outcome.Decisions);

        AcpScriptOutcome planning = await Talk(MakeProgram(), MakeTurn(PermissionMode.Plan, (request, _) =>
        {
            asked = request;
            return Task.FromResult(PermissionAnswer.Deny);
        }), lines);
        Assert.Equal(PermissionRequestKind.Plan, asked.Kind);
        Assert.Equal(["no"], planning.Decisions);
    }

    [Fact]
    public async Task AnswersWhatTheModeHasDecided()
    {
        using var folder = new TestFolder();
        List<PermissionRequestKind> asked = [];
        PermissionHandler refuse = (request, _) =>
        {
            asked.Add(request.Kind);
            return Task.FromResult(PermissionAnswer.Deny);
        };

        // Accepts the edit without a question, but still asks about the command.
        ChatTurn accepting = MakeTurn(PermissionMode.AcceptEdits, refuse) with { Folder = folder.Path };
        string edit = StartEditOf(Path.Combine(folder.Path, "a.txt"));
        AcpScriptOutcome accepted = await Talk(
            MakeProgram(), accepting, [edit, Question(CreateFile), Question(RunCommand)], []);
        Assert.Equal(["yes", "no"], accepted.Decisions);
        Assert.Equal([PermissionRequestKind.Command], asked);

        asked.Clear();
        ChatTurn bypassing = MakeTurn(PermissionMode.BypassPermissions, refuse);
        AcpScriptOutcome bypassed = await Talk(MakeProgram(), bypassing, [Question(RunCommand)]);
        Assert.Equal(["yes"], bypassed.Decisions);
        Assert.Empty(asked);
    }

    private static bool IsAccepted(string folder, string path, string kind = "edit", string? changedPath = null)
    {
        string fields =
            $$"""
            {"kind":"{{kind}}","locations":[{"path":{{AcpScript.Quoted(path)}}}],"content":[{"type":"diff","path":{{AcpScript.Quoted(changedPath ?? path)}},"newText":"x"}]}
            """;
        return new AcpToolCall("t1", Json.ReadObject(fields)!).IsEditInside(folder);
    }

    [Fact]
    public void OnlyAcceptsOrdinaryEditsInsideTheFolder()
    {
        using var testFolder = new TestFolder();
        using var otherTestFolder = new TestFolder();
        string folder = testFolder.Path;
        string otherFolder = otherTestFolder.Path;
        FolderLinks.Make(Path.Combine(folder, "link"), otherFolder);
        string removedFolder = Path.Combine(otherFolder, "new");
        Directory.CreateDirectory(removedFolder);
        FolderLinks.Make(Path.Combine(folder, "broken"), removedFolder);
        Directory.Delete(removedFolder);

        Assert.True(IsAccepted(folder, folder + "/a.txt"));
        Assert.True(IsAccepted(folder, folder + "/new/folder/a.txt"));

        Assert.False(IsAccepted(folder, folder + "/a.txt", kind: "delete"));
        Assert.False(IsAccepted(folder, folder + "/a.txt", changedPath: otherFolder + "/a.txt"));
        Assert.False(IsAccepted(folder, otherFolder + "/a.txt"));
        Assert.False(IsAccepted(folder, folder + "-other/a.txt"));
        Assert.False(IsAccepted(folder, folder + "/../a.txt"));
        Assert.False(IsAccepted(folder, "a.txt"));
        Assert.False(IsAccepted(folder, folder + "/link/a.txt"));
        Assert.False(IsAccepted(folder, folder + "/broken"));
        Assert.False(IsAccepted(folder, folder + "/.git/hooks/pre-commit"));
        Assert.False(new AcpToolCall("t1", Json.ReadObject("""{"kind":"edit"}""")!).IsEditInside(folder));
    }

    [Fact]
    public void KnowsTheUnusualPathsOfWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has these.");
        using var testFolder = new TestFolder();
        string folder = testFolder.Path;
        Directory.CreateDirectory(Path.Combine(folder, ".git"));

        Assert.True(IsAccepted(folder, folder + @"\a.txt"));
        Assert.True(IsAccepted(folder, folder.ToUpperInvariant() + @"\new\a.txt"));

        Assert.False(IsAccepted(folder, folder + @"\.GIT\config"));
        Assert.False(IsAccepted(folder, folder + @"\.git.\config"));
        Assert.False(IsAccepted(folder, folder + @"\.git::$INDEX_ALLOCATION\config"));
        Assert.False(IsAccepted(folder, folder + @"\a.txt:hidden"));
        Assert.False(IsAccepted(folder, folder + @"\..\a.txt"));
        Assert.False(IsAccepted(folder, @"\a.txt"));
    }
}

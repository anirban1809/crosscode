using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// The lines below are shortened copies of what Claude Code 2.1.358 and Codex 0.144.3 printed.
/// The ones for ACP follow its description, because no agent with ACP could be tried.
/// </summary>
public class ChecklistTests
{
    private static readonly Checklist HalfDone =
        new([new("One", ChecklistItemStatus.Done), new("Two", ChecklistItemStatus.InProgress)]);

    private static ChatTurn MakeTurn(string? sessionId = null, bool shouldKeepChecklist = true)
    {
        return new ChatTurn("/fix it", CanEditFiles: true, Path.GetTempPath(), ModelId: null, sessionId)
        {
            ExtraEnvironment = ValueMap<string, string>.Empty.Setting("A", "1"),
            ShouldKeepChecklist = shouldKeepChecklist
        };
    }

    // Reading

    [Fact]
    public void ClaudeCodeTicksOffItems()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(ClaudeCodeAgent.ReadChat,
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t1","name":"TodoWrite","input":{"todos":[{"content":"One","status":"in_progress","activeForm":"Doing one"},{"content":"Two","status":"pending","activeForm":"Doing two"}]}}]}}""",
            """{"type":"user","parent_tool_use_id":null,"message":{"content":[{"tool_use_id":"t1","type":"tool_result","content":"Todos have been modified successfully."}]}}""",
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t2","name":"Read","input":{"file_path":"/x/a.go"}}]}}""",
            """{"type":"assistant","parent_tool_use_id":"t9","message":{"content":[{"type":"tool_use","id":"t3","name":"TodoWrite","input":{"todos":[{"content":"Of a helper","status":"pending"}]}}]}}""",
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t4","name":"TodoWrite","input":{"todos":[{"content":"One","status":"completed"},{"content":"Two","status":"in_progress"}]}}]}}""");

        // There is one list, in its first place, and the tool itself is not shown as an action.
        Assert.Equal<ChatItemContent>([
            new ChatItemContent.Checklist(HalfDone),
            new ChatItemContent.Tools([new ToolUse("t2", ToolUseKind.Read, "Read a.go")])
        ], items.Select(item => item.Content));
    }

    [Fact]
    public void CodexTicksOffItems()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(CodexAgent.ReadChat,
            """{"type":"item.started","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":false},{"text":"Two","completed":false}]}}""",
            """{"type":"item.updated","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":true},{"text":"Two","completed":false}]}}""",
            """{"type":"item.completed","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":true},{"text":"Two","completed":false}]}}""");
        Assert.Equal(new ChatItemContent.Checklist(HalfDone), Assert.Single(items).Content);
    }

    [Fact]
    public async Task AgentsWithAcpTickOffItems()
    {
        var program = new AcpScript(Abilities: "{}", Session: """{"sessionId":"s1"}""");
        string list = AcpScript.Update(
            """
            "sessionUpdate":"plan","entries":[{"content":"One","priority":"high","status":"completed"},{"content":"Two","priority":"high","status":"in_progress"}]
            """);
        // The list comes in the middle of a message. Both halves have to be there once.
        AcpScriptOutcome outcome = await program.Talk(
            MakeTurn(), PermissionMode.Auto, new GrokRules(),
            [[AcpScript.Text("Before.", message: "m1"), list, AcpScript.Text("After.", message: "m1")]]);

        ValueList<ChatItem> items = ChatReading.ApplyAll([], outcome.Events);
        Assert.Equal<ChatItemContent>([
            new ChatItemContent.Agent("Before."),
            new ChatItemContent.Checklist(HalfDone),
            new ChatItemContent.Agent("After.")
        ], items.Select(item => item.Content));
        string sentMessage = Assert.Single(outcome.ParametersOf("session/prompt")).ToLine();
        Assert.Contains("/fix it", sentMessage);
        Assert.Contains("checklist", sentMessage);
    }

    [Fact]
    public void IgnoresAListWithoutItems()
    {
        Assert.Null(Checklist.Read([]));
        Assert.Null(Checklist.ReadCodex([]));
    }

    // Lists in messages

    [Fact]
    public void ReadsListsFromMessagesOfAgentsWithoutATool()
    {
        var tool = new ToolUse("1", ToolUseKind.Read, "Read a.go");
        const string firstList = "```checklist\n- [>] One\n- [ ] Two\n```";
        ValueList<ChatItem> items = ChatReading.ApplyAll([new ChatItem(new ChatItemContent.User("Do it"))],
        [
            new ChatEvent.TextAdded("I'll start.\n\n```check"),
            new ChatEvent.TextFinished("I'll start.\n\n" + firstList),
            new ChatEvent.ToolStarted(tool),
            new ChatEvent.TextAdded("```checklist\n- [x] One"),
            new ChatEvent.TextFinished("```checklist\n- [X] One\n- [>] Two\n```"),
            new ChatEvent.TextFinished("Going on.")
        ]);
        Assert.Equal<ChatItemContent>([
            new ChatItemContent.User("Do it"),
            new ChatItemContent.Agent("I'll start."),
            new ChatItemContent.Checklist(HalfDone),
            new ChatItemContent.Tools([tool]),
            new ChatItemContent.Agent("Going on.")
        ], items.Select(item => item.Content));
    }

    [Fact]
    public void HidesAListThatIsStillBeingWritten()
    {
        Assert.Equal("Hello.", new ChecklistText("Hello.\n```checklist\n- [x] One\n- [").OtherText);
    }

    /// <summary>The user can ask for a list like this, and then it belongs in the answer.</summary>
    [Fact]
    public void LeavesOrdinaryListsInTheText()
    {
        const string answer = "Before a release:\n- [ ] Run the tests\n\n```\n- [x] Example\n```\n";
        Assert.Equal(answer, new ChecklistText(answer).OtherText);
        Assert.Null(new ChecklistText(answer).Checklist);
    }

    // In the chat

    [Fact]
    public void EachMessageHasItsOwnList()
    {
        ValueList<ChatItem> items =
        [
            new(new ChatItemContent.User("First")),
            new(new ChatItemContent.Checklist(HalfDone)),
            new(new ChatItemContent.User("Second"))
        ];
        Assert.Null(items.LatestChecklist());

        var newList = new Checklist([new ChecklistItem("Three")]);
        items = ChatReading.ApplyAll(items, [new ChatEvent.ChecklistChanged(newList)]);
        Assert.Equal(4, items.Count);
        Assert.Equal(new ChatItemContent.Checklist(HalfDone), items[1].Content);
        Assert.Equal(newList, items.LatestChecklist());
    }

    [Fact]
    public void StoppingLeavesTheCurrentItemOpen()
    {
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Checklist(HalfDone))];
        Checklist checklist = items.CloseOpenWork().LatestChecklist()!;
        Assert.Equal(
            [ChecklistItemStatus.Done, ChecklistItemStatus.Waiting], checklist.Items.Select(item => item.Status));
        Assert.Equal(1, checklist.DoneCount);
    }

    [Fact]
    public void IsSavedAndPassedOnToTheNextAgent()
    {
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Checklist(HalfDone))];
        Assert.Equal(items, SavedCopy.Of(items));
        Assert.Equal("The agent's checklist:\n- [x] One\n- [ ] Two", items.Transcript(maxCharacters: 1_000));
    }

    // Asking for a list

    [Fact]
    public void ClaudeCodeGetsTheToolAndTheRequest()
    {
        List<string> arguments = ClaudeCodeAgent.ChatArguments(MakeTurn());
        Assert.Contains("--append-system-prompt", arguments);
        Assert.Contains("TodoWrite", arguments[^1]);
        var expectedVariables = new Dictionary<string, string>
        {
            ["A"] = "1",
            ["CLAUDE_CODE_ENABLE_TODO_TOOLS"] = "1",
            ["CLAUDE_CODE_ENABLE_TASKS"] = "0",
            ["CLAUDE_CODE_UPFRONT_TOOLS"] = "TodoWrite"
        };
        Assert.Equal(expectedVariables.ToValueMap(), ClaudeCodeAgent.ChatEnvironment(MakeTurn()));

        ChatTurn plainTurn = MakeTurn(shouldKeepChecklist: false);
        Assert.DoesNotContain("--append-system-prompt", ClaudeCodeAgent.ChatArguments(plainTurn));
        Assert.Equal(plainTurn.ExtraEnvironment, ClaudeCodeAgent.ChatEnvironment(plainTurn));
    }

    /// <summary>A skill only starts when its name is at the very start of the message.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("s")]
    public void OtherAgentsGetTheRequestAfterEachMessage(string? sessionId)
    {
        string message = CodexAgent.MakeMessage(MakeTurn(sessionId));
        Assert.StartsWith("/fix it\n\n", message);
        Assert.Contains("todo or plan tool", message);
        // What the agent is asked to write has to be what Crosscode can read.
        Assert.Equal(
            [ChecklistItemStatus.Done, ChecklistItemStatus.InProgress, ChecklistItemStatus.Waiting],
            new ChecklistText(message).Checklist!.Items.Select(item => item.Status));
        Assert.Equal("/fix it", CodexAgent.MakeMessage(MakeTurn(shouldKeepChecklist: false)));
    }
}

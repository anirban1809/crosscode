using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>The lines below are shortened copies of what the real programs printed.</summary>
public class ChatTests
{
    [Fact]
    public void ReadsAClaudeCodeConversation()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(ClaudeCodeAgent.ReadChat,
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"grep x","description":"Search for x"}}]}}""",
            """{"type":"user","parent_tool_use_id":null,"message":{"content":[{"tool_use_id":"t1","type":"tool_result","content":"a.go:1","is_error":false}]}}""",
            """{"type":"assistant","parent_tool_use_id":"t9","message":{"content":[{"type":"text","text":"from a helper"}]}}""",
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t2","name":"Read","input":{"file_path":"/x/a.go"}}]}}""",
            """{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"It is "}}}""",
            """{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"in a.go"}}}""",
            """{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"text","text":"It is in a.go."}]}}""");

        Assert.Equal(2, items.Count);
        Assert.Equal(new ChatItemContent.Tools([
            new ToolUse("t1", ToolUseKind.Command, "Search for x", "grep x\n\na.go:1", ToolUseStatus.Done),
            new ToolUse("t2", ToolUseKind.Read, "Read a.go")
        ]), items[0].Content);
        Assert.Equal(new ChatItemContent.Agent("It is in a.go."), items[1].Content);
    }

    [Fact]
    public void ReadsACodexConversation()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(CodexAgent.ReadChat,
            """{"type":"item.completed","item":{"id":"i0","type":"agent_message","text":"Looking."}}""",
            """{"type":"item.started","item":{"id":"i1","type":"command_execution","command":"/bin/zsh -lc \"go vet\"","status":"in_progress"}}""",
            """{"type":"item.completed","item":{"id":"i1","type":"command_execution","command":"/bin/zsh -lc \"go vet\"","aggregated_output":"bad","exit_code":1,"status":"failed"}}""",
            """{"type":"item.completed","item":{"id":"i2","type":"agent_message","text":"Done."}}""");

        Assert.Equal<ChatItemContent>([
            new ChatItemContent.Agent("Looking."),
            new ChatItemContent.Tools([
                new ToolUse("i1", ToolUseKind.Command, "Ran go vet", "go vet\n\nbad", ToolUseStatus.Failed)
            ]),
            new ChatItemContent.Agent("Done.")
        ], items.Select(item => item.Content));
    }

    [Theory]
    [InlineData("""/bin/bash -lc 'go test'""", "go test")]
    [InlineData("""/bin/zsh -lc ls""", "ls")]
    [InlineData("""powershell.exe -Command "go test" """, "go test")]
    [InlineData("""'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' -NoProfile -Command 'go test'""", "go test")]
    [InlineData("""
        "C:\Program Files\PowerShell\7\pwsh.exe" -Command "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; dir"
        """, "dir")]
    [InlineData("""C:\Windows\System32\cmd.exe /c dir /b""", "dir /b")]
    [InlineData("""cmd /C "dir /b" """, "dir /b")]
    [InlineData("""mytool -Command x""", "mytool -Command x")]
    [InlineData("""copy /c a b""", "copy /c a b")]
    [InlineData("go test", "go test")]
    public void ShowsCommandsWithoutTheirShell(string command, string expected)
    {
        Assert.Equal(expected, CodexAgent.WithoutShell(command.Trim()));
    }

    [Fact]
    public void ShowsOnlyTheNameOfAFileOnWindows()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(CodexAgent.ReadChat,
            """{"type":"item.started","item":{"id":"i1","type":"file_change","changes":[{"path":"C:\\code\\shop\\a.go"},{"path":"src/b.go"}]}}""");
        Assert.Equal(
            new ChatItemContent.Tools([new ToolUse("i1", ToolUseKind.Edit, "Edited a.go and b.go")]), items[0].Content);
    }

    [Fact]
    public void SaysWhatClaudeCodeEdited()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(ClaudeCodeAgent.ReadChat,
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Edit","input":{"file_path":"/x/main.js","old_string":"start()","new_string":"function stop() {\n}\nstart()"}}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t2","name":"Write","input":{"file_path":"/x/main.js","content":"a\nb\n"}}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t3","name":"NotebookEdit","input":{"notebook_path":"/x/a.ipynb","new_source":"a","edit_mode":"insert"}}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t4","name":"Bash","input":{"command":"cat a.js"}}]}}""");
        Assert.Equal(
            ["Added stop to main.js", "Wrote main.js, 2 lines", "Added a cell to a.ipynb", "Read a.js"], TitlesIn(items));
    }

    /// <summary>Codex only names the file, so the text before and after comes from the file itself.</summary>
    [Fact]
    public void SaysWhatCodexEdited()
    {
        string name = $"{Guid.NewGuid()}.js";
        string file = Path.Combine(Path.GetTempPath(), name);
        var item = new JsonObject
        {
            ["id"] = "i1",
            ["type"] = "file_change",
            ["changes"] = new JsonArray(new JsonObject { ["path"] = file, ["kind"] = "update" })
        };
        var started = new JsonObject { ["type"] = "item.started", ["item"] = item.DeepClone() };
        var completed = new JsonObject { ["type"] = "item.completed", ["item"] = item };
        var builder = new ReplyBuilder();
        List<ChatEvent> events = [];
        try
        {
            File.WriteAllText(file, "const limit = 20\n");
            CodexAgent.ReadChat(started.ToJsonString(), builder, events.Add);
            File.WriteAllText(file, "const limit = 50\n");
            CodexAgent.ReadChat(completed.ToJsonString(), builder, events.Add);
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Equal<ChatEvent>([
            new ChatEvent.ToolStarted(new ToolUse("i1", ToolUseKind.Edit, $"Edited {name}")),
            new ChatEvent.ToolFinished("i1", Output: "", Failed: false, $"Changed {name}: const limit = 50")
        ], events);
    }

    [Fact]
    public void SaysWhichFilesCodexCreated()
    {
        ValueList<ChatItem> items = ChatReading.ReadAll(CodexAgent.ReadChat,
            """{"type":"item.started","item":{"id":"i1","type":"file_change","changes":[{"path":"/x/a.go","kind":"add"},{"path":"/x/b.go","kind":"add"}]}}""",
            """{"type":"item.started","item":{"id":"i2","type":"file_change","changes":[{"path":"/x/a.go","kind":"delete"},{"path":"/x/b.go","kind":"add"}]}}""");
        Assert.Equal(["Created a.go and b.go", "Edited a.go and b.go"], TitlesIn(items));
    }

    private static List<string> TitlesIn(ValueList<ChatItem> items)
    {
        List<string> titles = [];
        foreach (ChatItem item in items)
        {
            if (item.Content is ChatItemContent.Tools tools)
            {
                titles.AddRange(tools.Uses.Select(use => use.Title));
            }
        }
        return titles;
    }

    [Fact]
    public void AskOnlyCannotEdit()
    {
        var turn = new ChatTurn("x", CanEditFiles: false, Path.GetTempPath(), ModelId: "m", SessionId: "s");
        List<string> claude = ClaudeCodeAgent.ChatArguments(turn);
        Assert.Contains("Edit,Write,NotebookEdit", claude);
        Assert.DoesNotContain("acceptEdits", claude);
        Assert.Contains("sandbox_mode=\"read-only\"", CodexAgent.ChatArguments(turn));
    }

    [Fact]
    public void KeepsOnlyTheLatestOfSeveralSwitches()
    {
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Agent("Hello"))];
        items = items.AddSwitch(HarnessKind.Codex);
        items = items.AddSwitch(HarnessKind.ClaudeCode);
        items = items.AddSwitch(HarnessKind.Antigravity);
        Assert.Equal<ChatItemContent>([
            new ChatItemContent.Agent("Hello"),
            new ChatItemContent.Notice("Switched to Antigravity. It gets a copy of this conversation.")
        ], items.Select(item => item.Content));
    }

    [Fact]
    public void KeepsSwitchesWithMessagesInBetween()
    {
        ValueList<ChatItem> items = ValueList<ChatItem>.Empty.AddSwitch(HarnessKind.Codex);
        items = items.Adding(new ChatItem(new ChatItemContent.User("Hi")));
        items = items.AddSwitch(HarnessKind.ClaudeCode);
        Assert.Equal(3, items.Count);
    }

    [Fact]
    public void RemovesRepeatedSwitchesFromSavedChats()
    {
        var codex = new ChatItem(
            new ChatItemContent.Notice("Switched to Codex. It gets a copy of this conversation."));
        var claude = new ChatItem(
            new ChatItemContent.Notice("Switched to Claude Code. It gets a copy of this conversation."));
        var stopped = new ChatItem(new ChatItemContent.Notice("You stopped this."));
        ValueList<ChatItem> items = [stopped, codex, claude, codex, claude, stopped];
        Assert.Equal([stopped, claude, stopped], items.RemoveRepeatedSwitches());
    }

    [Fact]
    public void FindsHowMuchEachEditChanged()
    {
        ToolUse Edit(string id, string title, ToolUseStatus status = ToolUseStatus.Done)
        {
            return new ToolUse(id, ToolUseKind.Edit, title, Status: status);
        }
        var client = new ChangedFile("carrier/client.go", 18, 1);
        var config = new ChangedFile("config.go", 2, 0);
        var earlier = new ChatItem(new ChatItemContent.Tools([Edit("0", "Edited client.go")]));
        var tools = new ChatItem(new ChatItemContent.Tools(
        [
            Edit("1", "Edited client.go"), Edit("2", "Changed Track in client.go: wait := 1"),
            Edit("3", "Edited client.go and config.go"), Edit("4", "Edited config.go", ToolUseStatus.Failed)
        ]));
        var later = new ChatItem(new ChatItemContent.Tools([Edit("5", "Edited config.go")]));
        ValueList<ChatItem> items =
        [
            new(new ChatItemContent.User("First")), earlier, new(new ChatItemContent.User("Second")), tools,
            new(new ChatItemContent.Agent("Done.")), later, new(new ChatItemContent.Changes([client, config]))
        ];
        // The two lists of tools belong to the same changes, so both give the same answer.
        foreach (Guid id in new[] { tools.Id, later.Id })
        {
            ValueMap<string, ChangedFile> files = items.ChangedFilesByToolsNear(id);
            Assert.Equal(2, files.Count);
            Assert.Equal(client, files["2"]);
            Assert.Equal(config, files["5"]);
        }
        // Nothing says how much this one changed.
        Assert.Empty(items.ChangedFilesByToolsNear(earlier.Id));
    }

    [Fact]
    public void ClosesToolsWhenStopped()
    {
        var tool = new ToolUse("1", ToolUseKind.Read, "a");
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Tools([tool]))];
        Assert.Equal(
            new ChatItemContent.Tools([tool with { Status = ToolUseStatus.Failed }]),
            items.CloseOpenWork()[0].Content);
    }

    [Fact]
    public void SaysOnlyOnceThatTheUserHasToSignIn()
    {
        var error = new SignInNeededError(HarnessKind.ClaudeCode, "Claude Code stopped: Please run claude auth login");
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Agent("Please run claude auth login"))];
        items = items.AddSignInNeeded(error, out Guid newItemId);
        Assert.Equal(newItemId, Assert.Single(items).Id);
        Assert.True(items[0].IsProblem);
    }

    [Fact]
    public void FindsWhereTheUserStartsToSpeak()
    {
        var quote = new ChatItem(new ChatItemContent.Quote(new QuotedText("Some text")));
        var first = new ChatItem(new ChatItemContent.User("First"));
        var second = new ChatItem(new ChatItemContent.User("Second"));
        var third = new ChatItem(new ChatItemContent.User("Third"));
        ValueList<ChatItem> items = [quote, first, second, new ChatItem(new ChatItemContent.Agent("Done.")), third];
        HashSet<Guid> expected = [quote.Id, second.Id, third.Id];
        Assert.True(expected.SetEquals(items.StartsOfTurns()));
    }

    [Fact]
    public void FindsTheReplyOfEachAnswer()
    {
        var start = new ChatItem(new ChatItemContent.Agent("I'll look."));
        var reply = new ChatItem(new ChatItemContent.Agent("Done."));
        var changes = new ChatItem(new ChatItemContent.Changes([]));
        var later = new ChatItem(new ChatItemContent.Agent("Yes."));
        ValueList<ChatItem> items =
        [
            new(new ChatItemContent.User("First")), start,
            new(new ChatItemContent.Tools([new ToolUse("1", ToolUseKind.Read, "Read a.go")])), reply, changes,
            new(new ChatItemContent.Notice("Changes committed.")), later, new(new ChatItemContent.User("Second")),
            new(new ChatItemContent.Tools([new ToolUse("2", ToolUseKind.Read, "Read a.go")]))
        ];
        ValueMap<Guid, Guid> replies = items.RepliesByEndOfAnswer();
        Assert.Equal(2, replies.Count);
        Assert.Equal(reply.Id, replies[changes.Id]);
        Assert.Equal(later.Id, replies[later.Id]);
    }

    [Fact]
    public void SavesEveryKindOfEntry()
    {
        ValueList<ChatItem> items =
        [
            new(new ChatItemContent.User("Hi")),
            new(new ChatItemContent.OpenFile("src/a.go")),
            new(new ChatItemContent.Quote(new QuotedText("Some text", "Another session"))),
            new(new ChatItemContent.Agent("Hello")),
            new(new ChatItemContent.Tools([new ToolUse("1", ToolUseKind.Search, "Searched")])),
            new(new ChatItemContent.Plan(Guid.NewGuid())),
            new(new ChatItemContent.Changes([new ChangedFile("src/a.go", 1, 2)])),
            new(new ChatItemContent.Check(new CheckResult("go test", true, "ok", 1.5))),
            new(new ChatItemContent.Notice("Saved")),
            new(new ChatItemContent.Problem("It stopped")),
            new(new ChatItemContent.SignInNeeded(HarnessKind.Codex, "Sign in"))
        ];
        Assert.Equal(items, SavedCopy.Of(items));
    }
}

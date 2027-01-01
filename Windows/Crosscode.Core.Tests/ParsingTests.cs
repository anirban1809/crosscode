using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Crosscode.Core.Tests;

public class ParsingTests
{
    [Fact]
    public void ReadsAddedRemovedAndNewFiles()
    {
        string text = string.Join("\n",
            "diff --git a/a.go b/a.go",
            "index 111..222 100644",
            "--- a/a.go",
            "+++ b/a.go",
            "@@ -48,3 +48,4 @@ func Track() {",
            " same",
            "--- looks like a header",
            "+one",
            "+++ also looks like a header",
            " end",
            "@@ -80 +81 @@",
            "-old",
            "+new",
            "\\ No newline at end of file",
            "diff --git a/logo.png b/logo.png",
            "new file mode 100644",
            "Binary files /dev/null and b/logo.png differ",
            "");
        ValueList<FileDiff> files = DiffParser.Parse(text);
        Assert.Equal(["a.go", "logo.png"], files.Select(file => file.Path));
        Assert.Equal(3, files[0].AddedCount);
        Assert.Equal(2, files[0].RemovedCount);
        Assert.Equal([48, 49, 49, 50, 51], files[0].Hunks[0].Lines.Select(line => line.Number));
        Assert.Equal(81, files[0].Hunks[1].NewStart);
        Assert.True(files[1].IsBinary);
    }

    [Fact]
    public void ReadsFilesWithWindowsLineEndings()
    {
        const string text = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-old\r\n+new\r\n";
        FileDiff file = Assert.Single(DiffParser.Parse(text));
        Assert.Equal(["old", "new"], file.Hunks[0].Lines.Select(line => line.Text));
    }

    [Fact]
    public void CountsTheLinesBetweenHunks()
    {
        var first = new Hunk("a#0", NewStart: 8, NewCount: 7, Lines: []);
        var second = new Hunk("a#1", NewStart: 35, NewCount: 15, Lines: []);
        Assert.Equal(20, second.UnchangedLineCountAfter(first));
        // These two only remove lines, so git gives the numbers of the lines before them.
        var removal = new Hunk("a#2", NewStart: 60, NewCount: 0, Lines: []);
        var next = new Hunk("a#3", NewStart: 61, NewCount: 2, Lines: []);
        Assert.Equal(11, removal.UnchangedLineCountAfter(second));
        Assert.Equal(0, next.UnchangedLineCountAfter(removal));
    }

    [Fact]
    public void PutsNotesBesideTheNearestHunk()
    {
        var first = new Hunk("a#0", NewStart: 1, NewCount: 5, Lines: []);
        var second = new Hunk("a#1", NewStart: 40, NewCount: 5, Lines: []);
        var file = new FileDiff("src/a.go", [first, second], IsBinary: false);
        var step = new Step("", "")
        {
            Explanations = [new Explanation("/tmp/work/src/a.go", 47, "x", Why: "", NotChosen: "")]
        };
        ValueMap<string, HunkNotes> notes = NoteMatcher.Match(step, [file]);
        Assert.Empty(notes["a#0"].Explanations);
        Assert.Single(notes["a#1"].Explanations);
    }

    // The lines below are shortened copies of what the real programs printed.

    [Fact]
    public void ReadsClaudeCodeOutput()
    {
        var builder = new ReplyBuilder();
        List<string> activity = [];
        string[] lines =
        [
            """{"type":"system","subtype":"init","session_id":"s1"}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Write","input":{"file_path":"/x/carrier/errors.go"}}]}}""",
            """{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.62,"resetsAt":1798584600},"seven_day":{"utilization":0.06}}}}""",
            """{"type":"result","is_error":false,"session_id":"s1","structured_output":{"summary":"done"}}"""
        ];
        foreach (string line in lines)
        {
            ClaudeCodeAgent.Read(line, builder, activity.Add);
        }
        AgentReply reply = builder.MakeReply("Claude Code", new CommandResult(0, "", ""));
        Assert.Equal(["Write errors.go"], activity);
        Assert.Equal("s1", reply.SessionId);
        Assert.Equal(["5 hours", "Weekly"], reply.Limits.Select(limit => limit.Name));
        Assert.Equal([62, 6], reply.Limits.Select(limit => limit.UsedPercent));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_798_584_600), reply.Limits[0].ResetsAt);
        Assert.Equal("""{"summary":"done"}""", Encoding.UTF8.GetString(reply.Answer));
    }

    [Fact]
    public void RefusesAnAnswerWithAMissingPart()
    {
        PromptsStepAnswer answer = SavedCopy.Read<PromptsStepAnswer>(TestAnswers.ExplainedStep);
        Assert.Equal("It was wrong.", Assert.Single(answer.Explanations).Why);
        string incompleteAnswer = TestAnswers.ExplainedStep.Replace("\"why\":\"It was wrong.\",", "");
        Assert.Throws<JsonException>(() => SavedCopy.Read<PromptsStepAnswer>(incompleteAnswer));
        Assert.Throws<JsonException>(() => SavedCopy.Read<PromptsStepAnswer>("""{"summary":"Done."}"""));
    }

    [Fact]
    public void ReadsCodexOutputAndUsesTheLastMessage()
    {
        var builder = new ReplyBuilder();
        string[] lines =
        [
            """{"type":"thread.started","thread_id":"t1"}""",
            """{"type":"item.completed","item":{"type":"agent_message","text":"{\"summary\":\"looking\"}"}}""",
            """{"type":"item.completed","item":{"type":"agent_message","text":"{\"summary\":\"done\"}"}}"""
        ];
        foreach (string line in lines)
        {
            CodexAgent.Read(line, builder, _ => { });
        }
        AgentReply reply = builder.MakeReply("Codex", new CommandResult(0, "", ""));
        Assert.Equal("t1", reply.SessionId);
        Assert.Contains("done", Encoding.UTF8.GetString(reply.Answer));
    }

    [Fact]
    public void ShowsThePlainReasonWhenCodexFails()
    {
        var builder = new ReplyBuilder();
        const string line =
            """{"type":"turn.failed","error":{"message":"{\"error\":{\"message\":\"The model is not supported.\"}}"}}""";
        CodexAgent.Read(line, builder, _ => { });
        Assert.Equal("The model is not supported.", builder.Problem);
    }

    [Fact]
    public void ReadsModelLists()
    {
        const string claude =
            """{"type":"control_response","response":{"response":{"models":[{"value":"default","displayName":"Default","description":"d"},{"value":"claude-opus-5","displayName":"Opus 5","overflow":true}]}}}""";
        ValueList<AgentModel> claudeModels = HarnessChecker.ReadClaudeModels(claude);
        Assert.Equal(["default", "claude-opus-5"], claudeModels.Select(model => model.Id));
        Assert.True(claudeModels[0].IsDefault);
        Assert.True(claudeModels[1].IsOlder);

        const string codex =
            """{"id":2,"result":{"data":[{"id":"gpt-5.6-luna","displayName":"Luna","isDefault":true},{"id":"secret","hidden":true}]}}""";
        Assert.Equal(["gpt-5.6-luna"], HarnessChecker.ReadCodexModels(codex).Select(model => model.Id));
        ValueList<UsageLimit> freePlan = UsageLimit.ReadCodex(
            """{"id":3,"result":{"rateLimits":{"primary":{"usedPercent":3,"windowDurationMins":43200},"secondary":null}}}""");
        Assert.Equal([new UsageLimit(43_200, 3)], freePlan);
        Assert.Equal("30 days", freePlan[0].Name);
        ValueList<UsageLimit> paidPlan = UsageLimit.ReadCodex(
            """{"id":3,"result":{"rateLimits":{"primary":{"usedPercent":28,"windowDurationMins":300},"secondary":{"usedPercent":9,"windowDurationMins":10080}}}}""");
        Assert.Equal(["5 hours", "Weekly"], paidPlan.Select(limit => limit.Name));
    }
}

public class CommandRunnerTests
{
    [Fact]
    public async Task SurvivesAProgramThatIgnoresItsInput()
    {
        CommandRequest request = CommandShell.Request(TestCommands.Succeed, Path.GetTempPath()) with
        {
            Input = new string('x', 500_000)
        };
        CommandResult result = await CommandRunner.Run(request);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task ReadsLongOutput()
    {
        const int length = 3_000_000;
        string folder = Path.GetTempPath();
        CommandRequest request = OperatingSystem.IsWindows()
            ? CommandShell.PowerShellRequest($"[Console]::Out.Write('a' * {length})", folder)
            : CommandShell.Request($"head -c {length} /dev/zero | tr '\\0' 'a'", folder);
        CommandResult result = await CommandRunner.Run(request);
        Assert.Equal(length, result.Output.Length);
    }

    /// <summary>
    /// .NET shares a few threads between all work. A program that says nothing must not keep one of them,
    /// or everything else in the app has to wait.
    /// </summary>
    [Fact]
    public async Task WaitsForOutputOnAThreadOfItsOwn()
    {
        using var output = new ThreadWatchingStream();
        string text = "";
        await ProgramOutput.Read(output, data => text += Encoding.UTF8.GetString(data));
        Assert.Equal("hello", text);
        Assert.False(output.WasReadOnASharedThread);
    }

    private sealed class ThreadWatchingStream() : MemoryStream("hello"u8.ToArray())
    {
        public bool WasReadOnASharedThread { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            if (Thread.CurrentThread.IsThreadPoolThread)
            {
                WasReadOnASharedThread = true;
            }
            return base.Read(buffer);
        }
    }

    [Fact]
    public async Task StopsWhenCancelled()
    {
        var watch = Stopwatch.StartNew();
        // Windows has no command that only waits, but this one takes a second for each try.
        string slowCommand = OperatingSystem.IsWindows() ? "ping -n 31 127.0.0.1" : "sleep 30";
        using var stopper = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        CommandRequest request = CommandShell.Request(slowCommand, Path.GetTempPath());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CommandRunner.Run(request, cancellationToken: stopper.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExplainsWhenAProgramCannotStart()
    {
        var request = new CommandRequest("/no/such/program", [], Path.GetTempPath());
        await Assert.ThrowsAsync<CrosscodeError>(() => CommandRunner.Run(request));
    }
}

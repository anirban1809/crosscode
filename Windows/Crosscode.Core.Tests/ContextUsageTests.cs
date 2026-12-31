using Xunit;

namespace Crosscode.Core.Tests;

public class ContextUsageTests
{
    /// <summary>What Claude Code 2.1.358 answers, with fewer details.</summary>
    private const string ClaudeAnswer =
        """{"type":"control_response","response":{"subtype":"success","request_id":"context-usage","response":{"categories":[{"id":"system_prompt","name":"System prompt","tokens":4000,"kind":"used"},{"id":"messages","name":"Messages","tokens":36000,"kind":"used"},{"id":"system_tools_deferred","name":"System tools (deferred)","tokens":24788,"isDeferred":true,"kind":"deferred"},{"id":"autocompact_buffer","name":"Autocompact buffer","tokens":33000,"kind":"buffer"},{"id":"free_space","name":"Free space","tokens":127000,"kind":"free"}],"totalTokens":40000,"maxTokens":200000,"autoCompactThreshold":167000,"isAutoCompactEnabled":true}}}""";

    [Fact]
    public void ReadsClaudeCode()
    {
        var builder = new ReplyBuilder();
        ClaudeCodeAgent.ReadChat(ClaudeAnswer, builder, _ => { });
        ContextUsage usage = builder.ContextUsage!;
        Assert.Equal(20, usage.UsedPercent);
        Assert.Equal(127_000, usage.FreeTokens);
        Assert.Equal(167_000, usage.CompactsAtTokens);
        Assert.Equal(["system_prompt", "messages"], usage.PartsOf(ContextUsagePartKind.Used).Select(part => part.Id));
        Assert.Equal([24_788], usage.PartsOf(ContextUsagePartKind.Deferred).Select(part => part.Tokens));
        Assert.Equal(usage, SavedCopy.Of(usage));

        string otherAnswer = ClaudeAnswer.Replace("context-usage", "models");
        Assert.Null(ContextUsage.ReadClaudeCode(Json.ReadObject(otherAnswer)!));
    }

    /// <summary>Plays the part of Claude Code, which stays open until its input closes.</summary>
    private static async Task<ContextUsage?> Finish(params string[] stepsAfterResult)
    {
        CommandRequest request = LineScript.Request("hello\n", [
            LineScript.ReadLine(),
            LineScript.Print("""{"type":"result","session_id":"s"}"""),
            .. stepsAfterResult,
            LineScript.WaitUntilInputCloses()
        ]);
        var permissions = new TurnPermissions(AskUser: (_, _) => Task.FromResult(PermissionAnswer.Deny));
        var builder = new ReplyBuilder();
        CommandResult result = await ClaudeCodeAgent.Start(
            request, permissions, canApprovePlans: true, line => ClaudeCodeAgent.ReadChat(line, builder, _ => { }));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("s", builder.SessionId);
        return builder.ContextUsage;
    }

    [Fact]
    public async Task AsksClaudeCodeWhenItIsDone()
    {
        ContextUsage? usage = await Finish(
            LineScript.ReadLine(), LineScript.PrintWhenAsked("get_context_usage", ClaudeAnswer));
        Assert.Equal(40_000, usage?.UsedTokens);
    }

    [Fact]
    public async Task DoesNotWaitForeverForAnOldVersion()
    {
        Assert.Null(await Finish());
    }

    [Fact]
    public void ReadsTheLastCountOfCodex()
    {
        using var home = new TestFolder();
        string folder = Path.Combine(home.Path, "sessions", "2026", "12", "30");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "rollout-2026-12-30T10-00-00-abc.jsonl");
        File.WriteAllLines(file, [
            """{"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"total_tokens":100},"total_token_usage":{"total_tokens":100},"model_context_window":258400}}}""",
            """{"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"total_tokens":25840},"total_token_usage":{"total_tokens":25940},"model_context_window":258400}}}""",
            """{"type":"event_msg","payload":{"type":"token_count","info":null}}"""
        ]);

        var environment = new Dictionary<string, string> { ["CODEX_HOME"] = home.Path };
        // Codex can still have the file open.
        using var openFile = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        ContextUsage? usage = ContextUsage.ReadCodex("abc", environment);
        Assert.Equal(new ContextUsage(25_840, 258_400), usage);
        Assert.Equal(10, usage?.UsedPercent);
        Assert.Null(ContextUsage.ReadCodex("other", environment));
    }

    [Theory]
    [InlineData(850, "850")]
    [InlineData(5_800, "5.8K")]
    [InlineData(33_000, "33K")]
    [InlineData(172_640, "172.6K")]
    [InlineData(999_960, "1M")]
    [InlineData(1_260_000, "1.3M")]
    public void ShortensNumbers(int tokens, string expected)
    {
        Assert.Equal(expected, ContextUsage.ShortNumber(tokens));
    }
}

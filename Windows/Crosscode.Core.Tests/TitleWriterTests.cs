using Xunit;

namespace Crosscode.Core.Tests;

public class TitleWriterTests
{
    private readonly AgentChoice haiku = new(HarnessKind.ClaudeCode, "haiku");

    [Fact]
    public async Task AsksTheSmallModelWithoutTheProject()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply("""{"title":"Fix Safari login loop"}"""));
        var writer = new TitleWriter(_ => agent);
        (string title, _) = await writer.WriteTitle(
            "why does login loop?", "The user has login.ts open.", haiku,
            ValueMap<string, string>.Empty.Setting("KEY", "value"));

        Assert.Equal("Fix Safari login loop", title);
        AgentTurn turn = agent.Turns[0];
        Assert.Equal("haiku", turn.ModelId);
        Assert.True(turn.IsQuickQuestion);
        Assert.False(turn.CanEditFiles);
        Assert.Equal(Path.GetTempPath(), turn.Folder);
        Assert.Equal(ValueMap<string, string>.Empty.Setting("KEY", "value"), turn.ExtraEnvironment);
        Assert.Contains("why does login loop?", turn.Prompt);
        Assert.Contains("login.ts", turn.Prompt);
    }

    [Fact]
    public async Task SendsOnlyTheStartOfALongMessage()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply("""{"title":"Read the log"}"""));
        var writer = new TitleWriter(_ => agent);
        string longMessage = "Read this log. " + new string('x', 100_000);
        await writer.WriteTitle(longMessage, "", haiku, ValueMap<string, string>.Empty);
        AgentTurn turn = agent.Turns[0];
        Assert.True(turn.Prompt.Length < 4_000);
        Assert.DoesNotContain("<context>", turn.Prompt);
    }

    [Theory]
    [InlineData("""{"title":" \"\" "}""")]
    [InlineData("""{"name":"Hi"}""")]
    [InlineData("""{"title":null}""")]
    [InlineData("Hi")]
    public async Task RefusesAnEmptyTitle(string answer)
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply(answer));
        var writer = new TitleWriter(_ => agent);
        await Assert.ThrowsAsync<CrosscodeError>(
            () => writer.WriteTitle("Hi", "", haiku, ValueMap<string, string>.Empty));
    }

    [Fact]
    public void CleansTitles()
    {
        Assert.Equal("Fix the login page", TitleWriter.Clean("\"Fix the login page.\"\n"));
        Assert.Equal("Fix login", TitleWriter.Clean("Fix login\nHere is why"));
        Assert.Equal("Fix login", TitleWriter.Clean("Fix login.\r\nHere is why"));
        Assert.Equal("one two", TitleWriter.CutAtWord("one two three", 9));
        Assert.Equal("one two", TitleWriter.CutAtWord("one two", 9));
    }

    [Fact]
    public void PicksTheNewestSmallModel()
    {
        AgentModel oldHaiku = MakeModel("claude-haiku-4-5", isOlder: true);
        AgentModel opus = MakeModel("opus", isOlder: false);
        AgentModel newHaiku = MakeModel("haiku", isOlder: false);
        AgentModel luna = MakeModel("gpt-5.6-luna", isOlder: false);

        Assert.Equal(newHaiku, SmallModelOf(HarnessKind.ClaudeCode, [oldHaiku, opus, newHaiku]));
        Assert.Equal(oldHaiku, SmallModelOf(HarnessKind.ClaudeCode, [oldHaiku, opus]));
        Assert.Null(SmallModelOf(HarnessKind.ClaudeCode, [opus]));
        Assert.Equal(luna, SmallModelOf(HarnessKind.Codex, [luna]));
    }

    [Fact]
    public void QuickQuestionsUseNoToolsAndAreNotSaved()
    {
        var turn = new AgentTurn(
            "", "{}", CanEditFiles: false, Path.GetTempPath(), "small", SessionId: null);
        const string schemaFile = "s.json";
        Assert.DoesNotContain("--no-session-persistence", ClaudeCodeAgent.Arguments(turn));
        Assert.DoesNotContain("--ephemeral", CodexAgent.Arguments(turn, schemaFile));

        turn = turn with { IsQuickQuestion = true };
        var claudeArguments = ClaudeCodeAgent.Arguments(turn);
        Assert.Contains("--no-session-persistence", claudeArguments);
        Assert.Contains("--tools", claudeArguments);
        var codexArguments = CodexAgent.Arguments(turn, schemaFile);
        Assert.Contains("--ephemeral", codexArguments);
        // Codex reads the message from standard input only when "-" comes last.
        Assert.Equal("-", codexArguments.Last());
    }

    private static AgentModel? SmallModelOf(HarnessKind kind, ValueList<AgentModel> models)
    {
        return new HarnessInfo(kind, new HarnessInfoStatus.Ready()) { Models = models }.SmallModel;
    }

    private static AgentModel MakeModel(string id, bool isOlder)
    {
        return new AgentModel(id, id, id, "", IsDefault: false, isOlder);
    }
}

using Xunit;

namespace Crosscode.Core.Tests;

public class SuggestionWriterTests
{
    private static readonly ValueMap<string, string> NoVariables = ValueMap<string, string>.Empty;
    private readonly AgentChoice haiku = new(HarnessKind.ClaudeCode, "haiku");

    [Fact]
    public async Task AsksTheSmallModelAboutTheConversation()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply("""{"suggestions":["Add a test for the retry"]}"""));
        var writer = new SuggestionWriter(_ => agent);
        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.User("Why does it retry?")),
            new ChatItem(new ChatItemContent.Agent("Because carriers time out."))
        ];
        (ValueList<string> suggestions, _) = await writer.WriteSuggestions(
            items, haiku, NoVariables.Setting("KEY", "value"));

        Assert.Equal(["Add a test for the retry"], suggestions);
        AgentTurn turn = agent.Turns[0];
        Assert.Equal("haiku", turn.ModelId);
        Assert.True(turn.IsQuickQuestion);
        Assert.False(turn.CanEditFiles);
        Assert.Equal(Path.GetTempPath(), turn.Folder);
        Assert.Equal(NoVariables.Setting("KEY", "value"), turn.ExtraEnvironment);
        Assert.Contains("Because carriers time out.", turn.Prompt);
    }

    [Fact]
    public async Task MentionsACheckThatFailed()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply("""{"suggestions":[]}"""));
        var writer = new SuggestionWriter(_ => agent);
        var check = new CheckResult("go test ./...", Passed: false, "FAIL", Seconds: 1);
        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.Agent("I changed the client.")),
            new ChatItem(new ChatItemContent.Check(check))
        ];
        (ValueList<string> suggestions, _) = await writer.WriteSuggestions(items, haiku, NoVariables);

        Assert.Empty(suggestions);
        Assert.Contains("\"go test ./...\" failed", agent.Turns[0].Prompt);
    }

    [Fact]
    public async Task SendsOnlyTheEndOfALongConversation()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply("""{"suggestions":[]}"""));
        var writer = new SuggestionWriter(_ => agent);
        string longText = new string('x', 100_000) + " The end.";
        await writer.WriteSuggestions([new ChatItem(new ChatItemContent.Agent(longText))], haiku, NoVariables);
        AgentTurn turn = agent.Turns[0];
        Assert.True(turn.Prompt.Length < 8_000);
        Assert.Contains("The end.", turn.Prompt);
    }

    [Fact]
    public void CleansSuggestions()
    {
        string tooLong = string.Concat(Enumerable.Repeat("word ", 50));
        string[] answers = ["\"Add a test.\"", " ", "Add a test", tooLong, "Two", "Three", "Four"];
        Assert.Equal(["Add a test", "Two", "Three"], SuggestionWriter.Clean(answers));
    }
}

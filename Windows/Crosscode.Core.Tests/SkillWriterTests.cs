using Xunit;

namespace Crosscode.Core.Tests;

public class SkillWriterTests
{
    private const string GoodAnswer =
        """{"name":"Release Notes","description":"Writes notes.\nUse it often.","instructions":"Read the commits."}""";

    private static readonly ValueMap<string, string> NoVariables = ValueMap<string, string>.Empty;
    private readonly AgentChoice haiku = new(HarnessKind.ClaudeCode, "haiku");

    [Fact]
    public async Task WritesANewSkillWithoutTheProject()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply(GoodAnswer));
        (SkillText text, _) = await new SkillWriter(_ => agent).Write(
            "help me with releases", new SkillText(), projectFolder: null, haiku,
            NoVariables.Setting("KEY", "value"), _ => { });

        Assert.Equal("release-notes", text.Name);
        Assert.Equal("Writes notes. Use it often.", text.Details);
        Assert.Equal("Read the commits.\n", text.Instructions);
        AgentTurn turn = agent.Turns[0];
        Assert.Equal(Path.GetTempPath(), turn.Folder);
        Assert.True(turn.IsQuickQuestion);
        Assert.Equal(NoVariables.Setting("KEY", "value"), turn.ExtraEnvironment);
        Assert.Contains("help me with releases", turn.Prompt);
        Assert.DoesNotContain("the skill so far", turn.Prompt);
    }

    [Fact]
    public async Task ReadsTheProjectButCannotChangeIt()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply(GoodAnswer));
        await new SkillWriter(_ => agent).Write("x", new SkillText(), "/project", haiku, NoVariables, _ => { });
        AgentTurn turn = agent.Turns[0];
        Assert.Equal("/project", turn.Folder);
        Assert.False(turn.IsQuickQuestion);
        Assert.False(turn.CanEditFiles);
    }

    [Fact]
    public async Task ChangesASkillAndKeepsItsSettings()
    {
        var agent = new ScriptedAgent(new ScriptedAgentReply(GoodAnswer));
        var current = new SkillText("---\nname: notes\ndescription: Old\nallowed-tools: Read\n---\n\nOld steps\n");
        (SkillText text, _) = await new SkillWriter(_ => agent).Write(
            "shorter", current, projectFolder: null, haiku, NoVariables, _ => { });
        Assert.Contains("allowed-tools: Read", text.WholeFile);
        Assert.DoesNotContain("Old", text.WholeFile);
        Assert.Contains("Old steps", agent.Turns[0].Prompt);
    }

    [Fact]
    public void RemovesFieldsFromTheInstructions()
    {
        PromptsSkillAnswer answer = MakeAnswer("a", "b", "---\nname: a\n---\n\nDo it");
        Assert.Equal("Do it\n", SkillWriter.Fill(new SkillText(), answer).Instructions);
    }

    [Fact]
    public void KeepsANameThatOnlyLooksDifferent()
    {
        PromptsSkillAnswer answer = MakeAnswer("my-notes", "b", "c");
        var current = new SkillText("---\nname: My_Notes\n---\nx");
        Assert.Equal("My_Notes", SkillWriter.Fill(current, answer).Name);
    }

    [Theory]
    [InlineData("?", "b", "c")]
    [InlineData("a", " ", "c")]
    [InlineData("a", "b", "\n")]
    public void RefusesIncompleteAnswers(string name, string description, string instructions)
    {
        PromptsSkillAnswer answer = MakeAnswer(name, description, instructions);
        Assert.Throws<CrosscodeError>(() => SkillWriter.Fill(new SkillText(), answer));
    }

    private static PromptsSkillAnswer MakeAnswer(string name, string description, string instructions)
    {
        return new PromptsSkillAnswer { Name = name, Description = description, Instructions = instructions };
    }
}

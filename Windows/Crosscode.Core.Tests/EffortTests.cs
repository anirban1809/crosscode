using Xunit;

namespace Crosscode.Core.Tests;

public class EffortTests
{
    private static AgentModel MakeModel(string id, params string[] efforts)
    {
        return new AgentModel(id, id, id, Details: "", IsDefault: false, IsOlder: false)
        {
            EffortLevels = efforts.Select(effort => new EffortLevel(effort)).ToValueList()
        };
    }

    [Fact]
    public void ReadsTheLevelsOfEachModel()
    {
        const string claude =
            """{"response":{"response":{"models":[{"value":"opus","displayName":"Opus","supportedEffortLevels":["low","xhigh"]},{"value":"old","displayName":"Old"}]}}}""";
        ValueList<AgentModel> claudeModels = HarnessChecker.ReadClaudeModels(claude);
        Assert.Equal(["Low", "Extra high"], claudeModels[0].EffortLevels.Select(level => level.Label));
        Assert.Empty(claudeModels[1].EffortLevels);

        const string codex =
            """{"id":2,"result":{"data":[{"id":"m","supportedReasoningEfforts":[{"reasoningEffort":"low","description":"d"},{"reasoningEffort":"max","description":"d"}]}]}}""";
        ValueList<AgentModel> codexModels = HarnessChecker.ReadCodexModels(codex);
        Assert.Equal(["low", "max"], codexModels[0].EffortLevels.Select(level => level.Id));
    }

    [Fact]
    public void TellsBothAgents()
    {
        var effort = new EffortLevel("high");
        string folder = Path.GetTempPath();
        var chat = new ChatTurn("x", CanEditFiles: true, folder, ModelId: null, SessionId: null) { Effort = effort };
        var task = new AgentTurn("x", "{}", CanEditFiles: true, folder, ModelId: null, SessionId: null)
        {
            Effort = effort
        };
        foreach (List<string> arguments in new[] { ClaudeCodeAgent.ChatArguments(chat), ClaudeCodeAgent.Arguments(task) })
        {
            int position = arguments.IndexOf("--effort");
            Assert.True(position >= 0);
            Assert.Equal("high", arguments[position + 1]);
        }
        Assert.Contains("model_reasoning_effort=\"high\"", CodexAgent.ChatArguments(chat));
        Assert.Contains("model_reasoning_effort=\"high\"", CodexAgent.Arguments(task, schemaFile: "/s"));
    }

    [Fact]
    public void LeavesTheAgentsOwnSettingAlone()
    {
        var chat = new ChatTurn("x", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: null);
        Assert.DoesNotContain("--effort", ClaudeCodeAgent.ChatArguments(chat));
        Assert.DoesNotContain("model_reasoning_effort", string.Concat(CodexAgent.ChatArguments(chat)));
    }

    [Fact]
    public void KeepsTheEffortOnlyWhenTheNewModelHasIt()
    {
        var choice = new AgentChoice(HarnessKind.ClaudeCode, "a", new EffortLevel("max"));
        AgentChoice kept = choice.Switched(MakeModel("b", "low", "max"), HarnessKind.Codex);
        Assert.Equal(new AgentChoice(HarnessKind.Codex, "b", new EffortLevel("max")), kept);
        Assert.Null(choice.Switched(MakeModel("c", "low"), HarnessKind.Codex).Effort);
    }

    [Fact]
    public void ReadsAChoiceWithoutEffort()
    {
        var choice = SavedCopy.Read<AgentChoice>("""{"harness":"codex","modelId":"m"}""");
        Assert.Equal(new AgentChoice(HarnessKind.Codex, "m"), choice);
        AgentChoice withEffort = choice with { Effort = new EffortLevel("low") };
        Assert.Contains("\"effort\": \"low\"", SavedCopy.TextOf(withEffort));
        Assert.Equal(withEffort, SavedCopy.Of(withEffort));
    }

    [Fact]
    public void SortsTheLevels()
    {
        EffortLevel[] levels = [new("other"), new("high"), new("none"), new("low")];
        Assert.Equal(["none", "low", "high", "other"], EffortLevel.Sort(levels).Select(level => level.Id));
    }
}

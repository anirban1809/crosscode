using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public class OpenRouterTests
{
    /// <summary>Makes one entry of OpenRouter's list of models.</summary>
    private static JsonObject Entry(
        string id, string name, bool tools = true, string endpoint = "/api/v1/messages", int context = 1_048_576,
        string input = "0.0000003", string output = "0.0000012", string[]? efforts = null)
    {
        var levels = new JsonArray();
        foreach (string effort in efforts ?? [])
        {
            levels.Add(effort);
        }
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["context_length"] = context,
            ["supported_parameters"] = tools ? new JsonArray("tools", "reasoning") : new JsonArray("reasoning"),
            ["endpoints"] = new JsonArray(endpoint),
            ["pricing"] = new JsonObject { ["prompt"] = input, ["completion"] = output },
            ["top_provider"] = new JsonObject { ["max_completion_tokens"] = 8_000 },
            ["reasoning"] = new JsonObject { ["supported_efforts"] = levels }
        };
    }

    private static ValueList<AgentModel> Read(params JsonObject[] entries)
    {
        return OpenRouterModels.Read(new JsonObject { ["data"] = new JsonArray(entries) }.ToLine());
    }

    [Fact]
    public void ReadsAModel()
    {
        AgentModel model = Read(
            Entry("moonshotai/kimi-k3", "MoonshotAI: Kimi K3", efforts: ["max", "high", "low", "none"]))[0];
        Assert.Equal("Kimi K3", model.Name);
        Assert.Equal(new ModelCompany("moonshotai", "MoonshotAI"), model.Company);
        Assert.Equal("MoonshotAI \u00B7 1M context \u00B7 $0.30 in, $1.20 out", model.Details);
        Assert.Equal(["low", "high", "max"], model.EffortLevels.Select(level => level.Id));
        Assert.Equal(1_048_576, model.ContextTokens);
        Assert.Equal(8_000, model.MaxAnswerTokens);
    }

    [Fact]
    public void LeavesOutModelsThatCannotWorkAsAnAgent()
    {
        ValueList<AgentModel> models = Read(
            Entry("a/no-tools", "A: No tools", tools: false),
            Entry("a/background:batch", "A: Background", endpoint: "/api/v1/batches"),
            Entry("a/small", "A: Small", context: 16_384),
            Entry("a/good", "A: Good"));
        Assert.Equal(["a/good"], models.Select(model => model.Id));
    }

    [Fact]
    public void GroupsByCompanyWithTheLargestFirst()
    {
        ValueList<AgentModel> models = Read(
            Entry("zeta/one", "Zeta: One"),
            Entry("meta/new", "Meta: New"),
            Entry("openrouter/auto", "Auto Router", input: "-1", output: "-1"),
            Entry("meta-llama/old", "Meta: Old", input: "0", output: "0"),
            Entry("~zeta/latest", "Zeta: Latest"),
            Entry("zeta/no-company", "Three"),
            Entry("unknown/model", "Something"));
        Assert.Equal([
            "openrouter/auto", "zeta/one", "~zeta/latest", "zeta/no-company", "meta/new", "meta-llama/old",
            "unknown/model"
        ], models.Select(model => model.Id));
        Assert.True(models[0].IsDefault);
        Assert.Equal("OpenRouter \u00B7 1M context \u00B7 price varies", models[0].Details);
        Assert.Equal("Zeta", models[3].Company?.Name);
        Assert.EndsWith("free", models[5].Details);
        Assert.Equal("Unknown", models[6].Company?.Name);
    }

    [Fact]
    public void SearchesNamesAndCompanies()
    {
        AgentModel model = Read(Entry("moonshotai/kimi-k3", "MoonshotAI: Kimi K3"))[0];
        Assert.True(model.Matches("kimi"));
        Assert.True(model.Matches("moonshot k3"));
        Assert.False(model.Matches("kimi openai"));
    }

    [Fact]
    public void TellsClaudeCodeWhereToGoAndWhatFits()
    {
        var limits = new OpenRouterModelLimits();
        limits.Remember([
            new AgentModel("qwen/small", "Small", "Small", Details: "", IsDefault: false, IsOlder: false)
            {
                ContextTokens = 40_000, MaxAnswerTokens = 64_000
            }
        ]);
        Dictionary<string, string> variables =
            OpenRouterAgent.Variables("sk-or-test", OpenRouterModels.Address, "qwen/small", limits);
        Assert.Equal("https://openrouter.ai/api", variables["ANTHROPIC_BASE_URL"]);
        Assert.Equal("sk-or-test", variables["ANTHROPIC_AUTH_TOKEN"]);
        Assert.Equal("", variables["ANTHROPIC_API_KEY"]);
        Assert.Equal("qwen/small", variables["ANTHROPIC_DEFAULT_HAIKU_MODEL"]);
        Assert.Equal("40000", variables["CLAUDE_CODE_MAX_CONTEXT_TOKENS"]);
        Assert.Equal("10000", variables["CLAUDE_CODE_MAX_OUTPUT_TOKENS"]);
    }

    [Fact]
    public async Task AsksForAKeyWhenThereIsNone()
    {
        var agent = new OpenRouterAgent(OpenRouterModels.Address, () => null);
        var turn = new ChatTurn("Hi", CanEditFiles: false, Path.GetTempPath(), ModelId: null, SessionId: null);
        SignInNeededError error = await Assert.ThrowsAsync<SignInNeededError>(() => agent.Chat(turn, _ => { }));
        Assert.Equal(HarnessKind.OpenRouter, error.Harness);
    }

    [Fact]
    public void UsesTheChosenModelForSmallJobs()
    {
        ValueList<AgentModel> models = Read(
            Entry("anthropic/claude-haiku", "Anthropic: Haiku"), Entry("qwen/free", "Qwen: Free"));
        var info = new HarnessInfo(HarnessKind.OpenRouter, new HarnessInfoStatus.Ready()) { Models = models };
        Assert.Equal("qwen/free", info.SmallModelFor(new AgentChoice(HarnessKind.OpenRouter, "qwen/free"))?.Id);
    }

    [Fact]
    public void KeepsTheKeyInTheCredentialManager()
    {
        string service = $"app.crosscode.test.{Guid.NewGuid()}";
        var key = new OpenRouterKey(service);
        try
        {
            Assert.Null(key.Read());
            key.Save("first");
            key.Save("second");
            // Another object has read nothing yet, so this comes from the Credential Manager.
            Assert.Equal("second", new OpenRouterKey(service).Read());
        }
        finally
        {
            key.Remove();
        }
        Assert.Null(new OpenRouterKey(service).Read());
        // Removing a key that is not there is fine.
        key.Remove();
    }
}

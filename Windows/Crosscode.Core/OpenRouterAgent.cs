using System.Globalization;

namespace Crosscode.Core;

/// <summary>
/// Runs Claude Code with a model from OpenRouter.
/// OpenRouter understands the same messages as Anthropic, so the claude program
/// only has to know another address. The user's own Claude sign-in is not used or changed.
/// </summary>
public sealed class OpenRouterAgent : ICodingAgent
{
    /// <summary>
    /// Claude Code would otherwise keep trying for minutes with a key that no longer works.
    /// </summary>
    private const int MaxRetries = 3;
    /// <summary>Claude Code asks for answers of this length when it does not know the model.</summary>
    private const int UsualAnswerTokens = 32_000;

    private readonly Uri address;
    private readonly Func<string?> readKey;

    public OpenRouterAgent() : this(OpenRouterModels.Address, OpenRouterKey.Shared.Read)
    {
    }

    internal OpenRouterAgent(Uri address, Func<string?> readKey)
    {
        this.address = address;
        this.readKey = readKey;
    }

    public async Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        AgentTurn routedTurn = turn with { ExtraEnvironment = AddVariables(turn.ExtraEnvironment, turn.ModelId) };
        try
        {
            return await new ClaudeCodeAgent().Run(routedTurn, onActivity, cancellationToken);
        }
        catch (SignInNeededError error)
        {
            throw Explain(error);
        }
    }

    public async Task<ChatReply> Chat(
        ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        ChatTurn routedTurn = turn with { ExtraEnvironment = AddVariables(turn.ExtraEnvironment, turn.ModelId) };
        try
        {
            return await new ClaudeCodeAgent().Chat(routedTurn, onEvent, cancellationToken);
        }
        catch (SignInNeededError error)
        {
            throw Explain(error);
        }
    }

    /// <summary>Claude Code thinks that its own sign-in is the problem, but it is the key.</summary>
    private static SignInNeededError Explain(SignInNeededError error)
    {
        return new SignInNeededError(
            HarnessKind.OpenRouter, "OpenRouter did not accept your API key. " + error.Message);
    }

    /// <summary>The values for OpenRouter replace those of the session.</summary>
    private ValueMap<string, string> AddVariables(ValueMap<string, string> environment, string? modelId)
    {
        string? key = readKey();
        if (key is null)
        {
            throw new SignInNeededError(
                HarnessKind.OpenRouter, "OpenRouter needs an API key. You can add it in Settings.");
        }
        foreach ((string name, string value) in Variables(key, address, modelId, OpenRouterModelLimits.Shared))
        {
            environment = environment.Setting(name, value);
        }
        return environment;
    }

    /// <summary>
    /// The settings for the claude program. OpenRouter's guide names the first three:
    /// https://openrouter.ai/docs/guides/coding-agents/claude-code-integration
    /// </summary>
    internal static Dictionary<string, string> Variables(
        string key, Uri address, string? modelId, OpenRouterModelLimits limits)
    {
        var variables = new Dictionary<string, string>
        {
            ["ANTHROPIC_BASE_URL"] = address.OriginalString,
            ["ANTHROPIC_AUTH_TOKEN"] = key,
            // Has to be empty, or Claude Code could use a key for Anthropic instead.
            ["ANTHROPIC_API_KEY"] = "",
            ["CLAUDE_CODE_MAX_RETRIES"] = MaxRetries.ToString(CultureInfo.InvariantCulture)
        };
        if (modelId is null)
        {
            return variables;
        }
        // Claude Code uses other models for small jobs and for its helpers.
        // The user chose this model, so nothing else should see the conversation or cost money.
        string[] namesOfOtherModels =
        [
            "ANTHROPIC_DEFAULT_OPUS_MODEL", "ANTHROPIC_DEFAULT_SONNET_MODEL", "ANTHROPIC_DEFAULT_HAIKU_MODEL",
            "ANTHROPIC_DEFAULT_FABLE_MODEL", "CLAUDE_CODE_SUBAGENT_MODEL"
        ];
        foreach (string name in namesOfOtherModels)
        {
            variables[name] = modelId;
        }

        // Claude Code can't know these, and would let a conversation get too long for the model.
        AgentModel? model = limits.ModelWithId(modelId);
        if (model?.ContextTokens is { } contextTokens)
        {
            // An answer has to fit next to the conversation.
            int quarterOfContext = contextTokens / 4;
            int answerTokens = Math.Min(UsualAnswerTokens, quarterOfContext);
            if (model.MaxAnswerTokens is { } maxAnswerTokens)
            {
                answerTokens = Math.Min(answerTokens, maxAnswerTokens);
            }
            variables["CLAUDE_CODE_MAX_CONTEXT_TOKENS"] = contextTokens.ToString(CultureInfo.InvariantCulture);
            variables["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = answerTokens.ToString(CultureInfo.InvariantCulture);
        }
        return variables;
    }
}

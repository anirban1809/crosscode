namespace Crosscode.Core;

/// <summary>A coding agent program that may be installed on this computer.</summary>
public enum HarnessKind
{
    ClaudeCode,
    Codex,
    Antigravity,
    OpenCode,
    GrokBuild,
    MuseCode,
    Kiro,
    /// <summary>Models from many companies, which all work through the Claude Code program.</summary>
    OpenRouter
}

public static class HarnessKinds
{
    public static readonly ValueList<HarnessKind> All =
    [
        HarnessKind.ClaudeCode, HarnessKind.Codex, HarnessKind.Antigravity, HarnessKind.OpenCode,
        HarnessKind.GrokBuild, HarnessKind.MuseCode, HarnessKind.Kiro, HarnessKind.OpenRouter
    ];

    /// <summary>The name in saved files.</summary>
    public static string RawValue(this HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode => "claudeCode",
        HarnessKind.Codex => "codex",
        HarnessKind.Antigravity => "antigravity",
        HarnessKind.OpenCode => "openCode",
        HarnessKind.GrokBuild => "grokBuild",
        HarnessKind.MuseCode => "museCode",
        HarnessKind.Kiro => "kiro",
        HarnessKind.OpenRouter => "openRouter",
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };

    /// <summary>The company that makes the models of this harness.</summary>
    public static string Provider(this HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode => "Anthropic",
        HarnessKind.Codex => "OpenAI",
        HarnessKind.Antigravity => "Google",
        HarnessKind.OpenCode => "OpenCode",
        HarnessKind.GrokBuild => "xAI",
        HarnessKind.MuseCode => "Meta",
        HarnessKind.Kiro => "Kiro",
        HarnessKind.OpenRouter => "OpenRouter",
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };

    public static string Name(this HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode => "Claude Code",
        HarnessKind.Codex => "Codex",
        HarnessKind.Antigravity => "Antigravity",
        HarnessKind.OpenCode => "OpenCode",
        HarnessKind.GrokBuild => "Grok Build",
        HarnessKind.MuseCode => "Muse Code",
        HarnessKind.Kiro => "Kiro",
        HarnessKind.OpenRouter => "OpenRouter",
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };

    /// <summary>The agent whose program does the work. Its settings and skills count.</summary>
    public static HarnessKind ProgramOwner(this HarnessKind harness)
    {
        return harness == HarnessKind.OpenRouter ? HarnessKind.ClaudeCode : harness;
    }

    /// <summary>True when the user adds a key in Settings instead of signing in with the program.</summary>
    public static bool UsesApiKey(this HarnessKind harness) => harness == HarnessKind.OpenRouter;

    /// <summary>For a button next to the name of the agent.</summary>
    public static string ShortSignInTitle(this HarnessKind harness) => harness.UsesApiKey() ? "Add key" : "Sign in";

    /// <summary>For a button that stands alone.</summary>
    public static string SignInTitle(this HarnessKind harness)
    {
        return harness.UsesApiKey() ? $"Add a key for {harness.Name()}" : $"Sign in to {harness.Name()}";
    }

    public static string CommandName(this HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode or HarnessKind.OpenRouter => "claude",
        HarnessKind.Codex => "codex",
        HarnessKind.Antigravity => "agy",
        HarnessKind.OpenCode => "opencode",
        HarnessKind.GrokBuild => "grok",
        HarnessKind.MuseCode => "muse",
        HarnessKind.Kiro => "kiro-cli",
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };

    /// <summary>
    /// A word in the name of this provider's small, fast models.
    /// Every new version keeps the word, so this does not need a version number.
    /// Null when the provider has no such models.
    /// </summary>
    internal static string? SmallModelWord(this HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode or HarnessKind.Kiro => "haiku",
        HarnessKind.Codex => "luna",
        _ => null
    };
}

/// <summary>A company that makes models.</summary>
/// <param name="Id">The name that OpenRouter uses in the ids of its models, such as "moonshotai".</param>
public sealed record ModelCompany(string Id, string Name);

/// <param name="ShortName">Used where space is tight, such as on the model button.</param>
/// <param name="IsOlder">Older models are listed separately so the main list stays short.</param>
public sealed record AgentModel(
    string Id, string Name, string ShortName, string Details, bool IsDefault, bool IsOlder)
{
    /// <summary>From low to high. Empty when the effort of this model can't be changed.</summary>
    public ValueList<EffortLevel> EffortLevels { get; init; } = [];

    /// <summary>Null when all models of the agent are from the same company.</summary>
    public ModelCompany? Company { get; init; }

    /// <summary>How long a conversation can get. Null when the agent knows this itself.</summary>
    public int? ContextTokens { get; init; }

    /// <summary>How long one answer can get. Null when it is not known.</summary>
    public int? MaxAnswerTokens { get; init; }

    /// <summary>Whether every word of the search is in the name, the id or the company of this model.</summary>
    public bool Matches(string search)
    {
        string text = $"{Name} {Id} {Company?.Name}";
        string[] words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.All(word => text.ContainsIgnoringCase(word));
    }
}

/// <summary>Which agent does the work, with which model, and how hard it thinks.</summary>
/// <param name="Effort">Null means that the agent uses its own setting.</param>
public sealed record AgentChoice(HarnessKind Harness, string? ModelId = null, EffortLevel? Effort = null)
{
    /// <summary>Chooses another model. Keeps the effort if the new model has that level too.</summary>
    public AgentChoice Switched(AgentModel model, HarnessKind harness)
    {
        bool canKeepEffort = Effort is not null && model.EffortLevels.Contains(Effort);
        return new AgentChoice(harness, model.Id, canKeepEffort ? Effort : null);
    }
}

public abstract record HarnessInfoStatus
{
    public sealed record Loading : HarnessInfoStatus;
    public sealed record Ready : HarnessInfoStatus;
    public sealed record NotInstalled : HarnessInfoStatus;
    /// <summary>The agent can't list its models until the user signs in.</summary>
    public sealed record SignInNeeded : HarnessInfoStatus;
    public sealed record Unavailable(string Reason) : HarnessInfoStatus;
}

/// <summary>What Crosscode knows about one harness right now.</summary>
public sealed record HarnessInfo(HarnessKind Kind, HarnessInfoStatus Status)
{
    public ValueList<AgentModel> Models { get; init; } = [];

    /// <summary>The limits of the plan. Empty until the agent reports them.</summary>
    public ValueList<UsageLimit> Limits { get; init; } = [];

    public string Id => Kind.RawValue();

    public bool IsReady => Status is HarnessInfoStatus.Ready;

    /// <summary>
    /// The limit that is closest to stopping the agent decides how much is used.
    /// Null when the agent has not reported any.
    /// </summary>
    public double? UsedPercent => Limits.IsEmpty ? null : Limits.Max(limit => limit.UsedPercent);

    /// <summary>
    /// The average of the agents that have reported their usage, or null when none has.
    /// Each agent has its own plan, so there is no shared limit to ask for.
    /// </summary>
    public static double? OverallUsedPercent(IEnumerable<HarnessInfo> harnesses)
    {
        List<double> reported = [];
        foreach (HarnessInfo harness in harnesses)
        {
            if (harness.IsReady && harness.UsedPercent is { } usedPercent)
            {
                reported.Add(usedPercent);
            }
        }
        return reported.Count == 0 ? null : reported.Average();
    }

    public AgentModel? DefaultModel => Models.FirstOrDefault(model => model.IsDefault) ?? Models.FirstOrDefault();

    /// <summary>
    /// The model for small jobs, such as naming a session. Null when the account has none.
    /// Agents without small models do these with their default model and little effort.
    /// </summary>
    public AgentModel? SmallModel
    {
        get
        {
            string? word = Kind.SmallModelWord();
            if (word is null)
            {
                return DefaultModel;
            }
            List<AgentModel> smallModels =
                Models.Where(model => model.Id.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
            return smallModels.FirstOrDefault(model => !model.IsOlder) ?? smallModels.FirstOrDefault();
        }
    }

    /// <summary>
    /// The model for small jobs in a session that uses the chosen model.
    /// On OpenRouter and in OpenCode, another model can be from another company, or cost money
    /// when the chosen one is free. So the chosen model does the small jobs too.
    /// </summary>
    public AgentModel? SmallModelFor(AgentChoice choice)
    {
        if (Kind is HarnessKind.OpenRouter or HarnessKind.OpenCode)
        {
            return ModelWithId(choice.ModelId);
        }
        return SmallModel;
    }

    /// <summary>The default model when the id is null. Null when there is no model with this id.</summary>
    public AgentModel? ModelWithId(string? modelId)
    {
        if (modelId is null)
        {
            return DefaultModel;
        }
        return Models.FirstOrDefault(model => model.Id == modelId);
    }
}

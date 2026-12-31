namespace Crosscode.Core;

/// <summary>Asks a small, fast model what the user may want to do after an answer.</summary>
public sealed class SuggestionWriter(Func<HarnessKind, IAgent>? makeAgent = null)
{
    public const int MaxSuggestions = 3;
    /// <summary>The end of a long conversation is enough to know what comes next.</summary>
    private const int MaxCharactersToRead = 6_000;
    /// <summary>A longer suggestion takes more time to read than to type.</summary>
    private const int MaxSuggestionCharacters = 120;

    /// <summary>Small models sometimes add these around an answer, even when told not to.</summary>
    private static readonly char[] ExtraCharacters = ['"', '“', '”', '.', ' ', '\t', '\u00A0', '\r', '\n'];

    private readonly Func<HarnessKind, IAgent> makeAgent = makeAgent ?? AgentFactory.MakeAgent;

    /// <summary>The list is empty when the model has nothing useful to suggest.</summary>
    public async Task<(ValueList<string> Suggestions, ValueList<UsageLimit> Limits)> WriteSuggestions(
        ValueList<ChatItem> items, AgentChoice agent, ValueMap<string, string> variables,
        CancellationToken cancellationToken = default)
    {
        string prompt = Prompts.Suggestions(Describe(items), MaxSuggestions);
        // The model needs no files, so keep it away from the project.
        var turn = new AgentTurn(
            prompt, Prompts.SuggestionsSchema, CanEditFiles: false, Path.GetTempPath(), agent.ModelId, SessionId: null)
        {
            ExtraEnvironment = variables,
            IsQuickQuestion = true
        };
        AgentReply reply = await makeAgent(agent.Harness).Run(turn, _ => { }, cancellationToken);
        PromptsSuggestionsAnswer answer = AgentAnswer.Read<PromptsSuggestionsAnswer>(reply, agent.Harness);
        return (Clean(answer.Suggestions), reply.Limits);
    }

    /// <summary>The messages, and whether the project's check failed after the last one.</summary>
    private static string Describe(ValueList<ChatItem> items)
    {
        string conversation = items.Transcript(MaxCharactersToRead);
        if (items.LatestMessage()?.Content is ChatItemContent.Check { Result: { Passed: false } check })
        {
            conversation += $"\n\nAfter this, the command \"{check.Command}\" failed.";
        }
        return conversation;
    }

    /// <summary>
    /// Small models sometimes add quotes, repeat themselves or write too many, even when told not to.
    /// </summary>
    internal static ValueList<string> Clean(IReadOnlyList<string> answers)
    {
        List<string> suggestions = [];
        foreach (string answer in answers)
        {
            string suggestion = answer.Trim(ExtraCharacters);
            bool isUsable = suggestion.Length > 0 && suggestion.Length <= MaxSuggestionCharacters;
            if (isUsable && !suggestions.Contains(suggestion))
            {
                suggestions.Add(suggestion);
            }
        }
        return suggestions.Take(MaxSuggestions).ToValueList();
    }
}

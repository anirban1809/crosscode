namespace Crosscode.Core;

/// <summary>Asks a small, fast model to name a new session.</summary>
public sealed class TitleWriter(Func<HarnessKind, IAgent>? makeAgent = null)
{
    /// <summary>The start of a long message is enough to know what it is about.</summary>
    private const int MaxCharactersToRead = 2_000;
    /// <summary>Longer titles do not fit in the sidebar.</summary>
    private const int MaxTitleCharacters = 60;

    /// <summary>Small models sometimes add these around an answer, even when told not to.</summary>
    private static readonly char[] ExtraCharacters = ['"', '“', '”', '.', ' ', '\t', '\u00A0'];

    private readonly Func<HarnessKind, IAgent> makeAgent = makeAgent ?? AgentFactory.MakeAgent;

    /// <summary>
    /// `context` says which file or code the message is about. It is empty when there is none.
    /// </summary>
    public async Task<(string Title, ValueList<UsageLimit> Limits)> WriteTitle(
        string message, string context, AgentChoice agent, ValueMap<string, string> variables,
        CancellationToken cancellationToken = default)
    {
        string prompt = Prompts.Title(message.First(MaxCharactersToRead), context.First(MaxCharactersToRead));
        // The model needs no files, so keep it away from the project.
        var turn = new AgentTurn(
            prompt, Prompts.TitleSchema, CanEditFiles: false, Path.GetTempPath(), agent.ModelId, SessionId: null)
        {
            ExtraEnvironment = variables,
            IsQuickQuestion = true
        };
        AgentReply reply = await makeAgent(agent.Harness).Run(turn, _ => { }, cancellationToken);
        PromptsTitleAnswer answer = AgentAnswer.Read<PromptsTitleAnswer>(reply, agent.Harness);
        string title = Clean(answer.Title);
        if (title.Length == 0)
        {
            throw new CrosscodeError("The model returned an empty title.");
        }
        return (title, reply.Limits);
    }

    /// <summary>
    /// Small models sometimes add quotes, a full stop or a second line, even when told not to.
    /// Example: "\"Fix the login page.\"" becomes "Fix the login page".
    /// </summary>
    internal static string Clean(string answer)
    {
        string firstLine = answer.Trim().Lines()[0];
        return CutAtWord(firstLine.Trim(ExtraCharacters), MaxTitleCharacters);
    }

    /// <summary>Cuts long text at a space, so that no word is cut in half.</summary>
    public static string CutAtWord(string text, int maxCharacters)
    {
        if (text.Length <= maxCharacters)
        {
            return text;
        }
        string start = text.First(maxCharacters);
        int lastSpace = start.LastIndexOf(' ');
        return lastSpace < 0 ? start : start[..lastSpace];
    }
}

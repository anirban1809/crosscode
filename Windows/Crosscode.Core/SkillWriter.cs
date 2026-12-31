namespace Crosscode.Core;

/// <summary>
/// Asks an agent to write a skill, or to change one, from what the user says in their own words.
/// The agent only answers with text. Nothing is saved.
/// </summary>
public sealed class SkillWriter(Func<HarnessKind, IAgent>? makeAgent = null)
{
    private readonly Func<HarnessKind, IAgent> makeAgent = makeAgent ?? AgentFactory.MakeAgent;

    /// <summary>
    /// `projectFolder` is null for a skill that is for all projects. For the skill of one project,
    /// the agent can read the files in it, so that it uses the right commands and paths.
    /// </summary>
    public async Task<(SkillText Text, ValueList<UsageLimit> Limits)> Write(
        string request, SkillText current, string? projectFolder, AgentChoice agent,
        ValueMap<string, string> variables, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        string prompt = Prompts.Skill(request, current, isForOneProject: projectFolder is not null);
        var turn = new AgentTurn(
            prompt, Prompts.SkillSchema, CanEditFiles: false, projectFolder ?? Path.GetTempPath(), agent.ModelId,
            SessionId: null)
        {
            Effort = agent.Effort,
            ExtraEnvironment = variables,
            IsQuickQuestion = projectFolder is null
        };
        AgentReply reply = await makeAgent(agent.Harness).Run(turn, onActivity, cancellationToken);
        PromptsSkillAnswer answer = AgentAnswer.Read<PromptsSkillAnswer>(reply, agent.Harness);
        return (Fill(current, answer), reply.Limits);
    }

    /// <summary>Keeps the other settings that the file already has.</summary>
    internal static SkillText Fill(SkillText current, PromptsSkillAnswer answer)
    {
        // Some models repeat the fields at the top of the instructions.
        string instructions = SkillFile.Instructions(answer.Instructions);
        string name = SkillText.CleanName(answer.Name);
        string details = string.Join(" ", answer.Description.Lines()).Trim();
        if (instructions.Length == 0 || name.Length == 0 || details.Length == 0)
        {
            throw new CrosscodeError(
                "The agent's answer was not complete. Try again, or say more about the skill.");
        }

        SkillText text = current;
        // The user may write the name in another way, such as "Release_Notes". That is still the same name.
        if (name != SkillText.CleanName(current.Name))
        {
            text = text with { Name = name.First(SkillText.MaxNameLength) };
        }
        return text with
        {
            Details = TitleWriter.CutAtWord(details, SkillText.MaxDetailsLength),
            Instructions = instructions + "\n"
        };
    }
}

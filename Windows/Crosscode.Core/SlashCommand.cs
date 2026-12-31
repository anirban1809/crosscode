namespace Crosscode.Core;

/// <summary>
/// Something the user can do by typing "/" and a name in the message box.
/// Crosscode does these itself. All other messages go to the agent, also when they start with "/":
/// that can be a skill (see SkillUse) or a command of the agent.
/// </summary>
public enum SlashCommand
{
    Skills,
    Plugins
}

public static class SlashCommands
{
    private const string FirstCharacter = "/";

    public static readonly ValueList<SlashCommand> All = [SlashCommand.Skills, SlashCommand.Plugins];

    public static string RawValue(this SlashCommand command) => command switch
    {
        SlashCommand.Skills => "skills",
        SlashCommand.Plugins => "plugins",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    /// <summary>Example: "/skills"</summary>
    public static string TypedText(this SlashCommand command) => FirstCharacter + command.RawValue();

    public static string Explanation(this SlashCommand command) => command switch
    {
        SlashCommand.Skills => "Show the installed skills of your agents",
        SlashCommand.Plugins => "Show your plugins, or make a new one",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    /// <summary>The command that this message is, or null for a message to the agent.</summary>
    public static SlashCommand? FindIn(string message)
    {
        string text = message.Trim().ToLowerInvariant();
        foreach (SlashCommand command in All)
        {
            if (command.TypedText() == text)
            {
                return command;
            }
        }
        return null;
    }

    /// <summary>The commands that the user may be typing. Empty when the message does not start with "/".</summary>
    public static ValueList<SlashCommand> SuggestionsFor(string message)
    {
        if (!message.StartsWith(FirstCharacter, StringComparison.Ordinal))
        {
            return [];
        }
        string typedText = message.ToLowerInvariant();
        return All.Where(command => command.TypedText().StartsWith(typedText, StringComparison.Ordinal)).ToValueList();
    }
}

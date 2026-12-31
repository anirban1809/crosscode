namespace Crosscode.Core;

/// <summary>Part of the conversation that the user selected. Their next message is about it.</summary>
/// <param name="SourceTitle">
/// The title of the session that the text comes from. Null when it is from the same conversation.
/// </param>
public sealed record QuotedText(string Text, string? SourceTitle = null)
{
    /// <summary>What the agent gets in front of the user's message.</summary>
    public string ExplanationForAgent
    {
        get
        {
            List<string> quotedLines = [];
            foreach (string line in Text.Lines())
            {
                quotedLines.Add(line.Length == 0 ? ">" : "> " + line);
            }
            string introduction = "The user selected this part of the conversation:";
            if (SourceTitle is not null)
            {
                introduction = $"The user selected this part of another conversation, called \"{SourceTitle}\". "
                    + "You can't see the rest of that conversation:";
            }
            return introduction + "\n\n" + string.Join("\n", quotedLines);
        }
    }

    /// <summary>The start of the text on one line, for places with little room.</summary>
    public string Excerpt(int maxCharacters)
    {
        // Without a separator, this splits at every kind of space and line break.
        string[] words = Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string oneLine = string.Join(" ", words);
        if (oneLine.Length <= maxCharacters)
        {
            return oneLine;
        }
        return oneLine.First(maxCharacters).Trim() + "\u2026";
    }
}

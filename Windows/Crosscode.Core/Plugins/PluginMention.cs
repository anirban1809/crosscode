namespace Crosscode.Core;

/// <summary>
/// A message that uses a plugin in the chat. The user types "@" and the id of the plugin,
/// and can add what it is about, such as "@release-notes only the fixes".
/// This only counts at the start of a message. Further on, "@" is ordinary text for the agent.
/// </summary>
/// <param name="Request">What the user typed after the name. Empty when there is nothing else.</param>
public sealed record PluginMention(PluginManifest Manifest, string Request = "")
{
    private const char FirstCharacter = '@';

    /// <summary>
    /// True when the plugin first shows something in the chat: its controls, or its form.
    /// False when the message is ready for the agent.
    /// </summary>
    public bool OpensInChat => Manifest.Kind == PluginManifestKind.Ui || Request.Length == 0;

    /// <summary>The message as the user would type it.</summary>
    public string Message => Request.Length == 0 ? Manifest.MentionText : $"{Manifest.MentionText} {Request}";

    /// <summary>The plugin that this message uses, or null for an ordinary message.</summary>
    public static PluginMention? FindIn(string message, IReadOnlyList<PluginManifest> manifests)
    {
        string text = message.Trim();
        int nameLength = 0;
        while (nameLength < text.Length && !char.IsWhiteSpace(text[nameLength]))
        {
            nameLength += 1;
        }
        string name = text[..nameLength].ToLowerInvariant();
        PluginManifest? manifest = manifests.FirstOrDefault(manifest => manifest.MentionText == name);
        if (manifest is null)
        {
            return null;
        }
        return new PluginMention(manifest, text[nameLength..].Trim());
    }

    /// <summary>
    /// The plugins that the user may be typing the name of. The ones whose id starts like that come first,
    /// followed by the ones with that text further on in their name.
    /// </summary>
    public static ValueList<PluginManifest> SuggestionsFor(string message, IReadOnlyList<PluginManifest> manifests)
    {
        if (!message.StartsWith(FirstCharacter) || message.Any(char.IsWhiteSpace))
        {
            return [];
        }
        string typedText = message.ToLowerInvariant();
        string typedName = typedText[1..];
        List<PluginManifest> bestMatches = [];
        List<PluginManifest> otherMatches = [];
        foreach (PluginManifest manifest in manifests)
        {
            if (manifest.MentionText.StartsWith(typedText, StringComparison.Ordinal))
            {
                bestMatches.Add(manifest);
            }
            else if (manifest.Name.ToLowerInvariant().Contains(typedName, StringComparison.Ordinal))
            {
                otherMatches.Add(manifest);
            }
        }
        return bestMatches.Concat(otherMatches).ToValueList();
    }

    /// <summary>
    /// What to send to the agent for a chat plugin.
    /// The instructions go with the message, because the conversation may have started without them.
    /// </summary>
    public string MessageForAgent(string instructions)
    {
        return $"I want you to use the plugin \"{Manifest.Name}\". Follow its instructions for this request.\n\n"
            + $"<plugin>\n{instructions}\n</plugin>\n\n"
            + $"My request: {Request}";
    }
}

/// <summary>
/// A plugin that the user opened in a chat, as it is saved with the conversation.
/// What it shows is not saved. After a restart, the user can open it again.
/// </summary>
/// <param name="Name">Still says what this was once the plugin is removed.</param>
/// <param name="Request">What the user typed after the name. Empty when there was nothing else.</param>
public sealed record PluginUse(string PluginId, string Name, string Request)
{
    public static PluginUse Of(PluginMention mention)
    {
        return new PluginUse(mention.Manifest.Id, mention.Manifest.Name, mention.Request);
    }
}

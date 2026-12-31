namespace Crosscode.Core;

public enum PluginManifestKind
{
    /// <summary>Shows controls that its script describes.</summary>
    Ui,
    /// <summary>Starts a conversation with instructions of its own.</summary>
    Chat
}

public enum PluginManifestPlace
{
    Page,
    Panel
}

public enum PluginManifestQuestionKind
{
    Text,
    LongText,
    Choice
}

/// <summary>One question of the form that a chat plugin starts with.</summary>
public sealed record PluginManifestQuestion(
    string Label, PluginManifestQuestionKind Kind, string? Example = null, ValueList<string>? Options = null);

/// <summary>Who made a plugin.</summary>
public sealed record PluginManifestAuthor(string Name, string? Email = null, string? Website = null);

/// <summary>What is in the plugin.json file of a plugin: its name, where it opens and what it may do.</summary>
public sealed record PluginManifest
{
    /// <summary>The newest version of plugin.json that this app understands.</summary>
    public const int LatestVersion = 1;

    /// <summary>
    /// The version of the format of plugin.json. The version of the plugin itself is PluginVersion.
    /// </summary>
    public required int Version { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    /// <summary>The name of a picture from Apple's SF Symbols. The app uses its own picture when it is missing.</summary>
    public string? Icon { get; init; }
    public required PluginManifestKind Kind { get; init; }
    public PluginManifestPlace? OpensIn { get; init; }
    public PluginPermissions? Permissions { get; init; }
    /// <summary>Only for chat plugins.</summary>
    public ValueList<PluginManifestQuestion>? Form { get; init; }
    /// <summary>Only for chat plugins. True when the agent may change files.</summary>
    public bool? CanEditFiles { get; init; }

    // These are only for the page about the plugin. Null when plugin.json does not have them.

    /// <summary>Example: "1.2.0"</summary>
    public string? PluginVersion { get; init; }
    public PluginManifestAuthor? Author { get; init; }
    /// <summary>A web page about the plugin.</summary>
    public string? Homepage { get; init; }
    /// <summary>Example: "MIT"</summary>
    public string? License { get; init; }

    public PluginManifestPlace Place => OpensIn ?? PluginManifestPlace.Page;
    public PluginPermissions Allowed => Permissions ?? new PluginPermissions();
    /// <summary>What the user types in the message box to open it in its own place.</summary>
    public string TypedText => "/" + Id;
    /// <summary>What the user types in the message box to use it in the chat. See PluginMention.</summary>
    public string MentionText => "@" + Id;

    // MARK: Starting a conversation

    /// <summary>What a chat plugin asks before it starts. There is always at least one question.</summary>
    public ValueList<PluginManifestQuestion> Questions
    {
        get
        {
            if (Form is not null && !Form.IsEmpty)
            {
                return Form;
            }
            return [new PluginManifestQuestion("What is it about?", PluginManifestQuestionKind.LongText)];
        }
    }

    /// <summary>
    /// The first message to the agent, made from the answers. Each answer belongs to the question
    /// at the same place. Null when nothing was filled in.
    /// </summary>
    public string? FirstMessage(IReadOnlyList<string> answers)
    {
        List<string> parts = [];
        foreach ((PluginManifestQuestion question, string answer) in Questions.Zip(answers))
        {
            string trimmedAnswer = answer.Trim();
            if (trimmedAnswer != "")
            {
                parts.Add($"**{question.Label}**\n{trimmedAnswer}");
            }
        }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    // MARK: Reading

    internal static PluginManifest Read(string json)
    {
        PluginManifest manifest;
        try
        {
            manifest = Read(PluginJsonObject.Read(json));
        }
        catch (PluginJsonError error)
        {
            throw new CrosscodeError("plugin.json: " + error.Explanation);
        }
        if (manifest.FindProblem() is { } problem)
        {
            throw new CrosscodeError("plugin.json: " + problem);
        }
        return manifest;
    }

    private static PluginManifest Read(PluginJsonObject values)
    {
        return new PluginManifest
        {
            Version = values.Whole("version"),
            Id = values.Text("id"),
            Name = values.Text("name"),
            Description = values.Text("description"),
            Icon = values.OptionalText("icon"),
            Kind = values.Choice<PluginManifestKind>("kind"),
            OpensIn = values.OptionalChoice<PluginManifestPlace>("opensIn"),
            Permissions = ReadPermissions(values.OptionalObject("permissions")),
            Form = values.Has("form") ? values.Objects("form").Select(ReadQuestion).ToValueList() : null,
            CanEditFiles = values.OptionalFlag("canEditFiles"),
            PluginVersion = values.OptionalText("pluginVersion"),
            Author = ReadAuthor(values),
            Homepage = values.OptionalText("homepage"),
            License = values.OptionalText("license")
        };
    }

    private static PluginManifestAuthor? ReadAuthor(PluginJsonObject values)
    {
        // Many other kinds of packages have only a name here, so agents write that too.
        if (values.HasText("author"))
        {
            return new PluginManifestAuthor(values.Text("author"));
        }
        if (values.OptionalObject("author") is not { } author)
        {
            return null;
        }
        return new PluginManifestAuthor(
            author.Text("name"), author.OptionalText("email"), author.OptionalText("website"));
    }

    private static PluginManifestQuestion ReadQuestion(PluginJsonObject values)
    {
        return new PluginManifestQuestion(
            values.Text("label"), values.Choice<PluginManifestQuestionKind>("kind"), values.OptionalText("example"),
            values.Has("options") ? values.Texts("options") : null);
    }

    private static PluginPermissions? ReadPermissions(PluginJsonObject? values)
    {
        if (values is null)
        {
            return null;
        }
        return new PluginPermissions(
            values.OptionalFlag("files"), values.OptionalFlag("agent"), ReadCommands(values.OptionalObject("commands")));
    }

    private static ValueMap<string, ValueList<string>>? ReadCommands(PluginJsonObject? values)
    {
        if (values is null)
        {
            return null;
        }
        Dictionary<string, ValueList<string>> commands = [];
        foreach (string name in values.Names)
        {
            commands[name] = values.Texts(name);
        }
        return commands.ToValueMap();
    }

    // MARK: Checking

    private const int MaxIdCharacters = 40;

    /// <summary>
    /// Windows keeps these names for devices, such as a printer, and does so in every folder.
    /// The numbers from COM0 to COM9 and from LPT0 to LPT9 belong to them too.
    /// </summary>
    private static readonly string[] DeviceNames = ["con", "prn", "aux", "nul"];

    /// <summary>The id is also the name of a folder, so it can only have plain characters.</summary>
    internal static bool IsUsable(string id) => HasPlainCharacters(id) && !IsDeviceName(id);

    private static bool HasPlainCharacters(string id)
    {
        bool hasOnlyAllowed = id.All(
            character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');
        return hasOnlyAllowed && id != "" && !id.StartsWith('-') && id.Length <= MaxIdCharacters;
    }

    internal static bool IsDeviceName(string name)
    {
        string smallName = name.ToLowerInvariant();
        // Windows also accepts the small raised numbers here.
        bool hasNumber = smallName.Length == 4 && (char.IsAsciiDigit(smallName[3]) || smallName[3] is '¹' or '²' or '³');
        bool isPort = hasNumber && (smallName.StartsWith("com", StringComparison.Ordinal)
            || smallName.StartsWith("lpt", StringComparison.Ordinal));
        return isPort || DeviceNames.Contains(smallName) || smallName is "conin$" or "conout$";
    }

    private static bool IsUsableVersion(string version)
    {
        const int maxCharacters = 30;
        bool hasOnlyAllowed = version.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '+');
        return hasOnlyAllowed && version != "" && char.IsAsciiDigit(version[0]) && version.Length <= maxCharacters;
    }

    /// <summary>
    /// The address of a web page. Null for anything else, because other addresses can open files or apps.
    /// </summary>
    public static Uri? WebPage(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? address))
        {
            return null;
        }
        bool isWeb = address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp;
        return isWeb && address.Host != "" ? address : null;
    }

    private string? FindProblem()
    {
        if (Version != LatestVersion)
        {
            return $"\"version\" has to be {LatestVersion}.";
        }
        if (!HasPlainCharacters(Id))
        {
            return "\"id\" can only have small letters, numbers and dashes, such as \"release-notes\".";
        }
        if (IsDeviceName(Id))
        {
            return $"Windows does not allow \"{Id}\" as the name of a folder. Choose another \"id\".";
        }
        if (SlashCommands.FindIn(TypedText) is not null)
        {
            return $"\"{Id}\" is already a command of Crosscode. Choose another \"id\".";
        }
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "\"name\" is empty.";
        }
        if (Allowed.FindProblem() is { } problem)
        {
            return problem;
        }
        if (PluginVersion is not null && !IsUsableVersion(PluginVersion))
        {
            return "\"pluginVersion\" has to look like \"1.2.0\".";
        }
        if (Homepage is not null && WebPage(Homepage) is null)
        {
            return "\"homepage\" has to start with https://.";
        }
        if (Author?.Website is { } website && WebPage(website) is null)
        {
            return "\"author.website\" has to start with https://.";
        }
        foreach (PluginManifestQuestion question in Form ?? [])
        {
            bool hasOptions = question.Options is not null && !question.Options.IsEmpty;
            if (question.Kind == PluginManifestQuestionKind.Choice && !hasOptions)
            {
                return $"the question \"{question.Label}\" is a choice, and a choice needs \"options\".";
            }
        }
        return null;
    }
}

/// <summary>What a plugin may do. Everything that is not in here is refused.</summary>
/// <param name="Files">May read the files of the open project.</param>
/// <param name="Agent">May ask the user's agent a question.</param>
/// <param name="Commands">
/// The commands it may run, by a name that its script uses.
/// A command can have blanks that the script fills in, such as "{version}".
/// </param>
public sealed record PluginPermissions(
    bool? Files = null, bool? Agent = null, ValueMap<string, ValueList<string>>? Commands = null)
{
    public bool CanReadFiles => Files == true;
    public bool CanAskAgent => Agent == true;

    /// <summary>The commands as the user would type them, always in the same order.</summary>
    public ValueList<string> CommandLines
    {
        get
        {
            List<string> lines = [];
            foreach ((_, ValueList<string> words) in SortedCommands)
            {
                lines.Add(PluginCommand.Describe(words));
            }
            return lines.ToValueList();
        }
    }

    private IEnumerable<KeyValuePair<string, ValueList<string>>> SortedCommands =>
        (Commands ?? ValueMap<string, ValueList<string>>.Empty).OrderBy(command => command.Key, StringComparer.Ordinal);

    internal string? FindProblem()
    {
        foreach ((string name, ValueList<string> words) in SortedCommands)
        {
            if (PluginCommand.FindProblem(words) is { } problem)
            {
                return $"the command \"{name}\" {problem}";
            }
        }
        return null;
    }
}

using System.Globalization;
using System.Text.Json;

namespace Crosscode.Core;

/// <summary>Something that a plugin wants to do and that needs the user's permission.</summary>
public abstract record PluginAccess
{
    public sealed record Files : PluginAccess;
    public sealed record Agent : PluginAccess;
    /// <summary>The command as the user would type it, with its blanks.</summary>
    public sealed record Command(string Line) : PluginAccess;
}

/// <summary>
/// Does the work that a plugin's script asks for: reads files, runs commands and asks the agent.
/// Everything is checked here, outside the process of the script.
/// </summary>
public sealed class PluginServices
{
    private static readonly TimeSpan TimeForCommand = TimeSpan.FromMinutes(5);
    private const int MaxOutputCharacters = 1_000_000;

    private readonly PluginPermissions permissions;
    private readonly CodeFolder? folder;
    private readonly PluginData data;
    private readonly AgentChoice? agent;
    private readonly IReadOnlyDictionary<string, string> agentVariables;
    private readonly Func<HarnessKind, IAgent> makeAgent;
    /// <summary>Asks the user about something that plugin.json allows, but the user did not agree to yet.</summary>
    private readonly Func<PluginAccess, Task<bool>> isAccepted;

    private readonly Lock changeLock = new();
    private HashSet<string> knownFiles = [];

    /// <summary>"isAccepted" can be called on any thread.</summary>
    public PluginServices(
        PluginPermissions permissions, string dataId, Storage storage, CodeFolder? folder, AgentChoice? agent,
        Func<PluginAccess, Task<bool>> isAccepted, IReadOnlyDictionary<string, string>? agentVariables = null,
        Func<HarnessKind, IAgent>? makeAgent = null)
    {
        this.permissions = permissions;
        this.folder = folder;
        data = new PluginData(dataId, storage);
        this.agent = agent;
        this.isAccepted = isAccepted;
        this.agentVariables = agentVariables ?? new Dictionary<string, string>();
        this.makeAgent = makeAgent ?? AgentFactory.MakeAgent;
    }

    /// <summary>The names are the ones in PluginScriptLibrary.</summary>
    public async Task<PluginValue> Answer(
        string name, IReadOnlyList<PluginValue> arguments, CancellationToken cancellationToken = default)
    {
        switch (name)
        {
            case "files.list":
                ValueList<string> files = await ListFiles(cancellationToken);
                return new PluginValue.List(files.Select(MakeText).ToValueList());
            case "files.read":
                string path = TextOf(arguments, 0, "the path of a file");
                return MakeText(await ReadFile(path, cancellationToken));
            case "run":
                CommandResult result = await RunCommand(arguments, cancellationToken);
                if (result.ExitCode != 0)
                {
                    throw new CrosscodeError(DescribeFailure(result));
                }
                return MakeText(result.Output.First(MaxOutputCharacters));
            case "tryToRun":
                return DescribeResult(await RunCommand(arguments, cancellationToken));
            case "ask":
                string question = TextOf(arguments, 0, "a question");
                return await AskAgent(question, shape: SecondOf(arguments), cancellationToken);
            case "store.get":
                lock (changeLock)
                {
                    return data.ValueFor(TextOf(arguments, 0, "a name"));
                }
            case "store.set":
                lock (changeLock)
                {
                    data.Set(SecondOf(arguments), TextOf(arguments, 0, "a name"));
                }
                return new PluginValue.Nothing();
            default:
                throw new CrosscodeError($"Crosscode has no call with the name \"{name}\".");
        }
    }

    private static PluginValue MakeText(string text) => new PluginValue.Text(text);

    private static string TextOf(IReadOnlyList<PluginValue> arguments, int index, string what)
    {
        string? text = index < arguments.Count ? arguments[index].AsText : null;
        return text ?? throw new CrosscodeError($"This call needs {what} as text.");
    }

    private static PluginValue SecondOf(IReadOnlyList<PluginValue> arguments)
    {
        return arguments.Count > 1 ? arguments[1] : new PluginValue.Nothing();
    }

    private async Task Check(PluginAccess access, bool isInManifest, string name)
    {
        if (!isInManifest)
        {
            throw new CrosscodeError($"This plugin may not {name}. Add it to \"permissions\" in plugin.json.");
        }
        if (!await isAccepted(access))
        {
            throw new CrosscodeError($"You did not allow the plugin to {name}.");
        }
    }

    // MARK: Files

    private CodeFolder OpenFolder()
    {
        return folder ?? throw new CrosscodeError("This needs a project. Choose one first.");
    }

    private async Task<ValueList<string>> ListFiles(CancellationToken cancellationToken)
    {
        await Check(new PluginAccess.Files(), permissions.CanReadFiles, "read files");
        ValueList<string> files = await OpenFolder().Files(cancellationToken);
        lock (changeLock)
        {
            knownFiles = [.. files];
        }
        return files;
    }

    /// <summary>Only files from the list can be read. Files that git ignores often have passwords in them.</summary>
    private async Task<string> ReadFile(string path, CancellationToken cancellationToken)
    {
        await Check(new PluginAccess.Files(), permissions.CanReadFiles, "read files");
        if (!IsKnown(path))
        {
            // The file may be new.
            await ListFiles(cancellationToken);
        }
        if (!IsKnown(path))
        {
            throw new CrosscodeError($"{path} is not in the list of files of this project.");
        }
        CodeFolder project = OpenFolder();
        // The list comes from git, and a project from the internet can have any path in there.
        PluginFilePath.CheckIsInProject(project.Folder, path);
        return project.Open(path).Text;
    }

    /// <summary>
    /// Upper and lower case count here, also on Windows. Another way to write a path
    /// could be the name of a file that git ignores.
    /// </summary>
    private bool IsKnown(string path)
    {
        lock (changeLock)
        {
            return knownFiles.Contains(path);
        }
    }

    // MARK: Commands

    private async Task<CommandResult> RunCommand(
        IReadOnlyList<PluginValue> arguments, CancellationToken cancellationToken)
    {
        string name = TextOf(arguments, 0, "the name of a command");
        ValueList<string> command = FindCommand(name);
        string description = command.IsEmpty ? name : PluginCommand.Describe(command);
        await Check(new PluginAccess.Command(description), isInManifest: !command.IsEmpty, $"run \"{description}\"");

        ValueList<string> words = PluginCommand.Fill(command, ReadBlanks(SecondOf(arguments)));
        string program = ToolFinder.Shared.PathOf(words[0])
            ?? throw new CrosscodeError($"{words[0]} is not installed on this computer.");
        if (OperatingSystem.IsWindows())
        {
            PluginCommand.CheckForWindows(command, words, program);
        }
        var request = new CommandRequest(program, words.Skip(1).ToList(), OpenFolder().Folder)
        {
            // The shell of Windows, which runs .cmd files, otherwise looks for programs in the project first.
            // A file "node.exe" in a project from the internet would then run instead of the real one.
            ExtraEnvironment = new Dictionary<string, string> { ["NoDefaultCurrentDirectoryInExePath"] = "1" }
        };
        return await RunWithLimit(request, cancellationToken);
    }

    /// <summary>Empty when plugin.json has no such command.</summary>
    private ValueList<string> FindCommand(string name)
    {
        if (permissions.Commands is not null && permissions.Commands.TryGetValue(name, out ValueList<string>? command))
        {
            return command;
        }
        return [];
    }

    private static Dictionary<string, string> ReadBlanks(PluginValue values)
    {
        Dictionary<string, string> blanks = [];
        if (values is PluginValue.Fields fields)
        {
            foreach ((string blank, PluginValue value) in fields.Values)
            {
                blanks[blank] = CommandText(value, blank);
            }
        }
        return blanks;
    }

    private static string CommandText(PluginValue value, string blank)
    {
        return value switch
        {
            PluginValue.Text text => text.Value,
            // The user's own language could write a comma in a number, and programs don't expect that.
            PluginValue.Number number => number.Value.ToString(CultureInfo.InvariantCulture),
            _ => throw new CrosscodeError($"The value for \"{blank}\" has to be a text or a number.")
        };
    }

    private static async Task<CommandResult> RunWithLimit(CommandRequest request, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeForCommand);
        try
        {
            return await CommandRunner.Run(request, cancellationToken: limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CrosscodeError($"The command took more than {TimeForCommand.TotalMinutes} minutes.");
        }
    }

    private static PluginValue DescribeResult(CommandResult result)
    {
        var fields = new Dictionary<string, PluginValue>
        {
            ["worked"] = new PluginValue.YesOrNo(result.ExitCode == 0),
            ["output"] = MakeText(result.Output.First(MaxOutputCharacters)),
            ["problem"] = MakeText(result.ErrorOutput.First(MaxOutputCharacters))
        };
        return new PluginValue.Fields(fields.ToValueMap());
    }

    private static string DescribeFailure(CommandResult result)
    {
        const int maxCharacters = 600;
        string output = result.ErrorOutput.Trim();
        if (output == "")
        {
            output = result.Output.Trim();
        }
        if (output == "")
        {
            return $"The command failed with exit code {result.ExitCode}.";
        }
        return "The command failed: " + output.Last(maxCharacters);
    }

    // MARK: Agent

    private async Task<PluginValue> AskAgent(string question, PluginValue shape, CancellationToken cancellationToken)
    {
        await Check(new PluginAccess.Agent(), permissions.CanAskAgent, "ask your agent");
        if (agent is null)
        {
            throw new CrosscodeError("Set up an agent first.");
        }
        bool wantsText = shape is PluginValue.Nothing;
        string schema = PluginAnswerShape.SchemaFor(wantsText ? PluginAnswerShape.OnlyText : shape);
        // The plugin puts what the agent needs in its question.
        string folderWithoutProject = Path.GetTempPath();
        var turn = new AgentTurn(
            question, schema, CanEditFiles: false, folderWithoutProject, agent.ModelId, SessionId: null)
        {
            ExtraEnvironment = agentVariables.ToValueMap(),
            IsQuickQuestion = true
        };
        AgentReply reply = await makeAgent(agent.Harness).Run(turn, _ => { }, cancellationToken);
        PluginValue answer = ReadAnswer(reply.Answer);
        if (wantsText && answer is PluginValue.Fields fields)
        {
            return fields.Values.GetValueOrDefault(PluginAnswerShape.TextAnswerName, MakeText(""));
        }
        return answer;
    }

    private static PluginValue ReadAnswer(byte[] answer)
    {
        try
        {
            return JsonSerializer.Deserialize<PluginValue>(answer, PluginValue.JsonOptions)!;
        }
        catch (JsonException)
        {
            throw new CrosscodeError("Your agent gave an answer that Crosscode can't read. Try again.");
        }
    }
}

/// <summary>Describes to an agent what its answer has to look like.</summary>
internal static class PluginAnswerShape
{
    public const string TextAnswerName = "answer";

    /// <summary>For a question without a shape. The agent still needs an object to put its text in.</summary>
    public static readonly PluginValue OnlyText = MakeFields((TextAnswerName, new PluginValue.Text("string")));

    /// <summary>
    /// Turns the short form that plugins use into JSON Schema, a standard way to describe JSON data.
    /// Example of the short form: { title: "string", files: ["string"], isSafe: "boolean" }
    /// </summary>
    public static string SchemaFor(PluginValue shape)
    {
        if (shape is not PluginValue.Fields)
        {
            throw new CrosscodeError("The shape of an answer has to be an object, such as { notes: \"string\" }.");
        }
        return Describe(shape).Json();
    }

    private static PluginValue Describe(PluginValue shape)
    {
        return shape switch
        {
            PluginValue.Text kind => DescribeKind(kind.Value),
            PluginValue.List list => DescribeList(list.Values),
            PluginValue.Fields fields => DescribeFields(fields.Values),
            _ => throw new CrosscodeError("The shape of an answer can only have texts, lists and objects in it.")
        };
    }

    private static PluginValue DescribeKind(string kind)
    {
        if (kind is not ("string" or "number" or "boolean"))
        {
            throw new CrosscodeError($"\"{kind}\" is not a kind of answer. Use \"string\", \"number\" or \"boolean\".");
        }
        return MakeFields(("type", new PluginValue.Text(kind)));
    }

    private static PluginValue DescribeList(ValueList<PluginValue> shapes)
    {
        if (shapes.Count != 1)
        {
            throw new CrosscodeError("A list in the shape of an answer needs one example, such as [\"string\"].");
        }
        return MakeFields(("type", new PluginValue.Text("array")), ("items", Describe(shapes[0])));
    }

    private static PluginValue DescribeFields(ValueMap<string, PluginValue> shapes)
    {
        Dictionary<string, PluginValue> properties = [];
        List<PluginValue> required = [];
        foreach (string name in shapes.Keys.Order(StringComparer.Ordinal))
        {
            properties[name] = Describe(shapes[name]);
            required.Add(new PluginValue.Text(name));
        }
        return MakeFields(
            ("type", new PluginValue.Text("object")),
            ("properties", new PluginValue.Fields(properties.ToValueMap())),
            ("required", new PluginValue.List(required.ToValueList())),
            ("additionalProperties", new PluginValue.YesOrNo(false)));
    }

    private static PluginValue MakeFields(params (string Name, PluginValue Value)[] fields)
    {
        return new PluginValue.Fields(fields.ToDictionary(field => field.Name, field => field.Value).ToValueMap());
    }
}

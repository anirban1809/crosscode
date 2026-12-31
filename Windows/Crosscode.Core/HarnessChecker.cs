using System.Globalization;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// Finds out which harnesses are installed and which models each one offers.
/// It asks the programs themselves, so the lists match the user's own account.
/// None of these questions uses up the user's plan.
/// </summary>
public static class HarnessChecker
{
    private static readonly TimeSpan TimeToWaitForModels = TimeSpan.FromSeconds(20);

    /// <summary>Starts Claude Code for questions about itself, without saving a conversation.</summary>
    internal static readonly ValueList<string> ClaudeArguments =
    [
        "--print", "--input-format", "stream-json", "--output-format", "stream-json",
        "--verbose", "--no-session-persistence"
    ];

    /// <summary>Claude Code answers this with its models and commands.</summary>
    internal const string ClaudeGreeting =
        """{"type":"control_request","request_id":"hello","request":{"subtype":"initialize"}}""";

    /// <summary>Codex only answers questions after these.</summary>
    internal static readonly ValueList<string> CodexGreeting =
    [
        """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"crosscode","title":"Crosscode","version":"0.1"}}}""",
        """{"method":"initialized"}"""
    ];

    /// <summary>Grok only says in words whether someone is signed in.</summary>
    private const string GrokSignedOutText = "not authenticated";

    public static async Task<HarnessInfo> Check(HarnessKind kind, CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(kind.CommandName());
        if (program is null)
        {
            return new HarnessInfo(kind, new HarnessInfoStatus.NotInstalled());
        }
        try
        {
            return await CheckProgram(kind, program, cancellationToken);
        }
        catch (CrosscodeError error)
        {
            return new HarnessInfo(kind, new HarnessInfoStatus.Unavailable(error.Message));
        }
    }

    private static Task<HarnessInfo> CheckProgram(
        HarnessKind kind, string program, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case HarnessKind.ClaudeCode: return CheckClaudeCode(program, cancellationToken);
            case HarnessKind.Codex: return CheckCodex(program, cancellationToken);
            case HarnessKind.Antigravity: return CheckAntigravity(program, cancellationToken);
            case HarnessKind.OpenCode: return CheckOpenCode(program, cancellationToken);
            case HarnessKind.GrokBuild: return CheckGrok(program, cancellationToken);
            case HarnessKind.MuseCode: return CheckMuse(program, cancellationToken);
            case HarnessKind.Kiro: return CheckKiro(program, cancellationToken);
            case HarnessKind.OpenRouter: return CheckOpenRouter(cancellationToken);
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>An agent without models is often one that nobody is signed in to.</summary>
    private static async Task<HarnessInfo> MakeInfo(
        HarnessKind kind, string program, ValueList<AgentModel> models, ValueList<UsageLimit> limits,
        CancellationToken cancellationToken)
    {
        if (!models.IsEmpty)
        {
            return new HarnessInfo(kind, new HarnessInfoStatus.Ready()) { Models = models, Limits = limits };
        }
        if (await AgentLogin.IsSignedOut(kind, program, cancellationToken))
        {
            return new HarnessInfo(kind, new HarnessInfoStatus.SignInNeeded());
        }
        string reason = $"Did not list its models. Run \"{kind.CommandName()}\" in Terminal to check it.";
        return new HarnessInfo(kind, new HarnessInfoStatus.Unavailable(reason));
    }

    // Claude Code

    private static async Task<HarnessInfo> CheckClaudeCode(string program, CancellationToken cancellationToken)
    {
        string answer = await FindLine(
            program, ClaudeArguments, [ClaudeGreeting],
            line => Json.ReadObject(line).Text("type") == "control_response", cancellationToken);
        return await MakeInfo(HarnessKind.ClaudeCode, program, ReadClaudeModels(answer), [], cancellationToken);
    }

    internal static ValueList<AgentModel> ReadClaudeModels(string line)
    {
        JsonObject? answer = Json.ReadObject(line).Object("response").Object("response");
        List<JsonObject> entries = answer.Objects("models");

        List<AgentModel> models = [];
        foreach (JsonObject entry in entries)
        {
            string? id = entry.Text("value");
            string? name = entry.Text("displayName");
            if (id is null || name is null)
            {
                continue;
            }
            string shortName = ShortClaudeName(name, entry.Text("resolvedModel"), entries);
            models.Add(new AgentModel(
                id, name, shortName, entry.Text("description") ?? "", IsDefault: id == "default",
                IsOlder: entry.Flag("overflow") ?? false)
            {
                EffortLevels = MakeLevels(entry.Texts("supportedEffortLevels"))
            });
        }
        return models.ToValueList();
    }

    private static ValueList<EffortLevel> MakeLevels(List<string> names)
    {
        return names.Select(name => new EffortLevel(name)).ToValueList();
    }

    /// <summary>
    /// The first entry is called "Default (recommended)", which does not say which
    /// model it is. Another entry points to the same model and has its real name.
    /// </summary>
    private static string ShortClaudeName(string name, string? resolvedId, List<JsonObject> entries)
    {
        const string defaultName = "Default";
        if (resolvedId is null || !name.StartsWith(defaultName, StringComparison.Ordinal))
        {
            return name;
        }
        foreach (JsonObject entry in entries)
        {
            string otherName = entry.Text("displayName") ?? "";
            bool isSameModel = entry.Text("resolvedModel") == resolvedId;
            bool hasRealName = otherName.Length > 0 && !otherName.StartsWith(defaultName, StringComparison.Ordinal);
            if (isSameModel && hasRealName)
            {
                return otherName;
            }
        }
        return name;
    }

    // Codex

    private static async Task<HarnessInfo> CheckCodex(string program, CancellationToken cancellationToken)
    {
        const int modelListId = 2;
        const int usageId = 3;
        string[] messages =
        [
            .. CodexGreeting,
            """{"id":2,"method":"model/list","params":{}}""",
            """{"id":3,"method":"account/rateLimits/read"}"""
        ];
        // The lines arrive one after another, so nothing else changes these at the same time.
        string? modelAnswer = null;
        string? usageAnswer = null;
        var request = new CommandRequest(program, ["app-server"], Path.GetTempPath());
        await CommandRunner.Converse(request, messages, TimeToWaitForModels, line =>
        {
            int? id = Json.ReadObject(line).Whole("id");
            if (id == modelListId)
            {
                modelAnswer = line;
            }
            else if (id == usageId)
            {
                usageAnswer = line;
            }
            return modelAnswer is not null && usageAnswer is not null;
        }, cancellationToken);

        ValueList<AgentModel> models = ReadCodexModels(modelAnswer ?? "");
        ValueList<UsageLimit> limits = UsageLimit.ReadCodex(usageAnswer ?? "");
        return await MakeInfo(HarnessKind.Codex, program, models, limits, cancellationToken);
    }

    internal static ValueList<AgentModel> ReadCodexModels(string line)
    {
        List<AgentModel> models = [];
        foreach (JsonObject entry in Json.ReadObject(line).Object("result").Objects("data"))
        {
            string? id = entry.Text("id");
            bool isHidden = entry.Flag("hidden") ?? false;
            if (id is null || isHidden)
            {
                continue;
            }
            string name = entry.Text("displayName") ?? id;
            models.Add(new AgentModel(
                id, name, ShortName: name, entry.Text("description") ?? "",
                IsDefault: entry.Flag("isDefault") ?? false, IsOlder: false)
            {
                EffortLevels = MakeLevels(ReadTexts(entry.Objects("supportedReasoningEfforts"), "reasoningEffort"))
            });
        }
        return models.ToValueList();
    }

    /// <summary>One text from each object. Leaves out the objects that don't have it.</summary>
    private static List<string> ReadTexts(List<JsonObject> entries, string name)
    {
        List<string> texts = [];
        foreach (JsonObject entry in entries)
        {
            if (entry.Text(name) is { } text)
            {
                texts.Add(text);
            }
        }
        return texts;
    }

    // OpenRouter

    private static async Task<HarnessInfo> CheckOpenRouter(CancellationToken cancellationToken)
    {
        string? key = OpenRouterKey.Shared.Read();
        if (key is null)
        {
            return new HarnessInfo(HarnessKind.OpenRouter, new HarnessInfoStatus.SignInNeeded());
        }
        ValueList<AgentModel> models = await new OpenRouterModels().Load(key, cancellationToken);
        OpenRouterModelLimits.Shared.Remember(models);
        return new HarnessInfo(HarnessKind.OpenRouter, new HarnessInfoStatus.Ready()) { Models = models };
    }

    // Antigravity

    private static async Task<HarnessInfo> CheckAntigravity(string program, CancellationToken cancellationToken)
    {
        // Each question takes a few seconds, so ask both at the same time.
        Task<string> modelAnswer = ReadOutput(program, ["models"], cancellationToken);
        Task<string> usageAnswer = ReadUsage(program, cancellationToken);
        await Task.WhenAll(modelAnswer, usageAnswer);
        ValueList<AgentModel> models = ReadAntigravityModels(await modelAnswer);
        ValueList<UsageLimit> limits = UsageLimit.ReadAntigravity(await usageAnswer);
        return await MakeInfo(HarnessKind.Antigravity, program, models, limits, cancellationToken);
    }

    /// <summary>
    /// The models work without this, so a missing answer only means that no usage is shown.
    /// </summary>
    private static async Task<string> ReadUsage(string program, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadOutput(program, ["usage", "--json"], cancellationToken);
        }
        catch (CrosscodeError)
        {
            return "";
        }
    }

    // OpenCode

    private static async Task<HarnessInfo> CheckOpenCode(string program, CancellationToken cancellationToken)
    {
        // Without "--standalone", this leaves a program running in the background.
        string output = await ReadOutput(program, ["--standalone", "models"], cancellationToken);
        return await MakeInfo(HarnessKind.OpenCode, program, ReadOpenCodeModels(output), [], cancellationToken);
    }

    /// <summary>
    /// Reads lines such as "opencode/big-pickle": the company that runs the model, and its name there.
    /// </summary>
    internal static ValueList<AgentModel> ReadOpenCodeModels(string output)
    {
        List<AgentModel> models = [];
        foreach (string line in output.Lines())
        {
            string id = line.Trim();
            int slash = id.IndexOf('/');
            if (slash < 0 || id.Contains(' '))
            {
                // Anything else is a message, not a model.
                continue;
            }
            string company = id[..slash];
            string name = id[(slash + 1)..];
            models.Add(new AgentModel(
                id, name, ShortName: name, $"From {company}", IsDefault: models.Count == 0, IsOlder: false));
        }
        return models.ToValueList();
    }

    // Grok Build

    private static async Task<HarnessInfo> CheckGrok(string program, CancellationToken cancellationToken)
    {
        // Each question starts the program again, so ask both at the same time.
        Task<string> signInAnswer = ReadOutput(program, ["models"], cancellationToken);
        Task<string> modelAnswer = AskGrokForModels(program, cancellationToken);
        await Task.WhenAll(signInAnswer, modelAnswer);
        if ((await signInAnswer).Contains(GrokSignedOutText, StringComparison.Ordinal))
        {
            return new HarnessInfo(HarnessKind.GrokBuild, new HarnessInfoStatus.SignInNeeded());
        }
        ValueList<AgentModel> models = ReadGrokModels(await modelAnswer);
        return await MakeInfo(HarnessKind.GrokBuild, program, models, [], cancellationToken);
    }

    private static Task<string> AskGrokForModels(string program, CancellationToken cancellationToken)
    {
        const string greeting =
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":1,"clientCapabilities":{}}}""";
        return FindLine(
            program, ["agent", "--no-leader", "stdio"], [greeting],
            line => Json.ReadObject(line)?["result"] is not null, cancellationToken);
    }

    internal static ValueList<AgentModel> ReadGrokModels(string line)
    {
        JsonObject? modelState = Json.ReadObject(line).Object("result").Object("_meta").Object("modelState");
        string? defaultId = modelState.Text("currentModelId");

        List<AgentModel> models = [];
        foreach (JsonObject entry in modelState.Objects("availableModels"))
        {
            string? id = entry.Text("modelId");
            if (id is null)
            {
                continue;
            }
            string name = entry.Text("name") ?? id;
            List<string> effortNames = ReadTexts(entry.Object("_meta").Objects("reasoningEfforts"), "id");
            models.Add(new AgentModel(
                id, name, ShortName: name, entry.Text("description") ?? "", IsDefault: id == defaultId, IsOlder: false)
            {
                EffortLevels = EffortLevel.Sort(MakeLevels(effortNames))
            });
        }
        return models.ToValueList();
    }

    // Muse Code

    private static async Task<HarnessInfo> CheckMuse(string program, CancellationToken cancellationToken)
    {
        string output = await ReadOutput(program, ["exec", "--list-models"], cancellationToken);
        return await MakeInfo(HarnessKind.MuseCode, program, ReadMuseModels(output), [], cancellationToken);
    }

    /// <summary>
    /// Reads one id on each line. Muse Code does not say here which effort levels a model has.
    /// </summary>
    internal static ValueList<AgentModel> ReadMuseModels(string output)
    {
        List<AgentModel> models = [];
        foreach (string line in output.Lines())
        {
            string id = line.Trim();
            if (id.Length == 0 || id.Contains(' '))
            {
                // Anything else is a message, not a model.
                continue;
            }
            models.Add(new AgentModel(id, id, id, Details: "", IsDefault: models.Count == 0, IsOlder: false));
        }
        return models.ToValueList();
    }

    // Kiro

    private static async Task<HarnessInfo> CheckKiro(string program, CancellationToken cancellationToken)
    {
        string output = await ReadOutput(
            program, ["chat", "--list-models", "--format", "json"], cancellationToken);
        return await MakeInfo(HarnessKind.Kiro, program, ReadKiroModels(output), [], cancellationToken);
    }

    internal static ValueList<AgentModel> ReadKiroModels(string output)
    {
        JsonObject? answer = Json.ReadObject(output);
        string? defaultId = answer.Text("default_model");

        List<AgentModel> models = [];
        foreach (JsonObject entry in answer.Objects("models"))
        {
            string? id = entry.Text("model_id");
            if (id is null)
            {
                continue;
            }
            string name = entry.Text("model_name") ?? id;
            string details = entry.Text("description") ?? "";
            if (entry.Number("rate_multiplier") is { } price)
            {
                // Some models use up the credits of the plan much faster than others.
                string priceText = price.ToString("0.###", CultureInfo.InvariantCulture) + "x credits";
                details = details.Length == 0 ? priceText : $"{details} \u00B7 {priceText}";
            }
            models.Add(new AgentModel(id, name, name, details, IsDefault: id == defaultId, IsOlder: false)
            {
                EffortLevels = ReadKiroEffortLevels(entry)
            });
        }
        return models.ToValueList();
    }

    /// <summary>
    /// Kiro describes what else a model accepts as a JSON Schema. Each company has its own name for the effort.
    /// </summary>
    private static ValueList<EffortLevel> ReadKiroEffortLevels(JsonObject entry)
    {
        JsonObject? fields = entry.Object("additional_fields").Object("properties");
        foreach (string groupName in new[] { "output_config", "reasoning" })
        {
            JsonObject? effort = fields.Object(groupName).Object("properties").Object("effort");
            List<string> names = effort.Texts("enum");
            if (names.Count > 0)
            {
                return EffortLevel.Sort(names.Select(name => new EffortLevel(name)).ToList());
            }
        }
        return [];
    }

    // Asking a program

    /// <summary>The first line that fits. Empty when the program did not print one in time.</summary>
    private static async Task<string> FindLine(
        string program, IReadOnlyList<string> arguments, IReadOnlyList<string> messages, Func<string, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        string answer = "";
        var request = new CommandRequest(program, arguments, Path.GetTempPath());
        await CommandRunner.Converse(request, messages, TimeToWaitForModels, line =>
        {
            if (answer.Length > 0 || !isAnswer(line))
            {
                return false;
            }
            answer = line;
            return true;
        }, cancellationToken);
        return answer;
    }

    /// <summary>Everything a program prints, or what it printed until the time was up.</summary>
    private static async Task<string> ReadOutput(
        string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // The lines arrive on another thread, so a lock protects them.
        var changeLock = new Lock();
        List<string> lines = [];
        var request = new CommandRequest(program, arguments, Path.GetTempPath());
        await CommandRunner.Converse(request, [], TimeToWaitForModels, line =>
        {
            lock (changeLock)
            {
                lines.Add(line);
            }
            return false;
        }, cancellationToken);
        lock (changeLock)
        {
            return string.Join("\n", lines);
        }
    }

    /// <summary>
    /// Antigravity lists each effort level as a model of its own, with a tab between id and name:
    ///
    ///     gemini-helium-high    Gemini Helium (High)
    ///     gemini-helium-low     Gemini Helium (Low)
    ///
    /// This makes one model of those, with two effort levels.
    /// </summary>
    internal static ValueList<AgentModel> ReadAntigravityModels(string output)
    {
        List<AgentModel> models = [];
        foreach (string line in output.Lines())
        {
            string[] columns = line.Split('\t');
            if (columns.Length != 2)
            {
                // Lines such as "Fetching available models..."
                continue;
            }
            string id = columns[0].Trim();
            string name = columns[1].Trim();
            EffortLevel? level = EffortLevel.AntigravityLevels.FirstOrDefault(
                level => id.EndsWith("-" + level.Id, StringComparison.Ordinal));
            if (level is not null)
            {
                id = id[..^(level.Id.Length + 1)];
                name = WithoutLastBracket(name);
            }
            ValueList<EffortLevel> levels = level is null ? [] : [level];

            int index = models.FindIndex(model => model.Id == id);
            if (index >= 0)
            {
                ValueList<EffortLevel> allLevels = models[index].EffortLevels.AddingAll(levels);
                models[index] = models[index] with
                {
                    EffortLevels = EffortLevel.AntigravityLevels.Where(allLevels.Contains).ToValueList()
                };
                continue;
            }
            // The first one in the list is what Antigravity itself uses.
            bool isDefault = models.Count == 0;
            models.Add(new AgentModel(id, name, ShortName: name, Details: "", isDefault, IsOlder: false)
            {
                EffortLevels = levels
            });
        }
        return models.ToValueList();
    }

    /// <summary>"Gemini Helium (High)" becomes "Gemini Helium".</summary>
    private static string WithoutLastBracket(string name)
    {
        int bracket = name.LastIndexOf(" (", StringComparison.Ordinal);
        return bracket < 0 ? name : name[..bracket];
    }
}

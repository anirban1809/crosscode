using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>How to start Kiro, and what is special about it.</summary>
internal sealed class KiroRules : IAcpProgram
{
    private const string PlanTool = "Switch to Execution";
    private const string WriteTool = "Write File";

    public HarnessKind Harness => HarnessKind.Kiro;
    public HarnessKind? HarnessToSignIn => HarnessKind.Kiro;
    public bool HasModesForFewerQuestions => false;
    public string CommandField => "command";
    public string SummaryField => "description";
    public bool StartsWithoutAskingAboutPlan => true;
    public string? SignInMethodWhenSignedOut => "kiro-login";
    /// <summary>Usually less than a second, but the models come from the internet.</summary>
    public TimeSpan TimeToWaitForModels { get; init; } = TimeSpan.FromSeconds(20);

    public string? ModeId(PermissionMode mode)
    {
        // In "vibe", Kiro asks about everything, and Crosscode gives the answers that the mode promises.
        return mode == PermissionMode.Plan ? "plan" : "vibe";
    }

    public IReadOnlyList<string> Arguments(ChatTurn turn, PermissionMode mode)
    {
        // The user's own settings can name an older engine, which has other modes.
        return ["acp", "--agent-engine", "v3"];
    }

    /// <summary>
    /// Until its models are loaded, Kiro offers none, or only the one that an earlier conversation used.
    /// Only loaded models have details, such as their price.
    /// </summary>
    public bool HasLoadedModels(IReadOnlyList<JsonObject> settings)
    {
        JsonObject? modelSetting = settings.FirstOrDefault(setting => setting.Text("category") == "model");
        List<JsonObject> models = modelSetting.Objects("options");
        return models.Any(model => model["_meta"] is not null);
    }

    /// <summary>
    /// The user may have told Kiro earlier to always allow edits, and then it does not ask about them.
    /// Without its autopilot, it still asks Crosscode about the changed files, and takes them back when refused.
    /// </summary>
    public IReadOnlyList<AcpSetting> Settings(PermissionMode mode, bool canEditFiles)
    {
        bool mayEdit = canEditFiles && mode != PermissionMode.Plan;
        return [new AcpSetting("autopilot", mayEdit ? "on" : "off")];
    }

    public bool IsAboutChangedFiles(JsonObject? question)
    {
        return question.Object("_meta").Object("kiro").Text("type") == "turn_approval";
    }

    public string? ReadPlan(AcpToolCall toolCall)
    {
        return toolCall.Title == PlanTool ? toolCall.Input.Text("plan") : null;
    }

    /// <summary>
    /// Kiro only describes the change itself after it has made it. Before that, the text is in the input of the tool.
    /// </summary>
    public AcpFileChange? ReadFileChange(AcpToolCall toolCall)
    {
        JsonObject input = toolCall.Input;
        if (toolCall.Title == WriteTool && input.Text("text") is { } writtenText)
        {
            return new AcpFileChange(toolCall.FilePath, OldText: "", writtenText);
        }
        string? oldText = input.Text("oldStr");
        string? newText = input.Text("newStr");
        bool replacesAll = input.Flag("replace_all") ?? false;
        if (string.IsNullOrEmpty(oldText) || newText is null || replacesAll)
        {
            // Crosscode then shows everything that is in the input.
            return null;
        }
        return new AcpFileChange(toolCall.FilePath, oldText, newText);
    }
}

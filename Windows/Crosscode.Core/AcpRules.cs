using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>A setting that only one agent has.</summary>
internal sealed record AcpSetting(string Id, string Value);

/// <summary>
/// What is special about one agent that speaks ACP. This stands for Agent Client Protocol,
/// a common way for apps to talk to coding agents.
///
/// AcpConversation does everything that these agents have in common. To support another agent,
/// write its rules, start its program, and pass both to AcpConversation.Run.
///
/// Most agents have nothing special in the places that already have an answer here.
/// </summary>
internal interface IAcpRules
{
    /// <summary>For messages to the user.</summary>
    string AgentName { get; }

    /// <summary>
    /// The agent to sign in to when the program says that nobody is. Null when Crosscode can't help with that.
    /// </summary>
    HarnessKind? HarnessToSignIn { get; }

    /// <summary>
    /// True when the program itself knows "Accept edits" and "Bypass permissions".
    /// When false, it asks about everything, and Crosscode gives the answers that the mode promises.
    /// </summary>
    bool HasModesForFewerQuestions { get; }

    /// <summary>Where the details of a tool have the command. The protocol leaves this name to each agent.</summary>
    string CommandField { get; }

    /// <summary>Where the details of a tool have a short description of it.</summary>
    string SummaryField { get; }

    /// <summary>The agent's own name for a mode. Null leaves the agent in the mode it starts in.</summary>
    string? ModeId(PermissionMode mode);

    /// <summary>
    /// The text of the plan, when the agent uses this tool to hand one over. Null for all other tools.
    /// </summary>
    string? ReadPlan(AcpToolCall toolCall) => null;

    /// <summary>
    /// The text of the plan, for agents that hand it over with a request of their own.
    /// Empty when the agent wrote no plan. Null for all other requests.
    /// </summary>
    string? ReadPlanFromRequest(string method, JsonObject? parameters) => null;

    /// <summary>True for a tool that only hands over the plan, which the user sees in another way.</summary>
    bool IsPlanTool(AcpToolCall toolCall) => false;

    /// <summary>What to tell the agent before the user's message. Null when the mode itself says enough.</summary>
    string? Instruction(PermissionMode mode) => null;

    /// <summary>
    /// The ways to sign in that use what the program has already saved, with the best one first.
    /// Crosscode uses one of these when the agent offers it. The others would ask the user for something.
    /// </summary>
    IReadOnlyList<string> SavedSignInMethods => [];

    /// <summary>True when the agent can change its mode, but does not say so.</summary>
    bool HidesItsModes => false;

    /// <summary>
    /// A way to sign in that the agent only offers when nobody is signed in.
    /// Null when the agent says that in another way.
    /// </summary>
    string? SignInMethodWhenSignedOut => null;

    /// <summary>
    /// True when the agent starts with the work right after it hands over its plan.
    /// Crosscode then stops it, and asks the user first.
    /// </summary>
    bool StartsWithoutAskingAboutPlan => false;

    /// <summary>
    /// How long to wait for the models of an agent that can open a conversation before it knows them.
    /// </summary>
    TimeSpan TimeToWaitForModels => TimeSpan.Zero;

    /// <summary>
    /// False when the agent still has to load its models. It then sends its settings again later.
    /// </summary>
    bool HasLoadedModels(IReadOnlyList<JsonObject> settings) => true;

    /// <summary>More settings to change before the message, besides the model, the effort and the mode.</summary>
    IReadOnlyList<AcpSetting> Settings(PermissionMode mode, bool canEditFiles) => [];

    /// <summary>True for a question about files that the agent has already changed, instead of about a tool.</summary>
    bool IsAboutChangedFiles(JsonObject? question) => false;

    /// <summary>The change that the agent asks about. Null when it is not exactly one, or not known.</summary>
    AcpFileChange? ReadFileChange(AcpToolCall toolCall)
    {
        List<AcpFileChange> changes = toolCall.FileChanges;
        return changes.Count == 1 ? changes[0] : null;
    }
}

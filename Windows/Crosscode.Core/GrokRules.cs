using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>How to start Grok Build, and what is special about it.</summary>
internal sealed class GrokRules : IAcpProgram
{
    private const string PlanRequest = "_x.ai/exit_plan_mode";
    private const string PlanTool = "exit_plan_mode";

    public HarnessKind Harness => HarnessKind.GrokBuild;
    public HarnessKind? HarnessToSignIn => HarnessKind.GrokBuild;
    /// <summary>Grok has these modes, but not when it runs as a server.</summary>
    public bool HasModesForFewerQuestions => false;
    public string CommandField => "command";
    public string SummaryField => "description";
    /// <summary>The sign-in of the user, or else the key in the session's environment.</summary>
    public IReadOnlyList<string> SavedSignInMethods => ["cached_token", "xai.api_key"];
    public bool HidesItsModes => true;

    public string? ModeId(PermissionMode mode)
    {
        switch (mode)
        {
            case PermissionMode.Plan: return "plan";
            // Only the program's own option starts this one.
            case PermissionMode.Auto: return null;
            // Grok then asks about everything, and Crosscode gives the answers that the mode promises.
            default: return "default";
        }
    }

    public IReadOnlyList<string> Arguments(ChatTurn turn, PermissionMode mode)
    {
        return [
            // Without this option, the mode in the user's own settings would count.
            "--permission-mode", PermissionModeName(mode), "agent",
            // Other windows of Grok can share one program, which keeps its own mode.
            "--no-leader", "stdio"
        ];
    }

    private static string PermissionModeName(PermissionMode mode)
    {
        switch (mode)
        {
            case PermissionMode.Plan: return "plan";
            case PermissionMode.Auto: return "auto";
            default: return "default";
        }
    }

    public string? ReadPlanFromRequest(string method, JsonObject? parameters)
    {
        if (method != PlanRequest)
        {
            return null;
        }
        return parameters.Text("planContent") ?? "";
    }

    public bool IsPlanTool(AcpToolCall toolCall)
    {
        return toolCall.Title == PlanTool || toolCall.Input.Text("variant") == "ExitPlanMode";
    }
}

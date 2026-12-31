using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>What is special about Antigravity when Crosscode talks to it as a server.</summary>
internal sealed class AntigravityRules : IAcpRules
{
    public string AgentName => HarnessKind.Antigravity.Name();
    public HarnessKind? HarnessToSignIn => HarnessKind.Antigravity;
    public bool HasModesForFewerQuestions => true;
    public string CommandField => "CommandLine";
    public string SummaryField => "toolSummary";

    public string? ModeId(PermissionMode mode)
    {
        switch (mode)
        {
            case PermissionMode.Plan: return "plan";
            case PermissionMode.AcceptEdits: return "accept-edits";
            case PermissionMode.Auto: return "auto";
            // For "Don't ask", the server asks and Crosscode refuses.
            // "Bypass permissions" is an option of the program, and this mode does not change that.
            default: return "default";
        }
    }

    /// <summary>Documents for the user, such as a plan, come with a description. Files of the project do not.</summary>
    public string? ReadPlan(AcpToolCall toolCall)
    {
        JsonObject? description = toolCall.Input.Object("ArtifactMetadata");
        if (description.Flag("UserFacing") != true)
        {
            return null;
        }
        string? plan = toolCall.Input.Text("Content");
        return string.IsNullOrEmpty(plan) ? null : plan;
    }
}

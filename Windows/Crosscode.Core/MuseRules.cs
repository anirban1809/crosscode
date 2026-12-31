namespace Crosscode.Core;

/// <summary>
/// How to start Muse Code, and what is special about it.
///
/// Muse Code edits files in its folder without asking, in every mode. So Crosscode turns editing off
/// when the user's mode does not allow it.
/// </summary>
internal sealed class MuseRules : IAcpProgram
{
    public HarnessKind Harness => HarnessKind.MuseCode;
    public HarnessKind? HarnessToSignIn => HarnessKind.MuseCode;
    public bool HasModesForFewerQuestions => true;
    public string CommandField => "command";
    public string SummaryField => "description";

    public string? ModeId(PermissionMode mode)
    {
        switch (mode)
        {
            case PermissionMode.Auto: return "onRequest";
            case PermissionMode.DontAsk: return "denyUnmatched";
            case PermissionMode.BypassPermissions: return "allowAll";
            default: return "promptUnmatched";
        }
    }

    public IReadOnlyList<string> Arguments(ChatTurn turn, PermissionMode mode)
    {
        // Crosscode can't show the questions of the tool that this leaves out.
        List<string> arguments = ["acp", "--disable-request-user-input"];
        if (turn.ModelId is not null)
        {
            arguments.AddRange(["--model", turn.ModelId]);
        }
        bool canOnlyRead = mode is PermissionMode.Plan or PermissionMode.DontAsk;
        if (canOnlyRead || !turn.CanEditFiles)
        {
            arguments.Add("--disable-write");
        }
        if (mode == PermissionMode.BypassPermissions)
        {
            arguments.Add("--disable-sandbox");
        }
        return arguments;
    }

    public IReadOnlyDictionary<string, string> Environment(PermissionMode mode)
    {
        if (mode == PermissionMode.Auto)
        {
            return new Dictionary<string, string>();
        }
        // By default, a model answers the questions about permission. This lets the user answer them.
        return new Dictionary<string, string> { ["MUSE_DISABLE_APPROVAL_JUDGE"] = "1" };
    }

    /// <summary>Muse Code has no plan mode of its own.</summary>
    public string? Instruction(PermissionMode mode)
    {
        return mode == PermissionMode.Plan ? CodexAgent.RequestToPlan : null;
    }
}

namespace Crosscode.Core;

/// <summary>
/// What an agent may do without asking the user first.
/// The names are the ones that Claude Code uses for its "--permission-mode" option.
/// </summary>
public enum PermissionMode
{
    Plan,
    Manual,
    AcceptEdits,
    Auto,
    DontAsk,
    BypassPermissions
}

public static class PermissionModes
{
    public static readonly ValueList<PermissionMode> All =
    [
        PermissionMode.Plan, PermissionMode.Manual, PermissionMode.AcceptEdits, PermissionMode.Auto,
        PermissionMode.DontAsk, PermissionMode.BypassPermissions
    ];

    /// <summary>Used until the user chooses something else.</summary>
    public const PermissionMode Standard = PermissionMode.AcceptEdits;

    /// <summary>The name that Claude Code uses, which is also the one in saved files.</summary>
    public static string RawValue(this PermissionMode mode) => mode switch
    {
        PermissionMode.Plan => "plan",
        PermissionMode.Manual => "manual",
        PermissionMode.AcceptEdits => "acceptEdits",
        PermissionMode.Auto => "auto",
        PermissionMode.DontAsk => "dontAsk",
        PermissionMode.BypassPermissions => "bypassPermissions",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Label(this PermissionMode mode) => mode switch
    {
        PermissionMode.Plan => "Plan",
        PermissionMode.Manual => "Manual",
        PermissionMode.AcceptEdits => "Accept edits",
        PermissionMode.Auto => "Auto",
        PermissionMode.DontAsk => "Don't ask",
        PermissionMode.BypassPermissions => "Bypass permissions",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static string Explanation(this PermissionMode mode, HarnessKind harness)
    {
        if (harness == HarnessKind.Codex)
        {
            return mode.ExplanationForCodex();
        }
        // Neither can hand over a plan and then go on. The user chooses another mode to start.
        if (mode == PermissionMode.Plan && harness is (HarnessKind.OpenCode or HarnessKind.MuseCode))
        {
            return "Writes a plan. Can't change files.";
        }
        if (mode == PermissionMode.DontAsk && harness == HarnessKind.MuseCode)
        {
            return "Never asks. Can only read files.";
        }
        return mode switch
        {
            PermissionMode.Plan => "Writes a plan first, and asks before it starts.",
            PermissionMode.Manual => "Asks before each edit, and before most commands.",
            PermissionMode.AcceptEdits => "Edits files freely. Asks before most commands.",
            PermissionMode.Auto => "A safety check decides, so it rarely has to ask.",
            PermissionMode.DontAsk => "Never asks. Denies what would need your permission.",
            PermissionMode.BypassPermissions => "Allows everything on this computer, without any check.",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    /// <summary>Codex can't ask, so for Codex a mode decides which files it can reach.</summary>
    private static string ExplanationForCodex(this PermissionMode mode) => mode switch
    {
        PermissionMode.Plan => "Writes a plan. Can't change files.",
        PermissionMode.Manual or PermissionMode.Auto => "",
        PermissionMode.AcceptEdits => "Edits files and runs commands in its folder.",
        PermissionMode.DontAsk => "Never asks. Can only read files.",
        PermissionMode.BypassPermissions => "Allows everything on this computer, without any check.",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>Why the user can't choose this mode here. Null when they can.</summary>
    public static string? ReasonUnavailable(this PermissionMode mode, HarnessKind harness, SessionMode sessionMode)
    {
        if (harness == HarnessKind.Codex && mode is (PermissionMode.Manual or PermissionMode.Auto))
        {
            return "Not for Codex, which can't ask you from here.";
        }
        if (harness == HarnessKind.OpenCode && mode == PermissionMode.Auto)
        {
            return "Not for OpenCode, which has no safety check.";
        }
        if (harness == HarnessKind.Kiro && mode == PermissionMode.Auto)
        {
            return "Not for Kiro, which can't use its safety check from here.";
        }
        // In "Ask only", Crosscode turns editing off.
        if (harness == HarnessKind.MuseCode && mode == PermissionMode.Manual && sessionMode != SessionMode.Ask)
        {
            return "Not for Muse Code, which can't ask before it edits.";
        }
        if (sessionMode == SessionMode.Ask && mode != PermissionMode.Manual && mode != PermissionMode.DontAsk)
        {
            // The other modes could change files, and "Ask only" promises not to.
            return $"Not in \"{SessionMode.Ask.Label()}\", which changes nothing.";
        }
        if (sessionMode == SessionMode.Steps)
        {
            // Without edits, a step could never be written.
            if (mode == PermissionMode.Plan)
            {
                return $"\"{SessionMode.Steps.Label()}\" already makes a plan.";
            }
            if (mode == PermissionMode.DontAsk)
            {
                return "Would deny the edits of each step.";
            }
        }
        return null;
    }

    public static bool IsAvailable(this PermissionMode mode, HarnessKind harness, SessionMode sessionMode)
    {
        return mode.ReasonUnavailable(harness, sessionMode) is null;
    }

    /// <summary>
    /// The mode that really counts. This is the user's choice, or the closest one that works here.
    /// </summary>
    public static PermissionMode Adjusted(this PermissionMode mode, HarnessKind harness, SessionMode sessionMode)
    {
        if (mode.IsAvailable(harness, sessionMode))
        {
            return mode;
        }
        // The careful modes come first, so that the agent does not get more freedom than needed.
        PermissionMode[] otherModes = [PermissionMode.Manual, PermissionMode.DontAsk, PermissionMode.AcceptEdits];
        if (mode == PermissionMode.Auto)
        {
            // Auto already edits files without asking.
            otherModes = [PermissionMode.AcceptEdits, PermissionMode.Manual, PermissionMode.DontAsk];
        }
        foreach (PermissionMode otherMode in otherModes)
        {
            if (otherMode.IsAvailable(harness, sessionMode))
            {
                return otherMode;
            }
        }
        return PermissionMode.Manual;
    }
}

public enum PermissionRequestKind
{
    Command,
    Edit,
    /// <summary>The agent has written a plan and wants to start with it.</summary>
    Plan,
    Other
}

/// <summary>Something an agent wants to do, for which it needs the user's permission.</summary>
/// <param name="Note">Says more about the request in one line, such as the path of a file. Can be empty.</param>
/// <param name="Details">Exactly what the agent wants to do, such as the whole command. Can be empty.</param>
public sealed record PermissionRequest(
    string Id, PermissionRequestKind Kind, string Title, string Note = "", string Details = "");

public enum PermissionAnswer
{
    Allow,
    Deny
}

/// <summary>
/// Shows a request to the user and waits for the answer.
/// The token is cancelled when the agent takes the question back. The answer then no longer matters.
/// </summary>
public delegate Task<PermissionAnswer> PermissionHandler(
    PermissionRequest request, CancellationToken cancellationToken = default);

/// <summary>The permissions that go with one message to an agent.</summary>
/// <param name="AskUser">
/// Null when nobody can answer. The agent is then refused anything that needs permission.
/// </param>
public sealed record TurnPermissions(
    PermissionMode Mode = PermissionModes.Standard, PermissionHandler? AskUser = null);

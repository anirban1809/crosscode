namespace Crosscode;

/// <summary>Chooses what the agent may do without asking first. Stands under the message box.</summary>
public sealed class PermissionMenu : View
{
    public const string MenuName = "Permissions";

    private readonly Func<AgentChoice?> agent;
    private readonly Func<SessionMode> sessionMode;
    private readonly Func<PermissionMode> choice;
    private readonly Action<PermissionMode> onChoose;

    /// <param name="choice">
    /// What the user chose. It may not work with this agent, and then another one counts.
    /// </param>
    public PermissionMenu(
        Func<AgentChoice?> agent, Func<SessionMode> sessionMode, Func<PermissionMode> choice,
        Action<PermissionMode> onChoose, bool opensAbove = false)
    {
        this.agent = agent;
        this.sessionMode = sessionMode;
        this.choice = choice;
        this.onChoose = onChoose;
        Stack label = Menus.Label(() => IconOf(CurrentMode()), () => CurrentMode().Label());
        Button button = Menus.MenuButton(MenuName, label, MakeItems, width: 400, opensAbove: opensAbove);
        Child = button
            .Tip(() => CurrentMode().Explanation(Harness()))
            .Shows(CurrentMode, mode =>
            {
                label.Foreground(mode == PermissionMode.BypassPermissions ? Theme.Bad : Theme.Soft);
                button.Named($"{MenuName}: {mode.Label()}");
            });
    }

    private HarnessKind Harness() => agent()?.Harness ?? HarnessKind.ClaudeCode;

    private PermissionMode CurrentMode() => choice().Adjusted(Harness(), sessionMode());

    private List<MenuItem> MakeItems()
    {
        HarnessKind harness = Harness();
        PermissionMode currentMode = CurrentMode();
        List<MenuItem> items = [];
        foreach (PermissionMode mode in PermissionModes.All)
        {
            string? reasonUnavailable = mode.ReasonUnavailable(harness, sessionMode());
            items.Add(new MenuItem(mode.Label(), () => onChoose(mode))
            {
                Details = reasonUnavailable ?? mode.Explanation(harness),
                IsChosen = mode == currentMode,
                IsEnabled = reasonUnavailable is null
            });
        }
        return items;
    }

    private static string IconOf(PermissionMode mode) => mode switch
    {
        PermissionMode.Plan => "map",
        PermissionMode.Manual => "hand.raised",
        PermissionMode.AcceptEdits => "pencil.line",
        PermissionMode.Auto => "checkmark.shield",
        PermissionMode.DontAsk => "nosign",
        PermissionMode.BypassPermissions => "exclamationmark.shield",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}

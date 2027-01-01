namespace Crosscode;

/// <summary>What the agent may do without asking first, and what happens when the user chooses something else.</summary>
/// <param name="Mode">
/// What the user chose. It may not work with this agent, and then another one counts.
/// </param>
public sealed record PermissionChoice(
    Func<SessionMode> SessionMode, Func<PermissionMode> Mode, Action<PermissionMode> OnChoose);

/// <summary>Chooses what the agent may do without asking first. Stands in the message box.</summary>
public sealed class PermissionMenu : View
{
    public const string MenuName = "Permissions";

    private readonly Func<AgentChoice?> agent;
    private readonly PermissionChoice choice;

    public PermissionMenu(
        Func<AgentChoice?> agent, PermissionChoice choice, bool showsName = true, bool opensAbove = false)
    {
        this.agent = agent;
        this.choice = choice;
        Stack label = Menus.Label(() => IconOf(CurrentMode()), () => showsName ? CurrentMode().Label() : "");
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

    private PermissionMode CurrentMode() => choice.Mode().Adjusted(Harness(), choice.SessionMode());

    private List<MenuItem> MakeItems()
    {
        HarnessKind harness = Harness();
        PermissionMode currentMode = CurrentMode();
        List<MenuItem> items = [];
        foreach (PermissionMode mode in PermissionModes.All)
        {
            string? reasonUnavailable = mode.ReasonUnavailable(harness, choice.SessionMode());
            items.Add(new MenuItem(mode.Label(), () => choice.OnChoose(mode))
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

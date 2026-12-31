namespace Crosscode;

/// <summary>Chooses how long the model may think. Hidden for models that have no such choice.</summary>
public sealed class EffortMenu : View
{
    public const string MenuName = "Effort";

    private readonly Func<AgentChoice?> agent;
    private readonly Action<AgentChoice> onChoose;

    public EffortMenu(
        Func<AgentChoice?> agent, Action<AgentChoice> onChoose, bool showsName = true, bool hasBorder = false,
        bool opensAbove = false)
    {
        this.agent = agent;
        this.onChoose = onChoose;
        Stack label = Menus.Label(() => "gauge.with.dots.needle.50percent", () => showsName ? Title() : "");
        Button button = Menus.MenuButton(
            MenuName, label, MakeItems, width: 270, hasBorder: hasBorder, opensAbove: opensAbove, alignsRight: true);
        Child = button
            .Tip("How long the model may think. More effort is slower and uses more of your plan.")
            .Shows(Title, title => button.Named($"{MenuName}: {title}"));
        this.ShownWhen(() => !Levels().IsEmpty);
    }

    private ValueList<EffortLevel> Levels()
    {
        return agent() is { } choice ? App.Model.EffortLevelsOf(choice) : [];
    }

    /// <summary>Until the user chooses a level, the agent uses its own setting, and no level is marked.</summary>
    private string Title()
    {
        return agent()?.Effort is { } effort ? $"{effort.Label} effort" : MenuName;
    }

    private List<MenuItem> MakeItems()
    {
        List<MenuItem> items = [];
        if (agent() is not { } choice)
        {
            return items;
        }
        foreach (EffortLevel level in Levels())
        {
            items.Add(new MenuItem(level.Label, () => onChoose(choice with { Effort = level }))
            {
                IsChosen = level == choice.Effort
            });
        }
        return items;
    }
}

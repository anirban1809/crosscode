using System.Windows.Media.Animation;

namespace Crosscode;

/// <summary>
/// What the agent did between two messages. Long lists start closed, but while
/// the agent is still adding to one, its latest actions stay visible.
/// </summary>
internal sealed class ToolList : View
{
    private const int MaxVisibleTools = 3;
    private const double RowSpacing = 10;

    private readonly Func<ValueList<ToolUse>> tools;
    /// <summary>Gives true while the agent can still add to this list.</summary>
    private readonly Func<bool> isInProgress;
    private readonly Func<bool> isAnimated;
    private readonly State<bool> isOpen = new(false);
    private readonly StackPanel rows = new();
    /// <summary>The rows on screen by their place in the list. An agent only ever adds at the end.</summary>
    private readonly Dictionary<int, ToolRow> shownRows = [];

    public ToolList(Func<ValueList<ToolUse>> tools, Func<bool> isInProgress, Func<bool> isAnimated)
    {
        this.tools = tools;
        this.isInProgress = isInProgress;
        this.isAnimated = isAnimated;
        Dynamic title = Dynamic.When(
            () => tools().Count > MaxVisibleTools, () => MakeTitle().Entrance(isAnimated()));
        rows.Watch(_ => UpdateRows());
        // Each row brings the space above it, so that a row that leaves takes the space with it.
        title.Margin(0, RowSpacing, 0, 0);
        Child = Ui.Column(0, title, rows).Margin(0, -RowSpacing, 0, 0);
    }

    private Button MakeTitle()
    {
        Icon arrow = Ui.Icon("chevron.right", 11, 2.2)
            .Align(HorizontalAlignment.Center)
            .Watch(icon => icon.Name = isOpen.Value ? "chevron.down" : "chevron.right");
        Stack label = Ui.Row(8,
            Ui.Box(arrow).Sized(width: 16),
            Fades.Text(() => $"{tools().Count} actions", 13, Theme.Soft));
        return Buttons.Plain(label.Foreground(Theme.Soft), () => isOpen.Value = !isOpen.Value)
            .Align(HorizontalAlignment.Left)
            .Watch(button => button.Named($"{tools().Count} actions, {(isOpen.Value ? "open" : "closed")}"));
    }

    private int FirstVisibleTool(int count)
    {
        if (isOpen.Value || count <= MaxVisibleTools)
        {
            return 0;
        }
        return isInProgress() ? count - MaxVisibleTools : count;
    }

    private void UpdateRows()
    {
        ValueList<ToolUse> allTools = tools();
        int firstVisible = FirstVisibleTool(allTools.Count);
        List<int> leavingRows = shownRows.Keys.Where(index => index < firstVisible || index >= allTools.Count).ToList();
        foreach (int index in leavingRows)
        {
            ToolRow row = shownRows[index];
            shownRows.Remove(index);
            // Many rows that shrink at the same time would only look restless.
            bool shouldFade = isAnimated() && Fades.AreOn && leavingRows.Count <= MaxVisibleTools;
            Remove(row, shouldFade);
        }

        for (int index = firstVisible; index < allTools.Count; index++)
        {
            if (shownRows.TryGetValue(index, out ToolRow? row))
            {
                row.Tool.Value = allTools[index];
                continue;
            }
            int toolIndex = index;
            row = Watcher.WithoutWatching(() => new ToolRow(toolIndex, allTools[toolIndex]).Entrance(isAnimated()));
            row.Margin(0, RowSpacing, 0, 0);
            shownRows[index] = row;
            rows.Children.Insert(CountRowsBefore(index), row);
        }
    }

    private int CountRowsBefore(int index)
    {
        // Rows that are fading out are still here too.
        return rows.Children.OfType<ToolRow>().Count(row => row.Index < index);
    }

    private void Remove(ToolRow row, bool shouldFade)
    {
        Watching.StopEverythingIn(row);
        if (!shouldFade)
        {
            rows.Children.Remove(row);
            return;
        }
        row.IsHitTestVisible = false;
        row.ClipToBounds = true;
        row.Height = row.ActualHeight;
        Fades.FadeTo(row, 0);
        DoubleAnimation shrinking = Fades.MakeAnimation(0);
        shrinking.Completed += (_, _) => rows.Children.Remove(row);
        row.BeginAnimation(HeightProperty, shrinking);
        row.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(0), shrinking.Duration));
    }
}

/// <summary>One action of the agent. A click shows the command or its output.</summary>
internal sealed class ToolRow : View
{
    /// <summary>The place in the list of actions.</summary>
    public int Index { get; }
    public State<ToolUse> Tool { get; }

    public ToolRow(int index, ToolUse tool)
    {
        Index = index;
        Tool = new State<ToolUse>(tool);
        var isOpen = new State<bool>(false);

        Icon icon = Ui.Icon(IconOf(tool.Kind), 13).Align(HorizontalAlignment.Center)
            .Watch(shown => shown.Name = IconOf(Tool.Value.Kind));
        TextBlock title = Ui.Text("", 13, Theme.Soft).Watch(text => text.Text = Tool.Value.Title);
        TextBlock problem = Ui.Text("Didn't work", 13, Theme.Bad)
            .ShownWhen(() => Tool.Value.Status == ToolUseStatus.Failed);
        Stack label = Ui.Row(8, Ui.Box(icon).Sized(width: 16), title.Shrinks(), problem).Foreground(Theme.Soft);
        Button button = Buttons.Plain(label, () => isOpen.Value = !isOpen.Value)
            .Align(HorizontalAlignment.Left)
            .Watch(shown =>
            {
                bool hasDetails = Tool.Value.Details.Length > 0;
                shown.IsHitTestVisible = hasDetails;
                shown.Focusable = hasDetails;
                shown.Named(Tool.Value.Title);
            });
        Dynamic details = Dynamic.When(
            () => isOpen.Value, () => new CodeBlock(() => Tool.Value.Details).Margin(24, 0, 0, 0));
        Child = Ui.Column(6, button, details);
    }

    private static string IconOf(ToolUseKind kind) => kind switch
    {
        ToolUseKind.Read => "doc.text",
        ToolUseKind.Edit => "pencil",
        ToolUseKind.Command => "terminal",
        ToolUseKind.Search => "magnifyingglass",
        _ => "circle.dotted"
    };
}

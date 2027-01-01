using System.Windows.Documents;
using System.Windows.Media.Animation;

namespace Crosscode;

/// <summary>
/// What the agent did between two messages. Long lists start closed, but while
/// the agent is still adding to one, its latest actions stay visible.
/// </summary>
internal sealed class ToolList : View
{
    private const int MaxVisibleTools = 3;
    private const double RowSpacing = 7;

    private readonly Func<ValueList<ToolUse>> tools;
    /// <summary>How much a file changed, by the id of the tool that edited it.</summary>
    private readonly State<ValueMap<string, ChangedFile>> changedFiles = new(ValueMap<string, ChangedFile>.Empty);
    private readonly MarkdownFileLinks fileLinks;
    /// <summary>Gives true while the agent can still add to this list.</summary>
    private readonly Func<bool> isInProgress;
    private readonly Func<bool> isAnimated;
    private readonly State<bool> isOpen = new(false);
    private readonly StackPanel rows = new();
    /// <summary>The rows on screen by their place in the list. An agent only ever adds at the end.</summary>
    private readonly Dictionary<int, ToolRow> shownRows = [];

    public ToolList(
        Func<ValueList<ToolUse>> tools, Func<ValueMap<string, ChangedFile>> changedFiles,
        MarkdownFileLinks fileLinks, Func<bool> isInProgress, Func<bool> isAnimated)
    {
        this.tools = tools;
        this.fileLinks = fileLinks;
        this.isInProgress = isInProgress;
        this.isAnimated = isAnimated;
        Dynamic title = Dynamic.When(
            () => tools().Count > MaxVisibleTools, () => MakeTitle().Entrance(isAnimated()));
        // The session changes many times a second while an agent works. The rows only follow their own files.
        this.Watch(_ => this.changedFiles.Value = changedFiles());
        rows.Watch(_ => UpdateRows());
        // Each row brings the space above it, so that a row that leaves takes the space with it.
        title.Margin(0, RowSpacing, 0, 0);
        Child = Ui.Column(0, title, rows).Margin(0, -RowSpacing, 0, 0);
    }

    private Button MakeTitle()
    {
        Icon arrow = Ui.Icon("chevron.right", 11, 2.2)
            .Watch(icon => icon.Name = isOpen.Value ? "chevron.down" : "chevron.right");
        Stack label = Ui.Row(8,
            Fades.Text(() => $"{tools().Count} actions", ToolRow.TextSize, Theme.Soft),
            arrow);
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
            row = Watcher.WithoutWatching(() =>
                new ToolRow(toolIndex, allTools[toolIndex], changedFiles, fileLinks).Entrance(isAnimated()));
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

/// <summary>
/// One thing that the agent did, such as "Edited client.go +18 -1". A click on an action with one file
/// opens the file, unless there is a command or its output to show.
/// </summary>
internal sealed class ToolRow : View
{
    public const double TextSize = 13;

    /// <summary>The place in the list of actions.</summary>
    public int Index { get; }
    public State<ToolUse> Tool { get; }

    private readonly MarkdownFileLinks fileLinks;

    public ToolRow(
        int index, ToolUse tool, State<ValueMap<string, ChangedFile>> changedFiles, MarkdownFileLinks fileLinks)
    {
        Index = index;
        Tool = new State<ToolUse>(tool);
        this.fileLinks = fileLinks;
        var isOpen = new State<bool>(false);

        TextBlock title = Ui.Text("", TextSize, Theme.Faint).Watch(ShowTitle);
        // Empty when it is not known how much this action changed.
        var counts = new ChangeCounts(() =>
            changedFiles.Value.TryGetValue(Tool.Value.Id, out ChangedFile? file) ? [file] : []);
        counts.ShownWhen(() => changedFiles.Value.ContainsKey(Tool.Value.Id));
        TextBlock problem = Ui.Text("Didn't work", 13, Theme.Bad)
            .ShownWhen(() => Tool.Value.Status == ToolUseStatus.Failed);
        Stack label = Ui.Row(8, title.Shrinks(), counts, problem);

        void Press()
        {
            if (Tool.Value.Details.Length == 0 && LinkedFile() is { } file)
            {
                fileLinks.OnOpen(file.Link);
                return;
            }
            isOpen.Value = !isOpen.Value;
        }
        Button button = Buttons.Plain(label, Press)
            .Align(HorizontalAlignment.Left)
            .Watch(shown =>
            {
                bool doesSomething = Tool.Value.Details.Length > 0 || LinkedFile() is not null;
                shown.IsHitTestVisible = doesSomething;
                shown.Focusable = doesSomething;
                shown.Named(Tool.Value.Title);
            });
        Dynamic details = Dynamic.When(() => isOpen.Value, () => new CodeBlock(() => Tool.Value.Details));
        Child = Ui.Column(6, button, details);
    }

    /// <summary>The file that this action read or edited. Null when there is none, or more than one.</summary>
    private FileNamesMatch? LinkedFile()
    {
        if (Tool.Value.Kind is not (ToolUseKind.Edit or ToolUseKind.Read) || fileLinks.Names() is not { } names)
        {
            return null;
        }
        ValueList<FileNamesMatch> matches = names.LinksIn(Tool.Value.Title);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The first word says what was done, so it is a bit stronger than the rest.</summary>
    private void ShowTitle(TextBlock view)
    {
        string title = Tool.Value.Title;
        int firstSpace = title.IndexOf(' ');
        int firstWordEnd = firstSpace < 0 ? title.Length : firstSpace;
        view.Inlines.Clear();
        view.Inlines.Add(MakePiece(title[..firstWordEnd], Theme.Soft, FontWeights.Medium));

        TextSpan? fileName = LinkedFile()?.Range;
        if (fileName is null || fileName.Start < firstWordEnd)
        {
            view.Inlines.Add(MakePiece(title[firstWordEnd..], Theme.Faint));
            return;
        }
        view.Inlines.Add(MakePiece(title[firstWordEnd..fileName.Start], Theme.Faint));
        view.Inlines.Add(MakePiece(title[fileName.Start..fileName.End], Theme.Link));
        view.Inlines.Add(MakePiece(title[fileName.End..], Theme.Faint));
    }

    private static Run MakePiece(string text, ThemeColor color, FontWeight? weight = null)
    {
        var piece = new Run(text) { FontWeight = weight ?? FontWeights.Normal };
        piece.SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(color));
        return piece;
    }
}

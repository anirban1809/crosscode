using System.Windows.Automation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Crosscode;

/// <summary>Floats over the code: the suggestions while typing, and the explanation under the pointer.</summary>
public sealed class CodeHelpLayer : View
{
    private readonly CodeHelp help;
    private readonly Action<Completion> onChoose;

    public CodeHelpLayer(CodeHelp help, Action<Completion> onChoose)
    {
        this.help = help;
        this.onChoose = onChoose;
        // The list of suggestions stays while its content changes. Each explanation gets a card of its own.
        Child = Dynamic.Show(
            () => (HasSuggestions: help.Suggestions is not null, help.Explanation),
            shown => shown.HasSuggestions ? MakeSuggestions() : MakeExplanation(shown.Explanation));
    }

    private CodeHelpCard MakeSuggestions()
    {
        return new CodeHelpCard(
            () => help.Suggestions?.Anchor, SuggestionList.CardWidth, new SuggestionList(help, onChoose), _ => { });
    }

    private CodeHelpCard? MakeExplanation(CodeHelpExplanation? explanation)
    {
        if (explanation is null)
        {
            return null;
        }
        var card = new CodeHelpCard(
            () => explanation.Anchor, ExplanationView.CardWidth, new ExplanationView(explanation),
            place => help.ExplanationPlace = place);
        card.MouseLeave += (_, mouse) =>
        {
            if (!help.ExplanationPlace.Contains(mouse.GetPosition(this)))
            {
                help.CloseExplanation();
            }
        };
        return card;
    }
}

/// <summary>
/// The box around the help. It goes below the line of code, or above it when there is more room there.
/// </summary>
internal sealed class CodeHelpCard : Decorator
{
    private const double Gap = 3;
    private const double WindowMargin = 8;
    private const double CornerRadius = 9;

    private readonly double cardWidth;
    private readonly Action<Rect> onMove;
    private Rect anchor;

    /// <param name="anchor">The place of the code that it belongs to. Null leaves it where it is.</param>
    /// <param name="onMove">Gets the place of the card, together with the code that it belongs to.</param>
    public CodeHelpCard(Func<Rect?> anchor, double cardWidth, UIElement content, Action<Rect> onMove)
    {
        this.cardWidth = cardWidth;
        this.onMove = onMove;
        // The shadow is a view of its own, because a view with a shadow gets blurry text.
        Border shadow = Ui.Box(null, CornerRadius).Background(Theme.Raised);
        shadow.Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 5, Direction = 270, Opacity = 0.18 };
        Border box = Ui.Box(content, CornerRadius).Background(Theme.Raised).Bordered().Foreground(Theme.Ink);
        Child = Ui.Layers(shadow, box);
        this.Watch(card =>
        {
            card.anchor = anchor() ?? card.anchor;
            card.InvalidateArrange();
        });
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = Math.Max(Math.Min(cardWidth, available.Width - WindowMargin * 2), 0);
        // As high as its content wants. The content itself has a limit, and scrolls after that.
        Child.Measure(new Size(width, double.PositiveInfinity));
        // It lies on top of the code, so it asks for no room of its own.
        return default;
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = Math.Max(Math.Min(cardWidth, final.Width - WindowMargin * 2), 0);
        double height = Child.DesiredSize.Height;
        double left = Math.Max(Math.Min(anchor.Left, final.Width - width - WindowMargin), WindowMargin);

        double below = anchor.Bottom + Gap;
        bool fitsBelow = below + height + WindowMargin <= final.Height;
        bool hasMoreRoomBelow = final.Height - anchor.Bottom >= anchor.Top;
        double top = fitsBelow || hasMoreRoomBelow ? below : anchor.Top - Gap - height;

        var place = new Rect(left, top, width, height);
        Child.Arrange(place);
        onMove(Rect.Union(place, anchor));
        return final;
    }
}

internal sealed class SuggestionList : View
{
    public const double CardWidth = 460;
    private const double RowHeight = 26;
    private const int MaxVisibleRows = 9;

    private readonly CodeHelp help;
    private readonly Action<Completion> onChoose;

    public SuggestionList(CodeHelp help, Action<Completion> onChoose)
    {
        this.help = help;
        this.onChoose = onChoose;
        // A row stays where it is and gets another suggestion, because the list changes with each typed letter.
        Stack rows = Ui.Column(0);
        rows.ForEach(() => Matches.Select((completion, index) => (completion, index)), row => row.index, MakeRow);
        ScrollViewer scroller = Ui.Scroll(rows);
        scroller.MaxHeight = MaxVisibleRows * RowHeight;
        scroller.OnChange(() => help.Suggestions, suggestions => ShowSelected(scroller, suggestions));
        Child = Ui.Box(scroller).Padding(4, 4).Named("Suggestions");
    }

    private ValueList<Completion> Matches => help.Suggestions?.Matches ?? [];

    private static void ShowSelected(ScrollViewer scroller, CodeHelpSuggestions? suggestions)
    {
        if (suggestions is null)
        {
            return;
        }
        double top = suggestions.SelectedIndex * RowHeight;
        double lowestOffset = top + RowHeight - MaxVisibleRows * RowHeight;
        if (top < scroller.VerticalOffset)
        {
            scroller.ScrollToVerticalOffset(top);
        }
        else if (lowestOffset > scroller.VerticalOffset)
        {
            scroller.ScrollToVerticalOffset(lowestOffset);
        }
    }

    private Button MakeRow(State<(Completion Completion, int Index)> row)
    {
        TextBlock label = Ui.CodeText("", 12, Theme.Ink).Watch(text => text.Text = row.Value.Completion.Label);
        TextBlock details = Ui.CodeText("", 12, Theme.Faint).Watch(text => text.Text = row.Value.Completion.Details);
        details.TextAlignment = TextAlignment.Right;
        Border background = Ui.Box(Ui.Row(14, label.Shrinks(), details.Grows()), 6)
            .Padding(8, 0).Sized(height: RowHeight);
        Button button = Buttons.Plain(background, () => onChoose(row.Value.Completion));
        // The keyboard has to stay in the code.
        button.Focusable = false;
        background.Watch(box =>
        {
            bool isSelected = row.Value.Index == help.Suggestions?.SelectedIndex;
            box.Background(isSelected ? Theme.Selected : Theme.Clear);
            button.Named(row.Value.Completion.Label);
            AutomationProperties.SetItemStatus(button, isSelected ? "Selected" : "");
        });
        return button;
    }
}

internal sealed class ExplanationView : View
{
    public const double CardWidth = 520;
    private const double LargestHeight = 280;
    private const double TextSize = 12.5;

    public ExplanationView(CodeHelpExplanation explanation)
    {
        Stack parts = Ui.Column(10);
        foreach (CodeProblem problem in explanation.Problems)
        {
            parts.Children.Add(MakeProblem(problem));
        }
        if (explanation.Text.Length > 0)
        {
            string text = WithoutLines(explanation.Text);
            parts.Children.Add(new MarkdownText(() => text, TextSize));
        }
        ScrollViewer scroller = Ui.Scroll(Ui.Box(parts).Padding(12, 12));
        scroller.MaxHeight = LargestHeight;
        Child = scroller;
    }

    private static Stack MakeProblem(CodeProblem problem)
    {
        const double dotSize = 7;
        Ellipse dot = new Ellipse { Width = dotSize, Height = dotSize }.Fill(problem.Severity.Color());
        // At the height of the first line of the message.
        dot.Margin(0, 6, 0, 0).Align(vertical: VerticalAlignment.Top);
        return Ui.Row(8, dot, Ui.Paragraph(problem.Message, TextSize).Grows());
    }

    /// <summary>Servers put lines of dashes between the parts. The space between paragraphs is enough here.</summary>
    private static string WithoutLines(string text)
    {
        IEnumerable<string> lines = text.Split('\n').Select(line => line.Trim() is "---" or "***" ? "" : line);
        return string.Join('\n', lines);
    }
}

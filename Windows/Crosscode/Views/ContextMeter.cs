using System.Globalization;

namespace Crosscode;

/// <summary>
/// Shows how full the agent's context is. Stands under the message box, and opens a list of what fills it.
/// </summary>
public sealed class ContextMeter : View
{
    public const string MenuName = "Context";

    public ContextMeter(Func<ContextUsage> usage)
    {
        const double listWidth = 340;
        ContextBar bar = new ContextBar(showsParts: false).Sized(44, ContextBar.BarHeight);
        var percent = new TextBlock();
        Button button = Menus.PopupButton(MenuName, Ui.Row(8, bar, percent), opener => App.Overlays.Open(new Popup
        {
            Opener = opener, Anchor = App.Overlays.PlaceOf(opener), Width = listWidth, OpensAbove = true,
            AlignsRight = true, Content = ContextDetails.Make(usage())
        }));
        Child = button
            .Tip("How much of the agent's context this conversation fills.")
            .Shows(usage, newUsage =>
            {
                string usedPercent = newUsage.WholePercent();
                bar.Usage = newUsage;
                percent.Text = usedPercent;
                button.Named($"{MenuName}: {usedPercent} used");
            });
    }
}

/// <summary>Everything that is in the agent's context, with the size of each part.</summary>
internal static class ContextDetails
{
    private const double TextSize = 13;
    private const double SmallTextSize = 12;

    public static UIElement Make(ContextUsage usage)
    {
        string usedTokens = ContextUsage.ShortNumber(usage.UsedTokens);
        string maxTokens = ContextUsage.ShortNumber(usage.MaxTokens);
        ContextBar bar = new ContextBar(showsParts: true) { Usage = usage }
            .Sized(height: ContextBar.BarHeight).Margin(0, 8, 0, 0);

        Stack usedRows = Ui.Column(9);
        foreach (ContextUsagePart part in usage.SortedUsedParts())
        {
            usedRows.Children.Add(MakeRow(usage, part.Name, part.Tokens, ContextColors.OfPart(part.Id)));
        }
        if (usedRows.Children.Count == 0)
        {
            ThemeColor color = ContextColors.OfPart(ContextColors.Messages);
            usedRows.Children.Add(MakeRow(usage, "Used", usage.UsedTokens, color));
        }

        Stack freeRows = Ui.Column(9);
        foreach (ContextUsagePart part in usage.PartsOf(ContextUsagePartKind.Buffer))
        {
            freeRows.Children.Add(MakeRow(usage, part.Name, part.Tokens, ContextColors.Buffer));
        }
        freeRows.Children.Add(MakeRow(usage, "Free space", usage.FreeTokens, Theme.Track));

        Stack deferredRows = Ui.Column(9);
        foreach (ContextUsagePart part in usage.PartsOf(ContextUsagePartKind.Deferred))
        {
            deferredRows.Children.Add(MakeRow(usage, part.Name, part.Tokens, color: null));
        }

        return Ui.Box(Ui.Column(0,
            Ui.Text("Context").Weight(FontWeights.SemiBold),
            Ui.Row(8,
                Ui.Text($"{usage.WholePercent()} used", TextSize),
                Ui.Spacer(),
                Ui.Text($"{usedTokens} / {maxTokens}", TextSize, Theme.Soft)).Margin(0, 14, 0, 0),
            bar,
            usage.CompactsAtTokens is { } compactsAtTokens ? MakeCompactingNote(compactsAtTokens) : null,
            usedRows.Margin(0, 16, 0, 0),
            freeRows.Margin(0, 18, 0, 0),
            deferredRows.Children.Count > 0 ? deferredRows.Margin(0, 18, 0, 0) : null,
            Ui.Text("Updates after each answer.", SmallTextSize, Theme.Soft).Margin(0, 18, 0, 0)))
            .Padding(18, 18);
    }

    private static Stack MakeCompactingNote(int tokens)
    {
        return Ui.Column(4,
            Ui.Row(8,
                Ui.Text("Auto-compact at", TextSize), Ui.Spacer(), Ui.Text(ContextUsage.ShortNumber(tokens), TextSize)),
            Ui.Text("The agent then summarizes older messages.", SmallTextSize, Theme.Soft))
            .Margin(0, 14, 0, 0);
    }

    /// <summary>A part without a color is not loaded yet, so it has no place in the bar and no share.</summary>
    private static Stack MakeRow(ContextUsage usage, string name, int tokens, ThemeColor? color)
    {
        const double markSize = 10;
        const double percentWidth = 56;
        Border mark = Ui.Box(null, 3).Sized(markSize, markSize).Background(color ?? Theme.Clear);
        if (color is null)
        {
            mark.Bordered();
        }
        string percentText = "\u2013";
        if (color is not null)
        {
            // Half values go to the nearest even digit, as in the Mac app: 8.25 is 8.2.
            double roundedPercent = Math.Round(usage.PercentOf(tokens), 1);
            percentText = roundedPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }
        TextBlock percent = Ui.Text(percentText, TextSize).Sized(width: percentWidth);
        percent.TextAlignment = TextAlignment.Right;
        return Ui.Row(0,
            mark,
            Ui.Text(name, TextSize, Theme.Soft).Margin(12, 0, 8, 0).Grows(),
            Ui.Text(ContextUsage.ShortNumber(tokens), TextSize, Theme.Soft),
            percent);
    }
}

/// <summary>
/// A thin bar for the whole context. It has one color for each part, or a single color for all of them.
/// </summary>
internal sealed class ContextBar : FrameworkElement
{
    public const double BarHeight = 4;
    private const double Gap = 2;
    /// <summary>Anything narrower can't be seen.</summary>
    private const double SmallestWidth = 2;

    private sealed record Piece(int Tokens, ThemeColor Color);

    private readonly bool showsParts;
    private ContextUsage usage = new(0, 0);

    public ContextBar(bool showsParts)
    {
        this.showsParts = showsParts;
        Loaded += (_, _) => Theme.Changed += InvalidateVisual;
        Unloaded += (_, _) => Theme.Changed -= InvalidateVisual;
    }

    public ContextUsage Usage
    {
        get => usage;
        set
        {
            usage = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        List<Piece> pieces = MakePieces();
        double widthWithoutGaps = Math.Max(ActualWidth - Gap * pieces.Count, 0);
        double radius = ActualHeight / 2;
        // Also cuts off pieces that don't fit, because each one has a smallest width.
        drawing.PushClip(new RectangleGeometry(new Rect(RenderSize), radius, radius));
        double position = 0;
        foreach (Piece piece in pieces)
        {
            double share = Math.Min(usage.PercentOf(piece.Tokens) / 100, 1);
            double width = Math.Max(widthWithoutGaps * share, SmallestWidth);
            drawing.DrawRectangle(Theme.Brush(piece.Color), null, new Rect(position, 0, width, ActualHeight));
            position += width + Gap;
        }
        double restWidth = Math.Max(ActualWidth - position, 0);
        drawing.DrawRectangle(Theme.Brush(Theme.Track), null, new Rect(position, 0, restWidth, ActualHeight));
        drawing.Pop();
    }

    private List<Piece> MakePieces()
    {
        List<ContextUsagePart> usedParts = usage.SortedUsedParts();
        if (!showsParts || usedParts.Count == 0)
        {
            ThemeColor color = showsParts ? ContextColors.OfPart(ContextColors.Messages) : Theme.Ink;
            return [new Piece(usage.UsedTokens, color)];
        }
        List<Piece> pieces = [];
        foreach (ContextUsagePart part in usedParts)
        {
            pieces.Add(new Piece(part.Tokens, ContextColors.OfPart(part.Id)));
        }
        foreach (ContextUsagePart part in usage.PartsOf(ContextUsagePartKind.Buffer))
        {
            pieces.Add(new Piece(part.Tokens, ContextColors.Buffer));
        }
        return pieces;
    }
}

/// <summary>The colors of the parts, and their order.</summary>
internal static class ContextColors
{
    public const string Messages = "messages";

    /// <summary>
    /// Always in the same order, so that each part keeps its place when another one grows.
    /// Neighbors in this order have colors that are easy to tell apart.
    /// </summary>
    private static readonly string[] PartOrder =
    [
        Messages, "mcp_tools", "system_tools", "system_prompt", "skills", "mcp_instructions"
    ];

    public static ThemeColor Buffer => Theme.Border;

    /// <summary>Parts that a later version of the agent may add are gray. Their names are in the list.</summary>
    public static ThemeColor OfPart(string id)
    {
        int index = Array.IndexOf(PartOrder, id);
        return index < 0 ? Theme.Faint : Theme.MeterColors[index];
    }

    public static List<ContextUsagePart> SortedUsedParts(this ContextUsage usage)
    {
        ValueList<ContextUsagePart> usedParts = usage.PartsOf(ContextUsagePartKind.Used);
        List<ContextUsagePart> sortedParts = [];
        foreach (string id in PartOrder)
        {
            if (usedParts.FirstOrDefault(part => part.Id == id) is { } knownPart)
            {
                sortedParts.Add(knownPart);
            }
        }
        sortedParts.AddRange(usedParts.Where(part => !PartOrder.Contains(part.Id)));
        return sortedParts;
    }

    public static string WholePercent(this ContextUsage usage)
    {
        double percent = Math.Round(usage.UsedPercent, MidpointRounding.AwayFromZero);
        return percent.ToString("0", CultureInfo.InvariantCulture) + "%";
    }
}

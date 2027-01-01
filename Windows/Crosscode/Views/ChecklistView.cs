using System.Windows.Shapes;

namespace Crosscode;

/// <summary>The parts of a long task. The agent ticks them off while it works.</summary>
public sealed class ChecklistView : View
{
    private const double MarkSize = 16;

    /// <summary>Two items can have the same text, so the place in the list tells them apart.</summary>
    private sealed record PlacedItem(int Index, ChecklistItem Item);

    public ChecklistView(Func<Checklist> checklist)
    {
        Stack title = Ui.Row(8,
            Ui.Text("Checklist", 13).Weight(FontWeights.Medium), Ui.Spacer(), MakeCount(checklist));
        Stack rows = Ui.Column(8);
        rows.ForEach(() => PlaceItems(checklist()), item => item.Index, MakeRow);
        Child = Ui.Box(Ui.Column(12, title, rows), Layout.CardCorner).Bordered(Theme.Line).Padding(Layout.CardMargin, 14);
    }

    private static List<PlacedItem> PlaceItems(Checklist checklist)
    {
        List<PlacedItem> items = [];
        for (int i = 0; i < checklist.Items.Count; i++)
        {
            items.Add(new PlacedItem(i, checklist.Items[i]));
        }
        return items;
    }

    /// <summary>How far the work is, such as "2 of 5 done".</summary>
    internal static FrameworkElement MakeCount(Func<Checklist> checklist)
    {
        return Fades.Text(
            () => $"{checklist().DoneCount} of {checklist().Items.Count} done", 13, Theme.Soft);
    }

    private static UIElement MakeRow(State<PlacedItem> item)
    {
        bool isFirstTime = true;
        Dynamic mark = Dynamic.Show(() => item.Value.Item.Status, status =>
        {
            FrameworkElement newMark = MakeMark(status);
            if (!isFirstTime && Fades.AreOn)
            {
                newMark.Opacity = 0;
                Fades.FadeTo(newMark, 1);
            }
            isFirstTime = false;
            return newMark;
        }).Sized(MarkSize, MarkSize).Margin(0, 2, 0, 0).Align(vertical: VerticalAlignment.Top);

        TextBlock title = Ui.Paragraph("", 13).Selectable().Watch(text =>
        {
            ChecklistItem shown = item.Value.Item;
            text.Text = shown.Title;
            text.FontWeight = shown.Status == ChecklistItemStatus.InProgress ? FontWeights.Medium : FontWeights.Normal;
            text.Foreground(shown.Status == ChecklistItemStatus.Done ? Theme.Soft : Theme.Ink);
            text.Named($"{shown.Title}, {StatusName(shown.Status)}");
        });
        return Ui.Row(10, mark, title.Grows());
    }

    private static FrameworkElement MakeMark(ChecklistItemStatus status)
    {
        switch (status)
        {
            case ChecklistItemStatus.InProgress:
                return Inputs.Spinner().Align(HorizontalAlignment.Center);
            case ChecklistItemStatus.Done:
                return Ui.Layers(
                    new Ellipse().Fill(Theme.Ink),
                    Ui.Icon("checkmark", 9, 3).Foreground(Theme.OnInk)
                        .Align(HorizontalAlignment.Center, VerticalAlignment.Center));
            default:
                return new Ellipse().Stroke(Theme.Border, 1.5);
        }
    }

    private static string StatusName(ChecklistItemStatus status) => status switch
    {
        ChecklistItemStatus.InProgress => "in progress",
        ChecklistItemStatus.Done => "done",
        _ => "not done"
    };
}

/// <summary>The current item in one line, for when the checklist itself is further up in the chat.</summary>
public sealed class ChecklistProgress : View
{
    public ChecklistProgress(Func<Checklist> checklist)
    {
        FrameworkElement title = Fades.Text(
            () => checklist().CurrentItem?.Title ?? "", Ui.NormalTextSize, Theme.Ink, FontWeights.Medium);
        title.ShownWhen(() => checklist().CurrentItem is not null);
        Child = Ui.Row(10, title.Shrinks(), ChecklistView.MakeCount(checklist));
    }
}

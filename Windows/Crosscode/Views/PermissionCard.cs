namespace Crosscode;

/// <summary>Asks the user whether the agent may do something. The agent waits for the answer.</summary>
public sealed class PermissionCard : View
{
    private const double MaxDetailsHeight = 180;

    /// <param name="waitingCount">How many other requests come after this one.</param>
    public PermissionCard(PermissionRequest request, Func<int> waitingCount, Action<PermissionAnswer> onAnswer)
    {
        bool isPlan = request.Kind == PermissionRequestKind.Plan;
        TextBlock title = Ui.Paragraph(request.Title, 14).Weight(FontWeights.SemiBold);
        TextBlock? note = null;
        if (request.Note.Length > 0)
        {
            note = Ui.Paragraph(request.Note, 13, Theme.Soft).Selectable();
        }
        TextBlock waiting = Ui.Text("", 12.5, Theme.Soft).Watch(text => text.Text = $"{waitingCount()} more after this")
            .ShownWhen(() => waitingCount() > 0);
        Stack answers = Ui.Row(10,
            waiting,
            Ui.Spacer(),
            Buttons.Main(isPlan ? "Not yet" : "Deny", () => onAnswer(PermissionAnswer.Deny)),
            Buttons.Main(isPlan ? "Start" : "Allow", () => onAnswer(PermissionAnswer.Allow), isPrimary: true));

        Child = Ui.Box(
                Ui.Column(12,
                    Ui.Column(4, title, note),
                    request.Details.Length > 0 ? MakeDetails(request.Details) : null,
                    answers),
                Layout.CardCorner)
            .Background(Theme.Raised).Bordered().Padding(Layout.CardMargin, Layout.CardMargin);
        this.Named("The agent asks for permission");
    }

    /// <summary>Short text gets a small box. Long text scrolls, so that the user can always read all of it.</summary>
    private static Border MakeDetails(string details)
    {
        TextBlock text = Ui.CodeText(details, 12).Selectable();
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        ScrollViewer scroll = Ui.Scroll(text.Margin(12, 12)).MaxHeight(MaxDetailsHeight);
        WheelScrolling.Improve(scroll);
        return Ui.Box(scroll, Layout.RowCorner).Background(Theme.CodeBlock);
    }
}

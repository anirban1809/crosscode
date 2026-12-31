using System.Windows.Shapes;

namespace Crosscode;

/// <summary>The steps of a plan, with the buttons for the current one.</summary>
internal sealed class PlanView : View
{
    private const double SecondsBetweenSteps = 0.08;
    private const double CornerRadius = 12;

    private sealed record PlacedStep(int Number, Step Step, bool IsCurrent);

    private static AppModel Model => App.Model;
    private readonly Guid sessionId;

    public PlanView(Func<ChatSession> session, Func<CodingTask> plan, bool isAnimated)
    {
        sessionId = session().Id;
        TextBlock title = Ui.Text("", 14).Weight(FontWeights.SemiBold).Watch(text => text.Text = plan().Title);
        TextBlock progress = Ui.Text("", 13, Theme.Soft).Watch(text => text.Text = ProgressOf(plan()));
        Stack header = Ui.Row(8, title.Grows(), progress).Sized(height: 54).Margin(Layout.CardMargin, 0);

        Stack steps = Ui.Column(0);
        steps.ForEach(
            () => PlaceSteps(plan(), session()), step => step.Step.Id,
            // The steps come in one after another.
            step => MakeRow(step).Entrance(isAnimated, step.Value.Number * SecondsBetweenSteps));

        // The background of the current step may not stick out of the round corners.
        var clipped = new Border { Child = Ui.Column(0, header, steps) };
        clipped.SizeChanged += (_, change) =>
            clipped.Clip = new RectangleGeometry(new Rect(change.NewSize), CornerRadius - 1, CornerRadius - 1);
        Child = Ui.Box(clipped, CornerRadius).Bordered(Theme.Line);
    }

    private static string ProgressOf(CodingTask plan)
    {
        int acceptedCount = plan.Steps.Count(step => step.Status == StepStatus.Accepted);
        return $"{acceptedCount} of {plan.Steps.Count} done";
    }

    private static List<PlacedStep> PlaceSteps(CodingTask plan, ChatSession session)
    {
        // Older plans stay in the chat, but only the newest one can be worked on.
        bool isInUse = session.Plans.LastOrDefault()?.Id == plan.Id;
        List<PlacedStep> steps = [];
        for (int i = 0; i < plan.Steps.Count; i++)
        {
            bool isCurrent = isInUse && i == plan.CurrentStepIndex;
            steps.Add(new PlacedStep(i + 1, plan.Steps[i], isCurrent));
        }
        return steps;
    }

    private FrameworkElement MakeRow(State<PlacedStep> placed)
    {
        TextBlock title = Ui.Paragraph("").Weight(FontWeights.Medium).Watch(text => text.Text = placed.Value.Step.Title);
        TextBlock goal = Ui.Paragraph("", 13, Theme.Soft).Watch(text => text.Text = placed.Value.Step.Goal)
            .ShownWhen(() => placed.Value.Step.Status != StepStatus.Accepted);
        Dynamic buttons = Dynamic.Show(
            () => HasButtons(placed.Value) ? placed.Value.Step.Status : (StepStatus?)null,
            status => MakeButtons(status, placed.Value.Number));
        Dynamic circle = Dynamic.Show(
            () => (placed.Value.Number, IsDone: placed.Value.Step.Status == StepStatus.Accepted, placed.Value.IsCurrent),
            shown => MakeCircle(shown.Number, shown.IsDone, shown.IsCurrent));

        Stack content = Ui.Row(14,
            circle.Align(vertical: VerticalAlignment.Top),
            Ui.Column(6, title, goal, buttons).Align(vertical: VerticalAlignment.Top).Grows());
        Border background = Ui.Box(content).Padding(Layout.CardMargin, 18)
            .Watch(box => box.Background(placed.Value.IsCurrent ? Theme.Note : Theme.Clear));
        return Ui.Column(0, Ui.HorizontalLine(), background);
    }

    /// <summary>The panel with the changes has its own button to accept the step.</summary>
    private bool HasButtons(PlacedStep placed)
    {
        if (!placed.IsCurrent || Model.IsWorking(sessionId))
        {
            return false;
        }
        return placed.Step.Status != StepStatus.Review || !Model.AreChangesOnScreen;
    }

    private UIElement? MakeButtons(StepStatus? status, int number)
    {
        void Write() => Model.WriteCurrentStep(sessionId);
        Stack? buttons = status switch
        {
            StepStatus.Planned => Ui.Row(8, Buttons.Main($"Start step {number}", Write, isPrimary: true)),
            StepStatus.Failed => Ui.Row(8, Buttons.Main($"Try step {number} again", Write, isPrimary: true)),
            StepStatus.Review => Ui.Row(8,
                Buttons.Main("Accept step", () => Model.AcceptStep(sessionId), isPrimary: true),
                Buttons.Main("See changes", () => Model.ShowChanges())),
            _ => null
        };
        return buttons?.Margin(0, 10, 0, 0);
    }

    private static UIElement MakeCircle(int number, bool isDone, bool isCurrent)
    {
        const double size = 20;
        if (isDone)
        {
            Icon mark = Ui.Icon("checkmark", 10, 2.8).Foreground(Theme.OnInk)
                .Align(HorizontalAlignment.Center, VerticalAlignment.Center);
            return Ui.Layers(new Ellipse().Fill(Theme.Ink), mark).Sized(size, size);
        }
        Ellipse circle = isCurrent ? new Ellipse().Fill(Theme.Accent) : new Ellipse().Stroke(Theme.Border, 1.5);
        TextBlock text = Ui.Text($"{number}", 11.5, isCurrent ? Theme.OnAccent : Theme.Soft)
            .Weight(FontWeights.SemiBold).Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        return Ui.Layers(circle, text).Sized(size, size);
    }
}

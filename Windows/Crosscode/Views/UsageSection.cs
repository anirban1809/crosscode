namespace Crosscode;

/// <summary>How much of the agents' limits is used: all together, and for each agent when open.</summary>
internal sealed class UsageSection : View
{
    private const double TextSize = 13;
    private const double ArrowSize = 12;
    /// <summary>In line with the words "Overall usage", to the right of the arrow.</summary>
    private const double Indent = 18;

    private static AppModel Model => App.Model;

    public UsageSection()
    {
        Dynamic agents = Dynamic.When(() => AppSettings.ShowsEachAgent, () =>
            Ui.Column(16).ForEach(() => Model.Harnesses, harness => harness.Kind, MakeAgentRow)
                .Margin(Indent, 0, 0, 0));
        Stack content = Ui.Column(16, MakeOverallUsage(), agents).Margin(8, 16, 8, 20);
        Child = Ui.Column(0, Ui.HorizontalLine(), Ui.Scroll(content).Shrinks());
    }

    // MARK: All agents together

    private static double? OverallUsedPercent => HarnessInfo.OverallUsedPercent(Model.Harnesses);

    private static Button MakeOverallUsage()
    {
        Icon arrow = Ui.Icon("chevron.down", ArrowSize, 1.8).Foreground(Theme.Faint);
        arrow.Watch(icon => icon.Name = AppSettings.ShowsEachAgent ? "chevron.down" : "chevron.right");
        TextBlock usedText = Ui.Text("", TextSize, Theme.Soft).ShownWhen(() => OverallUsedPercent is not null);
        usedText.Watch(text => text.Text = $"{PercentText(OverallUsedPercent ?? 0)} used");
        FrameworkElement bar = MakeBar(() => OverallUsedPercent ?? 0).Margin(Indent, 0, 0, 0)
            .ShownWhen(() => OverallUsedPercent is not null);

        Stack titleRow = Ui.Row(6,
            arrow, Ui.Text("Overall usage", TextSize).Weight(FontWeights.SemiBold).Grows(), usedText);
        Border label = Ui.Box(Ui.Column(8, titleRow, bar)).Background(Theme.Clear);
        Button button = Buttons.Plain(label, () => AppSettings.ShowsEachAgent = !AppSettings.ShowsEachAgent);
        button.Watch(shown =>
        {
            string hint = AppSettings.ShowsEachAgent ? "Hides each agent" : "Shows each agent";
            string used = OverallUsedPercent is { } percent ? $", {PercentText(percent)} used" : "";
            shown.Named($"Overall usage{used}. {hint}");
        });
        return button.Tip(
            "The average of your agents. Each agent counts with its fullest limit, once it has reported it.");
    }

    // MARK: One agent

    private static UIElement MakeAgentRow(State<HarnessInfo> harness)
    {
        Dynamic status = Dynamic.Show(
            () => (harness.Value.Status, HasLimits: !harness.Value.Limits.IsEmpty),
            shown => MakeStatus(harness.Value.Kind, shown.Status, shown.HasLimits));
        Stack nameRow = Ui.Row(8, Ui.Text(harness.Value.Kind.Name(), TextSize).Grows(), status);
        Stack limits = Ui.Column(8)
            .ForEach(() => harness.Value.Limits, limit => limit.LengthMinutes, MakeLimitRow)
            .ShownWhen(() => harness.Value.IsReady && !harness.Value.Limits.IsEmpty);
        return Ui.Column(8, nameRow, limits);
    }

    /// <summary>Null when the limits below the name say enough.</summary>
    private static UIElement? MakeStatus(HarnessKind kind, HarnessInfoStatus status, bool hasLimits)
    {
        switch (status)
        {
            case HarnessInfoStatus.Loading:
                return Ui.Text("Checking", TextSize, Theme.Soft);
            case HarnessInfoStatus.NotInstalled:
                return Buttons.TextLink("Install", () => Model.OfferInstallation(kind), TextSize)
                    .Named($"Install {kind.Name()}");
            case HarnessInfoStatus.SignInNeeded:
                return Buttons.TextLink(kind.ShortSignInTitle(), () => Model.SignIn(kind), TextSize)
                    .Named(kind.SignInTitle());
            case HarnessInfoStatus.Unavailable unavailable:
                return Ui.Box(Ui.Text("Not available", TextSize, Theme.Soft)).Background(Theme.Clear)
                    .Tip(unavailable.Reason);
            default:
                return hasLimits ? null : Ui.Text("Ready", TextSize, Theme.Soft);
        }
    }

    private static UIElement MakeLimitRow(State<UsageLimit> limit)
    {
        const double size = 12;
        TextBlock percent = Ui.Text("", size, Theme.Soft).Sized(width: 36);
        percent.TextAlignment = TextAlignment.Right;
        percent.Watch(text => text.Text = PercentText(limit.Value.UsedPercent));
        Stack row = Ui.Row(10,
            Ui.Text(limit.Value.Name, size, Theme.Soft).Sized(width: 52),
            MakeBar(() => limit.Value.UsedPercent).Grows(),
            percent);
        return Ui.Box(row).Background(Theme.Clear).Tip(() => ResetText(limit.Value));
    }

    /// <summary>Empty when the agent did not say when the limit starts again.</summary>
    private static string ResetText(UsageLimit limit)
    {
        return limit.ResetsAt is { } date ? $"Resets {date.LocalDateTime:g}" : "";
    }

    private static string PercentText(double percent)
    {
        return $"{Math.Round(percent, MidpointRounding.AwayFromZero)}%";
    }

    private static Grid MakeBar(Func<double> usedPercent)
    {
        const double height = 4;
        var usedPart = new ColumnDefinition();
        var freePart = new ColumnDefinition();
        Border track = Ui.Box(null, height / 2).Background(Theme.Track);
        Grid.SetColumnSpan(track, 2);
        Border used = Ui.Box(null, height / 2).Background(Theme.Ink);
        Grid bar = Ui.Layers(track, used).Sized(height: height).Align(vertical: VerticalAlignment.Center);
        bar.ColumnDefinitions.Add(usedPart);
        bar.ColumnDefinitions.Add(freePart);
        return bar.Watch(_ =>
        {
            double share = Math.Clamp(usedPercent() / 100, 0, 1);
            usedPart.Width = new GridLength(share, GridUnitType.Star);
            freePart.Width = new GridLength(1 - share, GridUnitType.Star);
        });
    }
}

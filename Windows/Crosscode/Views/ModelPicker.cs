namespace Crosscode;

/// <summary>The models on this account, grouped by the company that makes them.</summary>
public sealed class ModelPicker : View
{
    private readonly Func<AgentChoice?> agent;
    private readonly Action<AgentChoice> onChoose;
    private readonly Action<HarnessKind> onInstall;
    private readonly Action<HarnessKind> onSignIn;
    private readonly State<bool> showsOlderModels = new(false);
    private readonly State<string> searchText = new("");

    public ModelPicker(
        Func<AgentChoice?> agent, Action<AgentChoice> onChoose, Action<HarnessKind> onInstall,
        Action<HarnessKind> onSignIn)
    {
        this.agent = agent;
        this.onChoose = onChoose;
        this.onInstall = onInstall;
        this.onSignIn = onSignIn;

        FrameworkElement searchField = Inputs.Field("Search models", "Search by model or company", searchText.Bind());
        searchField.KeyDown += (_, key) =>
        {
            if (key.Key == Key.Return)
            {
                key.Handled = true;
                ChooseFirstMatch();
            }
        };
        // OpenRouter has hundreds of models, so only the rows on screen are made.
        var list = new LazyList<PickerRow>(MakeRow);
        list.Shows(MakeRows, list.Show);
        // Starts at the top again after each change of the search.
        list.OnChange(() => Search, _ => list.ScrollToTop());
        Child = Ui.Column(0, searchField.Margin(12, 12).FocusedAtStart(), list.Grows());
    }

    private string Search => searchText.Value.Trim();

    // MARK: Searching

    /// <summary>While the user searches, only the agents with a model that matches.</summary>
    private List<HarnessInfo> ShownHarnesses()
    {
        if (Search.Length == 0)
        {
            return App.Model.Harnesses.ToList();
        }
        return App.Model.Harnesses.Where(harness => MatchingModels(harness).Count > 0).ToList();
    }

    private List<AgentModel> MatchingModels(HarnessInfo harness)
    {
        List<AgentModel> matches = [];
        if (!harness.IsReady)
        {
            return matches;
        }
        string search = Search;
        foreach (AgentModel model in harness.Models)
        {
            // The models of most agents don't say which company they are from.
            bool isFromCompany = model.Company is null && harness.Kind.Provider().ContainsIgnoringCase(search);
            if (isFromCompany || model.Matches(search))
            {
                matches.Add(model);
            }
        }
        return matches;
    }

    private void ChooseFirstMatch()
    {
        if (Search.Length == 0 || ShownHarnesses().FirstOrDefault() is not { } harness)
        {
            return;
        }
        if (MatchingModels(harness).FirstOrDefault() is { } firstModel)
        {
            Choose(firstModel, harness.Kind);
        }
    }

    private void Choose(AgentModel model, HarnessKind harness)
    {
        AgentChoice currentChoice = agent() ?? new AgentChoice(harness);
        onChoose(currentChoice.Switched(model, harness));
    }

    // MARK: Which rows there are

    private ValueList<PickerRow> MakeRows()
    {
        List<PickerRow> rows = [];
        foreach (HarnessInfo harness in ShownHarnesses())
        {
            rows.Add(new PickerRow.Title(harness.Kind));
            AddChoices(rows, harness);
            rows[^1] = rows[^1] with { IsLastOfGroup = true };
        }
        if (rows.Count == 0)
        {
            rows.Add(new PickerRow.NoMatch());
        }
        return rows.ToValueList();
    }

    private void AddChoices(List<PickerRow> rows, HarnessInfo harness)
    {
        HarnessKind kind = harness.Kind;
        switch (harness.Status)
        {
            case HarnessInfoStatus.Loading:
                rows.Add(new PickerRow.Note(kind, "Loading models..."));
                break;
            case HarnessInfoStatus.Unavailable unavailable:
                rows.Add(new PickerRow.Note(kind, unavailable.Reason));
                break;
            case HarnessInfoStatus.NotInstalled:
                rows.Add(new PickerRow.NotInstalled(kind));
                break;
            case HarnessInfoStatus.SignInNeeded:
                rows.Add(new PickerRow.NotSignedIn(kind));
                break;
            case HarnessInfoStatus.Ready when Search.Length > 0:
                AddModels(rows, harness, MatchingModels(harness));
                break;
            case HarnessInfoStatus.Ready:
                AddModels(rows, harness, harness.Models.Where(model => !model.IsOlder));
                AddOlderModels(rows, harness);
                break;
        }
    }

    private void AddModels(List<PickerRow> rows, HarnessInfo harness, IEnumerable<AgentModel> models)
    {
        AgentChoice? choice = agent();
        bool isCurrentHarness = choice?.Harness == harness.Kind;
        string? chosenId = isCurrentHarness ? harness.ModelWithId(choice?.ModelId)?.Id : null;
        foreach (AgentModel model in models)
        {
            rows.Add(new PickerRow.Model(harness.Kind, model, IsChosen: model.Id == chosenId));
        }
    }

    private void AddOlderModels(List<PickerRow> rows, HarnessInfo harness)
    {
        List<AgentModel> olderModels = harness.Models.Where(model => model.IsOlder).ToList();
        if (olderModels.Count == 0)
        {
            return;
        }
        string title = showsOlderModels.Value ? "Hide older models" : $"{olderModels.Count} older models";
        rows.Add(new PickerRow.OlderModels(harness.Kind, title));
        if (showsOlderModels.Value)
        {
            AddModels(rows, harness, olderModels);
        }
    }

    // MARK: Drawing the rows

    private UIElement MakeRow(PickerRow row)
    {
        UIElement content = row switch
        {
            PickerRow.Title title => MakeTitle(title.Kind),
            PickerRow.Note note => MakeNote(note.Text),
            PickerRow.NotInstalled missing => MakeMissingAgent(
                missing.Kind, "Not installed",
                Buttons.Main("Install", () => onInstall(missing.Kind)).Named($"Install {missing.Kind.Name()}")),
            PickerRow.NotSignedIn missing => MakeMissingAgent(
                missing.Kind, missing.Kind.UsesApiKey() ? "Needs an API key" : "Not signed in",
                Buttons.Main(missing.Kind.ShortSignInTitle(), () => onSignIn(missing.Kind))
                    .Named(missing.Kind.SignInTitle())),
            PickerRow.Model model => MakeChoice(
                model.AgentModel.Name, model.AgentModel.Details, model.IsChosen,
                new ModelLogo(model.AgentModel, model.Kind), () => Choose(model.AgentModel, model.Kind)),
            PickerRow.OlderModels older => MakeChoice(
                older.Text, "", isChosen: false, new IconTile(Ui.Icon("clock.arrow.circlepath", 16)),
                () => showsOlderModels.Value = !showsOlderModels.Value),
            PickerRow.NoMatch => MakeNote("No model matches."),
            _ => throw new InvalidOperationException("There is no other kind of row.")
        };
        const double listMargin = 12;
        if (row is PickerRow.NoMatch)
        {
            return Ui.Box(content).Margin(listMargin, 0, listMargin, listMargin);
        }
        return MakeFramePart(content, row is PickerRow.Title, row.IsLastOfGroup)
            .Margin(listMargin, 0, listMargin, row.IsLastOfGroup ? 10 : 0);
    }

    /// <summary>
    /// The rows of a company have a frame around them. Each row draws its own part of the frame, because the
    /// rows that are not on screen don't exist.
    /// </summary>
    private static Border MakeFramePart(UIElement content, bool isFirst, bool isLast)
    {
        const double cornerRadius = 12;
        const double space = 6;
        double top = isFirst ? 1 : 0;
        double bottom = isLast ? 1 : 0;
        Border frame = Ui.Box(content).Bordered(Theme.Line).Padding(space, top * space, space, bottom * space);
        frame.BorderThickness = new Thickness(1, top, 1, bottom);
        frame.CornerRadius = new CornerRadius(
            top * cornerRadius, top * cornerRadius, bottom * cornerRadius, bottom * cornerRadius);
        return frame;
    }

    private static Stack MakeTitle(HarnessKind kind)
    {
        return Ui.Row(8,
            Ui.Text(kind.Provider()).Weight(FontWeights.SemiBold),
            Ui.Spacer(),
            Ui.Text(NoteAbout(kind), 12.5, Theme.Soft))
            .Margin(10, 0).Sized(height: 34);
    }

    /// <summary>Stands next to the name of the company.</summary>
    private static string NoteAbout(HarnessKind kind)
    {
        if (kind == HarnessKind.OpenRouter)
        {
            return "Prices per million tokens";
        }
        // OpenCode has the same name as its company, and saying it twice looks like a mistake.
        return kind.Name() == kind.Provider() ? "" : kind.Name();
    }

    private static TextBlock MakeNote(string text) => Ui.Paragraph(text, 13, Theme.Soft).Margin(10, 0, 10, 8);

    /// <summary>Says why an agent has no models, next to the button that solves it.</summary>
    private static Stack MakeMissingAgent(HarnessKind kind, string reason, Button button)
    {
        return Ui.Row(12, new ProviderLogo(kind), Ui.Text(reason, color: Theme.Soft).Grows(), button)
            .Margin(10, 0, 10, 8);
    }

    private static Button MakeChoice(string title, string details, bool isChosen, UIElement icon, Action action)
    {
        Stack texts = Ui.Column(2,
            Ui.Text(title, color: Theme.Ink).Weight(FontWeights.Medium),
            details.Length > 0 ? Ui.Text(details, 12.5, Theme.Soft) : null);
        Stack row = Ui.Row(12,
            icon, texts.Grows(), isChosen ? Ui.Icon("checkmark", 14, 2).Foreground(Theme.Ink) : null);
        Border background = Ui.Box(row, 9).Padding(10, 0).Sized(height: 46);
        var isHovered = new State<bool>(false);
        background.TrackHover(isHovered).Watch(box => box.Background(isHovered.Value ? Theme.Hover : Theme.Clear));
        string name = details.Length > 0 ? $"{title}, {details}" : title;
        return Buttons.Plain(background, action).Named(isChosen ? $"{name}, chosen" : name);
    }
}

/// <summary>One row in the list of models.</summary>
internal abstract record PickerRow
{
    /// <summary>True for the last row of a company.</summary>
    public bool IsLastOfGroup { get; init; }

    /// <summary>The name of the company, above its models.</summary>
    public sealed record Title(HarnessKind Kind) : PickerRow;
    public sealed record Note(HarnessKind Kind, string Text) : PickerRow;
    public sealed record NotInstalled(HarnessKind Kind) : PickerRow;
    public sealed record NotSignedIn(HarnessKind Kind) : PickerRow;
    public sealed record Model(HarnessKind Kind, AgentModel AgentModel, bool IsChosen) : PickerRow;
    /// <summary>Shows or hides the older models.</summary>
    public sealed record OlderModels(HarnessKind Kind, string Text) : PickerRow;
    public sealed record NoMatch : PickerRow;
}

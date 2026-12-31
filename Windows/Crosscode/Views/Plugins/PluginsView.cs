namespace Crosscode;

/// <summary>The installed plugins, and the ones that the user is making.</summary>
public sealed class PluginsView : View
{
    private static AppModel Model => App.Model;

    public PluginsView()
    {
        TextBlock introduction = Ui.Paragraph(
            "Plugins are small apps inside Crosscode. Say what you need, and your agent makes one.", color: Theme.Soft)
            .ShownWhen(() => Model.Plugins.Installed.IsEmpty && OpenDrafts().IsEmpty);
        Stack installed = MakeSection("Installed", Ui.Column(0).ForEach(
            () => Model.Plugins.Installed, plugin => plugin.Id,
            plugin => Dynamic.Show(() => plugin.Value, MakeInstalledRow)))
            .ShownWhen(() => !Model.Plugins.Installed.IsEmpty);
        Stack drafts = MakeSection("Drafts", Ui.Column(0).ForEach(OpenDrafts, draft => draft.Id, MakeDraftRow))
            .ShownWhen(() => !OpenDrafts().IsEmpty);
        Child = Pages.Page(
            "Plugins",
            Ui.Column(48, introduction, installed, drafts),
            Buttons.Main("New plugin", () => Model.Page = new AppPage.NewPlugin(), isPrimary: true));
    }

    /// <summary>A draft that was installed is shown as the installed plugin. "Edit" opens it again.</summary>
    private static ValueList<PluginDraft> OpenDrafts()
    {
        return Model.PluginDrafts.Where(draft => draft.InstalledId is null).ToValueList();
    }

    private static Stack MakeSection(string title, Stack rows)
    {
        TextBlock titleText = Ui.Text(title, 15).Weight(FontWeights.SemiBold).Margin(0, 0, 0, 14);
        return Ui.Column(0, titleText, rows, Ui.HorizontalLine());
    }

    // MARK: Rows

    private static UIElement MakeInstalledRow(InstalledPlugin plugin)
    {
        PluginManifest? manifest = plugin.Package?.Manifest;
        MenuItem[] MakeItems() =>
        [
            new MenuItem("Edit", () => Model.EditPlugin(plugin.Id)) { IsEnabled = plugin.Package is not null },
            new MenuItem("Remove...", () => AskToRemove(plugin)) { IsDestructive = true }
        ];
        Button openButton = Buttons.Main("Open", () => Model.OpenPlugin(plugin.Id));
        openButton.IsEnabled = plugin.Package is not null;
        return MakeRow(
            manifest, plugin.Name, plugin.Problem ?? manifest?.Description ?? "",
            hasProblem: plugin.Problem is not null, note: manifest?.MentionText ?? "",
            onOpen: () => Model.OpenPluginInfo(plugin.Id), MakeMoreButton(plugin.Name, MakeItems), openButton);
    }

    private static UIElement MakeDraftRow(State<PluginDraft> draft)
    {
        Guid sessionId = draft.Value.SessionId;
        // The files can be different each time that the agent has stopped.
        return Dynamic.Show(
            () => (Title: Model.Session(sessionId)?.Title ?? "New plugin", IsWorking: Model.IsWorking(sessionId)),
            shown => MakeDraftRow(draft.Value, shown.Title, shown.IsWorking));
    }

    private static UIElement MakeDraftRow(PluginDraft draft, string title, bool isWorking)
    {
        PluginManifest? manifest = ReadManifest(draft);
        string name = manifest?.Name ?? title;
        MenuItem[] MakeItems() => [new MenuItem("Delete...", () => AskToDelete(draft, name)) { IsDestructive = true }];
        return MakeRow(
            manifest, name, manifest?.Description ?? "Not finished yet", hasProblem: false,
            note: isWorking ? "Working" : "", onOpen: () => Model.OpenPluginDraft(draft.Id),
            MakeMoreButton(title, MakeItems),
            Buttons.Main("Continue", () => Model.OpenPluginDraft(draft.Id)));
    }

    private static PluginManifest? ReadManifest(PluginDraft draft)
    {
        try
        {
            return PluginPackage.Read(draft.Folder).Manifest;
        }
        catch (CrosscodeError)
        {
            // A draft that is not finished yet may have no readable plugin.json.
            return null;
        }
    }

    internal static Button MakeMoreButton(string name, Func<IReadOnlyList<MenuItem>> items)
    {
        return Menus.MenuButton($"More for {name}", Ui.Icon("ellipsis", 16, 2), items, alignsRight: true);
    }

    /// <param name="onOpen">Runs when the user clicks on the row.</param>
    private static Stack MakeRow(
        PluginManifest? manifest, string name, string details, bool hasProblem, string note, Action onOpen,
        params UIElement[] buttons)
    {
        PluginTag? tag = manifest?.Kind == PluginManifestKind.Chat ? new PluginTag("Chat") : null;
        Stack nameRow = Ui.Row(9, Ui.Text(name).Weight(FontWeights.Medium).Shrinks(), tag);
        TextBlock detailsText = Ui.Text(PluginTexts.OnOneLine(details), color: hasProblem ? Theme.Bad : Theme.Soft)
            .Align(HorizontalAlignment.Left).Tip(details);
        TextBlock noteText = Ui.CodeText(note, 12, Theme.Faint);

        Stack information = Ui.Row(14,
            new PluginIcon(manifest),
            Ui.Column(5, nameRow, detailsText).Grows(),
            noteText.Margin(12, 0, 0, 0));
        // As high as the row, so that a click above or below the texts counts too.
        Button rowButton = Buttons.Plain(information, onOpen).Named(name).Align(vertical: VerticalAlignment.Stretch);
        Stack row = Ui.Row(14, rowButton.Grows());
        foreach (UIElement button in buttons)
        {
            row.Children.Add(button);
        }
        return Ui.Column(0, Ui.HorizontalLine(), row.Sized(height: 74));
    }

    // MARK: Questions

    internal static void AskToRemove(InstalledPlugin plugin)
    {
        App.Overlays.Question = new Question
        {
            Title = $"Remove {plugin.Name}?",
            Message = "This also deletes what the plugin saved and all of its versions. "
                + "If you made it here, its draft stays.",
            ConfirmTitle = "Remove",
            IsDestructive = true,
            OnConfirm = _ => Model.RemovePlugin(plugin.Id)
        };
    }

    private static void AskToDelete(PluginDraft draft, string name)
    {
        App.Overlays.Question = new Question
        {
            Title = $"Delete the draft of {name}?",
            Message = "This deletes its files and its conversation. You can't undo this.",
            ConfirmTitle = "Delete",
            IsDestructive = true,
            OnConfirm = _ => Model.RemovePluginDraft(draft)
        };
    }
}

/// <summary>Asks what a new plugin should do.</summary>
public sealed class NewPluginView : View
{
    private static readonly string[] Ideas =
    [
        "Write release notes from my commits, for users or for developers",
        "List all TODO comments in this project, and let me open them",
        "Run my tests and show which ones failed",
        "Show my open pull requests on GitHub with the gh command"
    ];

    private static AppModel Model => App.Model;

    private readonly State<string> message = new("");
    private readonly State<ValueList<DraftImage>> images = new([]);
    /// <summary>Null means the agent of the next new session.</summary>
    private readonly State<AgentChoice?> chosenAgent = new(null);
    private readonly State<Guid?> projectId = new(Model.NewSession.ProjectId);

    public NewPluginView()
    {
        const double largestSpaceAbove = 70;
        var composer = new Composer
        {
            Message = message.Bind(),
            Images = images.Bind(),
            Placeholder = () => "Describe what you want to see and do",
            Agent = FindAgent,
            CanSend = IsReady,
            MinLines = 3,
            OpensListsAbove = false,
            OnChooseAgent = agent => chosenAgent.Value = agent,
            OnSend = Start
        };
        Stack project = Ui.Row(10,
            Ui.Text("Try it with", color: Theme.Soft),
            new PluginProjectMenu(() => projectId.Value, chosenId => projectId.Value = chosenId));
        Stack form = Ui.Column(20,
            Ui.Paragraph("What should your plugin do?", 24).Weight(FontWeights.SemiBold).Margin(0, 0, 0, 4),
            composer,
            project.Margin(8, 0),
            MakeIdeas());

        // In a low window, the space above gets smaller first.
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { MaxHeight = largestSpaceAbove });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(form, 1);
        page.Children.Add(form.Margin(0, 20));
        Border margins = Ui.Box(page.MaxWidth(Layout.ColumnWidth))
            .Padding(Layout.ColumnMargin, Layout.TopBarHeight, Layout.ColumnMargin, 0);
        Child = Ui.Layers(margins, new TopBar(null).Align(vertical: VerticalAlignment.Top));
    }

    private Stack MakeIdeas()
    {
        Stack ideas = Ui.Column(4, Ui.Text("Ideas", 12.5, Theme.Faint).Margin(0, 0, 0, 4));
        foreach (string idea in Ideas)
        {
            Button button = Buttons.Quiet(idea, () => message.Value = idea).Align(HorizontalAlignment.Left);
            // Lines up the text with the title above it, because the button has space around its text.
            ideas.Children.Add(button.Margin(-8, 0, 0, 0));
        }
        return ideas.Margin(8, 14, 0, 0);
    }

    private AgentChoice? FindAgent() => chosenAgent.Value ?? Model.NewSessionAgent;

    private bool IsReady()
    {
        return FindAgent() is { } agent && Model.Harness(agent.Harness)?.IsReady == true;
    }

    private void Start() => Model.StartPlugin(message.Value, images.Value, FindAgent(), projectId.Value);
}

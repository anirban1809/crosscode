namespace Crosscode;

/// <summary>An installed plugin on a page of its own.</summary>
public sealed class PluginPage : View
{
    private const double WidestContent = 960;
    private static AppModel Model => App.Model;

    private readonly string pluginId;
    /// <summary>Only for a chat plugin. A UI plugin keeps its project in the run.</summary>
    private readonly State<Guid?> chatProjectId = new(Model.NewSession.ProjectId);

    public PluginPage(string id)
    {
        pluginId = id;
        Dynamic content = Dynamic.Show(() => (Model.Plugins.Run, FindPackage()?.Manifest), _ => MakeContent());
        content.Watch(view => view.MaxWidth = IsChat() ? Layout.ColumnWidth : WidestContent);
        Child = Ui.Column(0,
            MakeTopBar(),
            Ui.HorizontalLine(),
            Ui.Scroll(Ui.Box(content).Padding(Layout.ColumnMargin, 32)).Grows());
    }

    private PluginPackage? FindPackage() => Model.InstalledPlugin(pluginId)?.Package;

    private bool IsChat() => FindPackage()?.Manifest.Kind == PluginManifestKind.Chat;

    private UIElement? MakeContent()
    {
        if (Model.Plugins.Run is { } run)
        {
            return new PluginRunView(run, "Start again", _ => Model.ReopenPlugin(run.ProjectId));
        }
        if (FindPackage() is not { } package || !IsChat())
        {
            return null;
        }
        return Ui.Column(26,
            new PluginHeading(package.Manifest),
            new PluginForm(() => FindPackage() ?? package, () => chatProjectId.Value, "Start"));
    }

    private TopBar MakeTopBar()
    {
        // Clicks go through the name, so that dragging it moves the window.
        TextBlock name = Ui.Text("", 14.5).Weight(FontWeights.SemiBold).IgnoringClicks();
        name.Watch(shown => shown.Text = FindPackage()?.Manifest.Name ?? pluginId);
        var projectMenu = new PluginProjectMenu(
            () => Model.Plugins.Run?.ProjectId ?? chatProjectId.Value, ChooseProject);
        Stack row = Ui.Row(10,
            name.Shrinks(), Ui.Spacer(), projectMenu, Buttons.Quiet("Edit", () => Model.EditPlugin(pluginId)));
        return new TopBar(row, Layout.ColumnMargin, 14);
    }

    private void ChooseProject(Guid projectId)
    {
        if (Model.Plugins.Run is null)
        {
            chatProjectId.Value = projectId;
        }
        else
        {
            Model.ReopenPlugin(projectId);
        }
    }
}

/// <summary>An installed plugin next to a chat, in the place of the changes.</summary>
public sealed class PluginPanel : View
{
    private static AppModel Model => App.Model;

    public PluginPanel()
    {
        Child = Dynamic.Show(() => Model.Plugins.Run, run => run is null ? null : MakePanel(run));
    }

    private static Border MakePanel(PluginRun run)
    {
        PluginManifest manifest = run.Package.Manifest;
        TextBlock name = Ui.Text(manifest.Name, 14.5).Weight(FontWeights.SemiBold).IgnoringClicks();
        Button closeButton = Buttons.Quiet(Ui.Icon("xmark", 14, 1.7), Model.Plugins.ClosePanel)
            .Named("Close the plugin").Tip("Close");
        var topBar = new TopBar(Ui.Row(8, name.Shrinks(), Ui.Spacer(), closeButton), Layout.SidePanelMargin, 14);
        var content = new PluginRunView(run, "Start again", _ => Model.OpenPlugin(manifest.Id));
        ScrollViewer scroll = Ui.Scroll(Ui.Box(content).Padding(Layout.SidePanelMargin, Layout.SidePanelMargin));
        return Ui.Box(Ui.Column(0, topBar, Ui.HorizontalLine(), scroll.Grows())).Background(Theme.Window);
    }
}

/// <summary>The name of a plugin and what it does.</summary>
public sealed class PluginHeading : View
{
    public PluginHeading(PluginManifest manifest)
    {
        Stack texts = Ui.Column(5,
            Ui.Paragraph(manifest.Name, 17).Weight(FontWeights.SemiBold),
            Ui.Paragraph(manifest.Description, color: Theme.Soft));
        Child = Ui.Row(14, new PluginIcon(manifest, 42), texts.Grows());
    }
}

/// <summary>
/// The questions of a chat plugin. The answers become the first message of a new session,
/// or the next message of a chat.
/// </summary>
public sealed class PluginForm : View
{
    private const int LinesOfLongText = 10;
    private static AppModel Model => App.Model;

    private readonly Func<PluginPackage> package;
    private readonly Func<Guid?> projectId;
    /// <summary>Sends the answers to a chat. Null means that they start a new session.</summary>
    private readonly Action<List<string>>? onSend;
    private readonly Func<bool> canSend;
    /// <summary>Each answer belongs to the question at the same place.</summary>
    private readonly List<State<string>> answers = [];

    /// <summary>
    /// The instructions of the package can change while the form is open. When its questions
    /// change, it needs a new form.
    /// </summary>
    public PluginForm(
        Func<PluginPackage> package, Func<Guid?> projectId, string buttonTitle,
        Action<List<string>>? onSend = null, Func<bool>? canSend = null)
    {
        this.package = package;
        this.projectId = projectId;
        this.onSend = onSend;
        this.canSend = canSend ?? (() => true);

        Stack form = Ui.Column(22);
        foreach (PluginManifestQuestion question in package().Manifest.Questions)
        {
            string startAnswer = question.Options?.FirstOrDefault() ?? "";
            var answer = new State<string>(startAnswer);
            answers.Add(answer);
            form.Children.Add(Ui.Column(9,
                Ui.Paragraph(question.Label).Weight(FontWeights.Medium), MakeField(question, answer.Bind())));
        }
        TextBlock projectNote = Ui.Text("Choose a project first.", color: Theme.Soft)
            .ShownWhen(() => Model.Project(projectId()) is null);
        form.Children.Add(Ui.Row(12,
            Buttons.Main(buttonTitle, Start, isPrimary: true).EnabledWhen(CanStart), projectNote.Shrinks()));
        Child = form;
    }

    private List<string> ReadAnswers() => answers.Select(answer => answer.Value).ToList();

    private bool CanStart()
    {
        bool hasMessage = package().Manifest.FirstMessage(ReadAnswers()) is not null;
        if (onSend is not null)
        {
            return hasMessage && canSend();
        }
        return hasMessage && Model.Project(projectId()) is not null && Model.IsAgentReady;
    }

    private void Start()
    {
        if (onSend is not null)
        {
            onSend(ReadAnswers());
        }
        else
        {
            Model.StartChat(package(), ReadAnswers(), projectId());
        }
    }

    private static FrameworkElement MakeField(PluginManifestQuestion question, Bound<string> answer)
    {
        switch (question.Kind)
        {
            case PluginManifestQuestionKind.Choice:
                IReadOnlyList<string> options = question.Options ?? [];
                return Menus.ChoiceMenu(question.Label, options, answer, option => option)
                    .Align(HorizontalAlignment.Left);
            case PluginManifestQuestionKind.LongText:
                return PluginField.Make(
                    () => question.Label, () => question.Example ?? "", answer, LinesOfLongText);
            default:
                return PluginField.Make(() => question.Label, () => question.Example ?? "", answer);
        }
    }
}

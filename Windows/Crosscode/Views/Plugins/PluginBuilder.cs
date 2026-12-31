namespace Crosscode;

/// <summary>
/// The page on which the user makes a plugin: the chat with the agent on the left, and the plugin on the right.
/// </summary>
public sealed class PluginBuilder : View
{
    private static AppModel Model => App.Model;

    private readonly Func<PluginDraft> draft;
    private readonly Func<ChatSession> session;

    public PluginBuilder(Guid draftId, Func<ChatSession> session)
    {
        this.session = session;
        PluginDraft lastDraft = Model.PluginDraft(draftId)!;
        draft = () =>
        {
            // The draft can already be deleted while this page is still closing.
            lastDraft = Model.PluginDraft(draftId) ?? lastDraft;
            return lastDraft;
        };

        var previewWidth = new Bound<double>(
            () => AppSettings.PluginPreviewWidth, value => AppSettings.PluginPreviewWidth = value);
        Child = new SideBySide(new Conversation(session), () => true, previewWidth, MakeRightSide);
        Loaded += (_, _) => Model.ReloadPluginPreview();
        this.OnChange(IsWorking, isWorking =>
        {
            if (!isWorking)
            {
                Model.ReloadPluginPreview();
            }
        });
    }

    private bool IsWorking() => Model.IsWorking(session().Id);

    private Border MakeRightSide()
    {
        var part = new Bound<PluginBrowserBuilderPart>(
            () => Model.Plugins.BuilderPart, value => Model.Plugins.BuilderPart = value);
        FrameworkElement partBar = Inputs.ChoiceBar(
            "Part", PluginBrowserBuilderParts.All, part, choice => choice.Label(), height: 32);
        Button installButton = Buttons.Main("Install", AskToInstall, isPrimary: true).EnabledWhen(CanInstall);
        // A button that is off does not notice the pointer, so the box around it shows the tip.
        Border installBox = Ui.Box(installButton).Background(Theme.Clear)
            .Tip(() => CanInstall() ? "" : "The preview has to work first");
        var topBar = new TopBar(Ui.Row(6, partBar, Ui.Spacer(), installBox), 18, 14);

        Dynamic content = Dynamic.Show(() => part.Value, chosenPart => chosenPart switch
        {
            PluginBrowserBuilderPart.Preview => new PluginPreview(draft, IsWorking),
            PluginBrowserBuilderPart.Files => new PluginFiles(draft, IsWorking),
            _ => MakePermissions()
        });
        return Ui.Box(Ui.Column(0, topBar, Ui.HorizontalLine(), content.Grows())).Background(Theme.Window);
    }

    private static void AskToInstall()
    {
        if (Model.Plugins.Preview.Package is { } package)
        {
            Model.Plugins.Installation = new PluginBrowserInstallation(package);
        }
    }

    /// <summary>A problem in one action, such as a program that is not installed, does not stop the user.</summary>
    private bool CanInstall()
    {
        if (IsWorking() || Model.Plugins.Preview.Package is not { } package)
        {
            return false;
        }
        if (package.Manifest.Kind == PluginManifestKind.Chat)
        {
            return true;
        }
        return Model.Plugins.Run is { View: not null, HasEnded: false };
    }

    private static ScrollViewer MakePermissions()
    {
        Dynamic list = Dynamic.Show(() => Model.Plugins.Preview.Package, package =>
        {
            if (package is null)
            {
                return Ui.Paragraph("The permissions show up here once the plugin works.", color: Theme.Soft);
            }
            return new PluginPermissionList(package);
        });
        return Ui.Scroll(Ui.Box(list).Padding(Layout.SidePanelMargin, Layout.SidePanelMargin));
    }
}

/// <summary>Shows the plugin as it will look, and runs it.</summary>
internal sealed class PluginPreview : View
{
    private static AppModel Model => App.Model;

    private readonly Func<PluginDraft> draft;
    private readonly Func<bool> isWorking;

    public PluginPreview(Func<PluginDraft> draft, Func<bool> isWorking)
    {
        this.draft = draft;
        this.isWorking = isWorking;

        var projectMenu = new PluginProjectMenu(
            () => draft().PreviewProjectId, projectId => Model.SetPreviewProject(projectId, draft().Id));
        Button restartButton = Buttons.Quiet(
            Ui.Icon("arrow.clockwise", 14, 1.6), () => Model.ReloadPluginPreview(isForced: true))
            .Named("Start the preview again").Tip("Start again").EnabledWhen(() => !isWorking());
        Stack bar = Ui.Row(4, Ui.Text("Uses", 13, Theme.Soft), projectMenu, Ui.Spacer(), restartButton)
            .Margin(18, 0).Sized(height: 44);

        // The kind decides what is shown. A new version of the plugin only changes what is different.
        Dynamic content = Dynamic.Show(() => Model.Plugins.Preview.GetType(), _ => MakeContent());
        Border frame = Ui.Box(content, 12).Bordered().Padding(20, 20).Margin(18, 0, 18, 18)
            .Align(vertical: VerticalAlignment.Top);
        Child = Ui.Column(0, bar, Ui.Scroll(frame).Grows());
    }

    private UIElement MakeContent() => Model.Plugins.Preview switch
    {
        PluginBrowserPreview.Ready ready => MakePlugin(ready.ReadyPackage),
        PluginBrowserPreview.Broken => Dynamic.Show(
            () => (Model.Plugins.Preview as PluginBrowserPreview.Broken)?.Message,
            message => message is null ? null : MakeProblem(message)),
        _ => MakeEmptyNote()
    };

    private Stack MakeEmptyNote()
    {
        TextBlock text = Ui.Paragraph("", color: Theme.Soft);
        text.Watch(shown => shown.Text = isWorking()
            ? "Your agent is making the plugin."
            : "The plugin shows up here once your agent has made it.");
        return Ui.Row(10, Inputs.Spinner().ShownWhen(isWorking), text.Grows());
    }

    private PluginProblemView MakeProblem(string message)
    {
        var problem = new PluginProblem(message);
        return new PluginProblemView(
            "The preview can't be shown", problem, "Fix this", () => Model.AskToFix(problem, draft()),
            () => !isWorking());
    }

    private Stack MakePlugin(PluginPackage firstPackage)
    {
        PluginPackage lastPackage = firstPackage;
        PluginPackage Package()
        {
            lastPackage = Model.Plugins.Preview.Package ?? lastPackage;
            return lastPackage;
        }
        Dynamic heading = Dynamic.Show(() => Package().Manifest, manifest => new PluginHeading(manifest));
        Dynamic running = Dynamic.Show(() => Model.Plugins.Run, run => run is null ? null : new PluginRunView(
            run, "Fix this", problem => Model.AskToFix(problem, draft()), () => !isWorking()));
        // New questions need new, empty answers.
        Dynamic form = Dynamic.Show(
            () => QuestionsOf(Package()),
            questions => questions is null ? null : new PluginForm(
                Package, () => draft().PreviewProjectId, "Try it in a new session"));
        return Ui.Column(20, heading, running, form);
    }

    /// <summary>Null for a UI plugin.</summary>
    private static ValueList<PluginManifestQuestion>? QuestionsOf(PluginPackage package)
    {
        return package.Manifest.Kind == PluginManifestKind.Chat ? package.Manifest.Questions : null;
    }
}

/// <summary>The files that the agent wrote. They can only be read here.</summary>
internal sealed class PluginFiles : View
{
    private sealed record ShownFile(string Name, string Text);

    private static AppModel Model => App.Model;

    private readonly Func<PluginDraft> draft;
    /// <summary>Null until the files have been read.</summary>
    private readonly State<ValueList<ShownFile>?> files = new(null);

    public PluginFiles(Func<PluginDraft> draft, Func<bool> isWorking)
    {
        this.draft = draft;
        TextBlock emptyNote = Ui.Text("There are no files yet.", color: Theme.Soft)
            .ShownWhen(() => files.Value is { IsEmpty: true });
        Stack list = Ui.Column(24).ForEach(() => files.Value ?? [], file => file.Name, MakeFile);
        Button showButton = Buttons.Main("Show in File Explorer", () => Model.ShowInExplorer(draft().Folder))
            .Align(HorizontalAlignment.Left);
        Stack content = Ui.Column(24, emptyNote, list.ShownWhen(() => files.Value is { IsEmpty: false }), showButton);
        Child = Ui.Scroll(Ui.Box(content).Padding(Layout.SidePanelMargin, Layout.SidePanelMargin));

        Loaded += (_, _) => WindowThread.Start(ReadFiles);
        this.OnChange(isWorking, _ => WindowThread.Start(ReadFiles));
    }

    private static UIElement MakeFile(State<ShownFile> file)
    {
        string name = file.Value.Name;
        TextBlock title = Ui.CodeText(name).Weight(FontWeights.Medium);
        TextBlock text = Ui.Paragraph("", 12).UsingCodeFont().Watch(shown => shown.Text = file.Value.Text).Selectable();
        return Ui.Column(10,
            Ui.Row(8, new FileIcon(name), title.Shrinks()),
            Ui.Box(text, 8).Background(Theme.CodeBlock).Padding(14, 14));
    }

    private async Task ReadFiles()
    {
        List<ShownFile> foundFiles = [];
        foreach (string name in PluginPackage.AllFiles)
        {
            try
            {
                string text = await File.ReadAllTextAsync(Path.Combine(draft().Folder, name));
                foundFiles.Add(new ShownFile(name, text));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // No plugin has all of these files.
            }
        }
        files.Value = foundFiles.ToValueList();
    }
}

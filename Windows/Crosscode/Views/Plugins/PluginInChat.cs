namespace Crosscode;

/// <summary>A plugin between the messages of a chat. The user works with it right there.</summary>
public sealed class PluginInChat : View
{
    private const double IconSize = 26;
    private const double HeadingHeight = 50;
    private static AppModel Model => App.Model;

    private readonly Func<ChatSession> session;
    private readonly ChatItem item;
    private readonly PluginUse use;

    public PluginInChat(Func<ChatSession> session, ChatItem item, PluginUse use)
    {
        this.session = session;
        this.item = item;
        this.use = use;

        Dynamic content = Dynamic.Show(() => (FindPlugin()?.Package, FindPlugin()?.Problem, FindRun()), _ => MakeContent());
        Child = Ui.Box(Ui.Column(0, MakeHeading(), content), Layout.CardCorner)
            .Bordered(Theme.Line).Named($"Plugin: {use.Name}");
    }

    private InstalledPlugin? FindPlugin() => Model.InstalledPlugin(use.PluginId);

    /// <summary>Null after a restart of the app, until the user opens the plugin again.</summary>
    private PluginRun? FindRun() => Model.Plugins.RunsInChats[item.Id];

    private Stack MakeHeading()
    {
        Dynamic icon = Dynamic.Show(
            () => FindPlugin()?.Package?.Manifest, manifest => new PluginIcon(manifest, IconSize));
        TextBlock name = Ui.Text("").Weight(FontWeights.SemiBold);
        name.Watch(shown => shown.Text = FindPlugin()?.Name ?? use.Name);
        TextBlock request = Ui.Text(use.Request, color: Theme.Soft).Tip(use.Request);
        Dynamic openAgain = Dynamic.When(CanOpenAgain, () => Buttons.Quiet("Open again", Start));
        Button remove = Buttons.Quiet(Ui.Icon("xmark", 11), () => Model.CloseInChat(item, session().Id))
            .Tip("Remove from this chat").Named($"Remove {use.Name} from this chat");
        return Ui.Row(10, icon, name, request.Shrinks(), Ui.Spacer(), openAgain, remove)
            .Sized(height: HeadingHeight).Margin(Layout.CardMargin, 0, 10, 0);
    }

    private bool CanOpenAgain()
    {
        return FindRun() is null && FindPlugin()?.Package?.Manifest.Kind == PluginManifestKind.Ui;
    }

    /// <summary>Null when there is only the heading, for a plugin that is not open.</summary>
    private UIElement? MakeContent()
    {
        if (FindPlugin()?.Package is not { } package)
        {
            string problem = FindPlugin()?.Problem ?? "This plugin is not installed any more.";
            return AddLine(Ui.Paragraph(problem, color: Theme.Soft));
        }
        if (package.Manifest.Kind == PluginManifestKind.Chat)
        {
            return AddLine(new PluginForm(
                () => package, () => session().ProjectId, "Send",
                onSend: answers => Model.SendForm(package, answers, item, session().Id),
                canSend: () => !Model.IsWorking(session().Id)));
        }
        if (FindRun() is not { } run)
        {
            return null;
        }
        return AddLine(new PluginRunView(run, "Start again", _ => Start()));
    }

    private static Stack AddLine(FrameworkElement content)
    {
        return Ui.Column(0, Ui.HorizontalLine(), content.Margin(Layout.CardMargin, Layout.CardMargin));
    }

    private void Start() => Model.RunInChat(item, session().Id);
}

namespace Crosscode;

/// <summary>Everything about one installed plugin: what it is for, who made it, and its versions.</summary>
public sealed class PluginInfoView : View
{
    private const double DetailsWidth = 190;
    private static AppModel Model => App.Model;

    private readonly string pluginId;

    public PluginInfoView(string pluginId)
    {
        this.pluginId = pluginId;
        // The plugin is different after the user went back to an earlier version.
        Child = Dynamic.Show(() => Model.InstalledPlugin(pluginId), MakePage);
    }

    private FrameworkElement MakePage(InstalledPlugin? plugin)
    {
        PluginManifest? manifest = plugin?.Package?.Manifest;
        var part = new Bound<PluginBrowserInfoPart>(
            () => Model.Plugins.InfoPart, value => Model.Plugins.InfoPart = value);
        FrameworkElement partBar = Inputs.ChoiceBar(
            "Part", PluginBrowserInfoParts.All, part, choice => choice.Label(), height: 32)
            .Align(HorizontalAlignment.Left);
        Dynamic content = Dynamic.Show(() => part.Value, chosenPart => chosenPart switch
        {
            PluginBrowserInfoPart.Readme => MakeReadme(plugin?.Package),
            PluginBrowserInfoPart.Versions => new PluginVersionList(pluginId, isUsable: plugin?.Package is not null),
            _ => MakePermissions(plugin?.Package)
        });
        FrameworkElement details = new PluginDetails(manifest)
            .Sized(width: DetailsWidth).Align(vertical: VerticalAlignment.Top);
        Stack parts = Ui.Row(40,
            Ui.Column(24, partBar, content).Align(vertical: VerticalAlignment.Top).Grows(), details);
        return Pages.Page(
            plugin?.Name ?? pluginId,
            Ui.Column(28, MakeHeading(plugin), Ui.HorizontalLine(), parts),
            plugin is null ? null : MakeButtons(plugin),
            onBack: Model.OpenPlugins);
    }

    private static Stack MakeButtons(InstalledPlugin plugin)
    {
        MenuItem[] MakeItems() =>
        [
            new MenuItem("Edit", () => Model.EditPlugin(plugin.Id)) { IsEnabled = plugin.Package is not null },
            new MenuItem("Remove...", () => PluginsView.AskToRemove(plugin)) { IsDestructive = true }
        ];
        Button openButton = Buttons.Main("Open", () => Model.OpenPlugin(plugin.Id), isPrimary: true);
        openButton.IsEnabled = plugin.Package is not null;
        return Ui.Row(14, PluginsView.MakeMoreButton(plugin.Name, MakeItems), openButton);
    }

    private static Stack MakeHeading(InstalledPlugin? plugin)
    {
        PluginManifest? manifest = plugin?.Package?.Manifest;
        ThemeColor color = plugin?.Problem is null ? Theme.Soft : Theme.Bad;
        TextBlock description = Ui.Paragraph(plugin?.Problem ?? manifest?.Description ?? "", color: color)
            .Selectable().Align(vertical: VerticalAlignment.Center);
        return Ui.Row(14, new PluginIcon(manifest, size: 42), description.Grows());
    }

    private static TextBlock MakeNote(string text) => Ui.Paragraph(text, color: Theme.Soft);

    private UIElement MakeReadme(PluginPackage? package)
    {
        if (package is null)
        {
            // The versions are read after the page is on screen.
            return Dynamic.Show(
                () => Model.Plugins.Versions is { IsEmpty: false },
                hasVersions => MakeNote(hasVersions
                    ? "The plugin can't be read. Under Versions, you can go back to one that worked."
                    : "The plugin can't be read. If you still have its files, install it again."));
        }
        if (package.Readme != "")
        {
            return new MarkdownText(() => package.Readme);
        }
        Button askButton = Buttons.Main("Ask your agent to write it", () => Model.AskForReadmeOf(pluginId))
            .Align(HorizontalAlignment.Left).EnabledWhen(() => Model.IsAgentReady);
        return Ui.Column(14,
            MakeNote("This plugin has no README.md yet. It tells you what the plugin does and how to use it."),
            askButton);
    }

    private static UIElement MakePermissions(PluginPackage? package)
    {
        return package is null
            ? MakeNote("The permissions can't be shown until the plugin works again.")
            : new PluginPermissionList(package);
    }
}

/// <summary>Facts about a plugin, such as its author.</summary>
internal sealed class PluginDetails : View
{
    /// <summary>The manifest is null when the plugin can't be read.</summary>
    public PluginDetails(PluginManifest? manifest)
    {
        if (manifest is null)
        {
            return;
        }
        Stack list = Ui.Column(18,
            MakeRow("Author", MakeAuthor(manifest.Author)),
            MakeRow("Version", MakeText(manifest.PluginVersion ?? "No number")),
            // The versions are read after the page is on screen.
            Dynamic.Show(() => App.Model.Plugins.Versions?.FirstOrDefault()?.Date, MakeUpdatedRow));
        if (!string.IsNullOrEmpty(manifest.License))
        {
            list.Children.Add(MakeRow("License", MakeText(manifest.License)));
        }
        if (PluginManifest.WebPage(manifest.Homepage) is { } homepage)
        {
            list.Children.Add(MakeRow("Website", MakeLink(homepage.Host, homepage)));
        }
        list.Children.Add(MakeRow("Use it in a chat", Ui.CodeText(manifest.MentionText).Selectable()));
        if (manifest.Kind == PluginManifestKind.Ui)
        {
            string place = manifest.Place == PluginManifestPlace.Panel ? "A panel next to a chat" : "Its own page";
            list.Children.Add(MakeRow("Opens in", MakeText(place)));
        }
        Child = list;
    }

    private static Stack MakeRow(string title, UIElement value)
    {
        return Ui.Column(5, Ui.Text(title, 12.5, Theme.Soft), value);
    }

    private static TextBlock MakeText(string text) => Ui.Paragraph(text).Selectable();

    private static Button MakeLink(string title, Uri page)
    {
        return Buttons.TextLink(title, () => WebLinks.Open(page.AbsoluteUri))
            .Align(HorizontalAlignment.Left).Tip(page.AbsoluteUri);
    }

    private static Stack? MakeUpdatedRow(DateTimeOffset? date)
    {
        if (date is null)
        {
            return null;
        }
        return MakeRow("Updated", Ui.Text(TimeText.Since(date.Value)).Tip(TimeText.Full(date.Value)));
    }

    private static UIElement MakeAuthor(PluginManifestAuthor? author)
    {
        if (author is null)
        {
            return Ui.Text("Not given");
        }
        UIElement name = MakeText(author.Name);
        if (PluginManifest.WebPage(author.Website) is { } website)
        {
            name = MakeLink(author.Name, website);
        }
        TextBlock? email = null;
        if (!string.IsNullOrEmpty(author.Email))
        {
            email = Ui.Text(author.Email, color: Theme.Soft).Selectable().Tip(author.Email);
        }
        return Ui.Column(5, name, email);
    }
}

/// <summary>Every version that was installed. The user can see what changed, and go back.</summary>
internal sealed class PluginVersionList : View
{
    private static PluginBrowser Plugins => App.Model.Plugins;

    /// <summary>
    /// "isUsable" is false when the installed files can't be used.
    /// Going back to the newest version then helps too.
    /// </summary>
    public PluginVersionList(string pluginId, bool isUsable)
    {
        Child = Dynamic.Show(
            () => (Plugins.VersionsProblem, Plugins.Versions),
            shown => MakeContent(shown.VersionsProblem, shown.Versions, pluginId, isUsable));
    }

    private static UIElement MakeContent(
        string? problem, ValueList<PluginVersion>? versions, string pluginId, bool isUsable)
    {
        if (problem is not null)
        {
            return Ui.Paragraph(problem, color: Theme.Bad).Selectable();
        }
        if (versions is null)
        {
            return Inputs.Spinner().Align(HorizontalAlignment.Left);
        }
        if (versions.IsEmpty)
        {
            return Ui.Paragraph(
                "There are no versions yet. Crosscode keeps one each time that you install the plugin.",
                color: Theme.Soft);
        }
        Stack list = Ui.Column(0);
        foreach (PluginVersion version in versions)
        {
            bool isNewest = version == versions[0];
            if (!isNewest)
            {
                list.Children.Add(Ui.HorizontalLine());
            }
            list.Children.Add(new PluginVersionRow(pluginId, version, isInstalled: isUsable && isNewest));
        }
        return list;
    }
}

internal sealed class PluginVersionRow : View
{
    private static AppModel Model => App.Model;

    private readonly string pluginId;
    private readonly PluginVersion version;
    private readonly State<bool> isShowingChanges = new(false);
    /// <summary>Null until the user asks for them.</summary>
    private readonly State<ValueList<FileDiff>?> changes = new(null);

    public PluginVersionRow(string pluginId, PluginVersion version, bool isInstalled)
    {
        this.pluginId = pluginId;
        this.version = version;
        const double linkSize = 13;
        Stack titleRow = Ui.Row(9,
            Ui.Text(version.Number ?? "No number").Weight(FontWeights.Medium).Shrinks(),
            isInstalled ? new PluginTag("Installed") : null,
            Ui.Spacer(),
            Ui.Text(TimeText.Since(version.Date), color: Theme.Faint).Tip(TimeText.Full(version.Date)));
        Dynamic changesLink = Dynamic.Show(
            () => isShowingChanges.Value,
            isShown => Buttons.TextLink(isShown ? "Hide changes" : "Show changes", ShowOrHideChanges, linkSize));
        Button? backLink = null;
        if (!isInstalled)
        {
            backLink = Buttons.TextLink(
                "Go back to this version", () => Model.AskToGoBack(version, pluginId), linkSize);
        }
        Dynamic shownChanges = Dynamic.Show(
            () => (IsShown: isShowingChanges.Value, Files: changes.Value),
            shown => shown.IsShown ? MakeChanges(shown.Files) : null);
        Stack content = Ui.Column(8,
            titleRow,
            Ui.Paragraph(version.Note, color: Theme.Soft).Selectable(),
            Ui.Row(16, changesLink, backLink),
            shownChanges);
        Child = content.Margin(0, 16);
    }

    private static UIElement MakeChanges(ValueList<FileDiff>? files)
    {
        if (files is null)
        {
            return Inputs.Spinner().Align(HorizontalAlignment.Left);
        }
        return Ui.Box(PluginTexts.Diff(files)).Padding(0, 6, 0, 0);
    }

    private void ShowOrHideChanges()
    {
        isShowingChanges.Value = !isShowingChanges.Value;
        if (isShowingChanges.Value && changes.Value is null)
        {
            WindowThread.Start(ReadChanges);
        }
    }

    private async Task ReadChanges()
    {
        changes.Value = await Model.ChangesIn(version, pluginId);
        if (changes.Value is null)
        {
            // The user already sees why.
            isShowingChanges.Value = false;
        }
    }
}

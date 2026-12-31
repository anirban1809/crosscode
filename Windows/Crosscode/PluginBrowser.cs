namespace Crosscode;

public enum PluginBrowserBuilderPart
{
    Preview,
    Files,
    Permissions
}

public static class PluginBrowserBuilderParts
{
    public static readonly PluginBrowserBuilderPart[] All = Enum.GetValues<PluginBrowserBuilderPart>();

    public static string Label(this PluginBrowserBuilderPart part) => part.ToString();
}

/// <summary>The parts of the page about a plugin.</summary>
public enum PluginBrowserInfoPart
{
    Readme,
    Versions,
    Permissions
}

public static class PluginBrowserInfoParts
{
    public static readonly PluginBrowserInfoPart[] All = Enum.GetValues<PluginBrowserInfoPart>();

    public static string Label(this PluginBrowserInfoPart part)
    {
        return part == PluginBrowserInfoPart.Readme ? "About" : part.ToString();
    }
}

/// <summary>The plugin that the user is asked about right now, exactly as it will be installed.</summary>
/// <param name="EarlierVersion">
/// The version that the user wants to go back to. Null for a new plugin or an update.
/// </param>
public sealed record PluginBrowserInstallation(PluginPackage Package, PluginVersion? EarlierVersion = null);

/// <summary>Whether the plugin that the user is making can be shown.</summary>
public abstract record PluginBrowserPreview
{
    /// <summary>The agent has not written a plugin.json yet.</summary>
    public sealed record Empty : PluginBrowserPreview;
    public sealed record Ready(PluginPackage ReadyPackage) : PluginBrowserPreview;
    public sealed record Broken(string Message) : PluginBrowserPreview;

    /// <summary>Null when there is nothing to show.</summary>
    public PluginPackage? Package => (this as Ready)?.ReadyPackage;
}

/// <summary>Holds the installed plugins, and the ones that are open.</summary>
public sealed class PluginBrowser : Observable
{
    public ValueList<InstalledPlugin> Installed { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>The UI plugin that is open on a page or in a panel. Only one is open at a time.</summary>
    public PluginRun? Run { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Whether the open plugin stands next to a chat.</summary>
    public bool IsPanelOpen { get => Get(field); private set => Set(ref field, value); }

    /// <summary>
    /// The UI plugins that are open in chats, by the id of their entry in the chat.
    /// These stay open when the user looks at another page.
    /// </summary>
    public ObservableMap<Guid, PluginRun> RunsInChats { get; } = new();

    public PluginBrowserPreview Preview { get => Get(field); set => Set(ref field, value); } =
        new PluginBrowserPreview.Empty();

    public PluginBrowserBuilderPart BuilderPart { get => Get(field); set => Set(ref field, value); }

    /// <summary>Null when there is no question on screen.</summary>
    public PluginBrowserInstallation? Installation { get => Get(field); set => Set(ref field, value); }

    public PluginBrowserInfoPart InfoPart { get => Get(field); set => Set(ref field, value); }
    /// <summary>The versions of the plugin that the user looks at. Null until they have been read.</summary>
    public ValueList<PluginVersion>? Versions { get => Get(field); set => Set(ref field, value); }
    /// <summary>Why the versions can't be shown. Null when they can.</summary>
    public string? VersionsProblem { get => Get(field); set => Set(ref field, value); }

    /// <summary>What the user allowed in the preview of each draft. It is forgotten when the app closes.</summary>
    private readonly Dictionary<Guid, IReadOnlySet<PluginAccess>> acceptedAccess = [];

    public void Open(PluginRun newRun, PluginServices services, bool asPanel = false)
    {
        Run?.Stop();
        Run = newRun;
        IsPanelOpen = asPanel;
        newRun.Start(services);
    }

    public void Close()
    {
        Run?.Stop();
        Run = null;
        IsPanelOpen = false;
        Preview = new PluginBrowserPreview.Empty();
        BuilderPart = PluginBrowserBuilderPart.Preview;
    }

    /// <summary>Forgets the versions, because they belong to another plugin or have changed.</summary>
    public void ForgetVersions()
    {
        Versions = null;
        VersionsProblem = null;
    }

    public void ClosePanel()
    {
        if (IsPanelOpen)
        {
            Close();
        }
    }

    // MARK: In chats

    public void OpenInChat(PluginRun newRun, PluginServices services, Guid itemId)
    {
        RunsInChats[itemId]?.Stop();
        RunsInChats[itemId] = newRun;
        newRun.Start(services);
    }

    /// <summary>Stops the plugins that are in these entries. Other entries are ignored.</summary>
    public void CloseInChat(IEnumerable<ChatItem> items)
    {
        foreach (ChatItem item in items)
        {
            CloseInChat(item.Id);
        }
    }

    private void CloseInChat(Guid itemId)
    {
        RunsInChats[itemId]?.Stop();
        RunsInChats[itemId] = null;
    }

    /// <summary>Stops this plugin in every chat.</summary>
    public void CloseInChats(string pluginId)
    {
        foreach (Guid itemId in RunsInChats.Keys)
        {
            if (RunsInChats[itemId]?.Package.Manifest.Id == pluginId)
            {
                CloseInChat(itemId);
            }
        }
    }

    public void CloseAllInChats()
    {
        foreach (Guid itemId in RunsInChats.Keys)
        {
            CloseInChat(itemId);
        }
    }

    // MARK: Preview

    /// <summary>Stops the preview, and remembers what the user allowed in it.</summary>
    public void ClosePreview(Guid draftId)
    {
        if (Run is { } run)
        {
            acceptedAccess[draftId] = run.AcceptedAccess;
            run.Stop();
        }
        Run = null;
    }

    public IReadOnlySet<PluginAccess> AcceptedAccessOf(Guid draftId)
    {
        return acceptedAccess.GetValueOrDefault(draftId) ?? new HashSet<PluginAccess>();
    }
}

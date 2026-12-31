namespace Crosscode;

/// <summary>The page that is open next to the sidebar.</summary>
public abstract record AppPage
{
    public sealed record NewSession : AppPage;
    public sealed record Session(Guid Id) : AppPage;
    public sealed record Projects : AppPage;
    /// <summary>Null means a new environment.</summary>
    public sealed record Environment(Guid ProjectId, WorkEnvironment? WorkEnvironment) : AppPage;
    /// <summary>Projects that other agents already know.</summary>
    public sealed record ImportProjects : AppPage;
    public sealed record Skills : AppPage;
    public sealed record Plugins : AppPage;
    /// <summary>Asks what a new plugin should do.</summary>
    public sealed record NewPlugin : AppPage;
    /// <summary>An installed plugin, by its id.</summary>
    public sealed record Plugin(string Id) : AppPage;
    /// <summary>What an installed plugin is for and who made it, by its id.</summary>
    public sealed record PluginInfo(string Id) : AppPage;
    /// <summary>A plugin that the user is making, with its preview.</summary>
    public sealed record PluginDraft(Guid Id) : AppPage;
    public sealed record Settings(SettingsPage Page) : AppPage;
}

/// <summary>Settings has a page for each topic. The sidebar lists them in this order.</summary>
public enum SettingsPage
{
    Appearance,
    Sessions,
    Editor,
    Agents,
    Languages,
    Files
}

public static class SettingsPages
{
    public static readonly SettingsPage[] All = Enum.GetValues<SettingsPage>();

    public static string Label(this SettingsPage page) =>
        page == SettingsPage.Languages ? "Git and languages" : page.ToString();

    public static string Icon(this SettingsPage page) => page switch
    {
        SettingsPage.Appearance => "paintpalette",
        SettingsPage.Sessions => "bubble.left",
        SettingsPage.Editor => "curlybraces",
        SettingsPage.Agents => "cpu",
        SettingsPage.Languages => "wrench",
        _ => "folder"
    };
}

/// <summary>The two ways to work. Threads from the editor don't show up in the chat view.</summary>
public enum MainViewKind
{
    Chat,
    /// <summary>Code on the left, with threads about it on the right. The user sees this as "Editor".</summary>
    Code
}

public static class MainViewKinds
{
    public static readonly MainViewKind[] All = Enum.GetValues<MainViewKind>();

    public static string Label(this MainViewKind view) => view == MainViewKind.Chat ? "Chat" : "Editor";

    public static string Icon(this MainViewKind view)
    {
        return view == MainViewKind.Chat ? "bubble.left" : "chevron.left.forwardslash.chevron.right";
    }
}

public enum AppSheet
{
    NewProject
}

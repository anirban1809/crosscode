using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crosscode;

/// <summary>Which part of the window a terminal gets.</summary>
public enum TerminalPlace
{
    Right,
    Below
}

/// <summary>
/// The user's choices. They are saved in settings.json, in Crosscode's own folder.
/// Views that read one of these here are brought up to date when it changes.
/// </summary>
public static class AppSettings
{
    public const WorkPlace StandardWorkPlace = WorkPlace.ProjectFolder;
    public const string StandardBranchPrefix = "crosscode";
    public const double StandardChatTextSize = 14.5;
    public const double StandardCodeTextSize = 12.5;
    public const double StandardTerminalTextSize = 12.5;

    private static readonly SettingsFile File = new();

    /// <summary>
    /// For one launch only, such as for screenshots. Nothing is saved after this.
    /// Example of an argument: --set appearance=Dark
    /// </summary>
    public static void UseForThisLaunch(string name, string value) => File.UseForThisLaunch(name, value);

    /// <summary>Calls the action each time that the setting changes.</summary>
    internal static void WhenChanged(string name, Action action) => File.WhenChanged(name, action);

    /// <summary>Writes the file right away. Called when the app closes.</summary>
    public static void SaveNow() => File.SaveNow();

    // MARK: Appearance

    public static Appearance Appearance
    {
        get => File.Read(Appearance.System);
        set => File.Save(value);
    }

    public static AppColorScheme ColorScheme
    {
        get => File.Read(AppColorScheme.Crosscode);
        set => File.Save(value);
    }

    public static double ZoomPercent
    {
        get => File.Read(Zoom.NormalPercent);
        set => File.Save(value);
    }

    public static double ChatTextSize
    {
        get => File.Read(StandardChatTextSize);
        set => File.Save(value);
    }

    public static double CodeTextSize
    {
        get => File.Read(StandardCodeTextSize);
        set => File.Save(value);
    }

    public static double TerminalTextSize
    {
        get => File.Read(StandardTerminalTextSize);
        set => File.Save(value);
    }

    // MARK: New sessions

    /// <summary>Null means: use the first agent that is ready.</summary>
    public static AgentChoice? Agent
    {
        get => File.Read<AgentChoice?>(null);
        set => File.Save(value);
    }

    public static SessionMode Mode
    {
        get => File.Read(SessionMode.Edit);
        set => File.Save(value);
    }

    public static PermissionMode PermissionMode
    {
        get => File.Read(PermissionModes.Standard);
        set => File.Save(value);
    }

    public static WorkPlace WorkPlace
    {
        get => File.Read(StandardWorkPlace);
        set => File.Save(value);
    }

    public static string BranchPrefix
    {
        get => File.Read(StandardBranchPrefix);
        set => File.Save(value);
    }

    // MARK: Behavior. These are on until the user turns them off.

    public static bool RunsChecks
    {
        get => File.Read(true);
        set => File.Save(value);
    }

    public static bool OpensChanges
    {
        get => File.Read(true);
        set => File.Save(value);
    }

    public static bool SuggestsActions
    {
        get => File.Read(true);
        set => File.Save(value);
    }

    public static bool UsesLanguageServers
    {
        get => File.Read(true);
        set => File.Save(value);
    }

    /// <summary>The languages for which the user does not want to be asked again about installing a server.</summary>
    public static ValueList<string> HiddenServerOffers
    {
        get => File.Read(ValueList<string>.Empty);
        set => File.Save(value);
    }

    /// <summary>The languages that the user does not want to be asked about again when a project uses them.</summary>
    public static ValueList<string> HiddenToolOffers
    {
        get => File.Read(ValueList<string>.Empty);
        set => File.Save(value);
    }

    // MARK: How the window looks

    public static MainViewKind MainView
    {
        get => File.Read(MainViewKind.Chat);
        set => File.Save(value);
    }

    public static SessionGrouping Grouping
    {
        get => File.Read(SessionGrouping.Project);
        set => File.Save(value);
    }

    /// <summary>Whether the sidebar shows the usage of each agent, and not only the average.</summary>
    public static bool ShowsEachAgent
    {
        get => File.Read(false);
        set => File.Save(value);
    }

    public static TerminalPlace TerminalPlace
    {
        get => File.Read(TerminalPlace.Below);
        set => File.Save(value);
    }

    /// <summary>The path of the shell for new terminals. Empty means that Crosscode picks the best one.</summary>
    public static string TerminalShell
    {
        get => File.Read("");
        set => File.Save(value);
    }

    public static double SidebarWidth
    {
        get => File.Read(Layout.SidebarWidth);
        set => File.Save(value);
    }

    public static double ChangesWidth
    {
        get => File.Read(Layout.ChangesWidth);
        set => File.Save(value);
    }

    public static double SkillListWidth
    {
        get => File.Read(Layout.SkillListWidth);
        set => File.Save(value);
    }

    public static double PluginPreviewWidth
    {
        get => File.Read(Layout.PluginPreviewWidth);
        set => File.Save(value);
    }

    public static double CodeChatWidth
    {
        get => File.Read(Layout.CodeChatWidth);
        set => File.Save(value);
    }

    public static double TerminalWidth
    {
        get => File.Read(Layout.TerminalWidth);
        set => File.Save(value);
    }

    public static double TerminalHeight
    {
        get => File.Read(Layout.TerminalHeight);
        set => File.Save(value);
    }

    /// <summary>Where the window was. Null until it was closed for the first time.</summary>
    public static WindowPlace? WindowPlace
    {
        get => File.Read<WindowPlace?>(null);
        set => File.Save(value);
    }
}

public sealed record WindowPlace(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>Reads and writes settings.json. The name of a property is the name of its setting.</summary>
internal sealed class SettingsFile : Observable
{
    private readonly string path = Path.Combine(Storage.Standard().Folder, "settings.json");
    private readonly JsonObject values;
    private readonly Dictionary<string, object?> readValues = [];
    private readonly List<(string Name, Action Action)> listeners = [];
    private bool isSavePlanned;
    private bool isOnlyForThisLaunch;

    public SettingsFile()
    {
        values = ReadFile();
    }

    public T Read<T>(T standardValue, [CallerMemberName] string name = "")
    {
        NoteUse(name);
        if (readValues.TryGetValue(name, out object? knownValue))
        {
            return (T)knownValue!;
        }
        T value = standardValue;
        if (values[KeyFor(name)] is { } savedValue)
        {
            try
            {
                value = savedValue.Deserialize<T>(Json.Options) ?? standardValue;
            }
            catch (JsonException)
            {
                // Someone edited the file by hand. The standard value always works.
            }
        }
        readValues[name] = value;
        return value;
    }

    public void Save<T>(T value, [CallerMemberName] string name = "")
    {
        if (readValues.TryGetValue(name, out object? knownValue) && Equals(knownValue, value))
        {
            return;
        }
        readValues[name] = value;
        values[KeyFor(name)] = JsonSerializer.SerializeToNode(value, Json.Options);
        NoteChange(name);
        foreach ((string listenerName, Action action) in listeners.ToList())
        {
            if (listenerName == name)
            {
                action();
            }
        }
        PlanSaving();
    }

    public void WhenChanged(string name, Action action) => listeners.Add((name, action));

    public void UseForThisLaunch(string name, string value)
    {
        isOnlyForThisLaunch = true;
        if (bool.TryParse(value, out bool flag))
        {
            values[KeyFor(name)] = flag;
        }
        else if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out double number))
        {
            values[KeyFor(name)] = number;
        }
        else
        {
            values[KeyFor(name)] = value;
        }
    }

    private static string KeyFor(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private JsonObject ReadFile()
    {
        try
        {
            return Json.ReadObject(File.ReadAllText(path)) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // There is no file until the user changes something.
            return [];
        }
    }

    /// <summary>Dragging a line changes its setting many times, so this waits a moment before it saves.</summary>
    private async void PlanSaving()
    {
        if (isSavePlanned || isOnlyForThisLaunch)
        {
            return;
        }
        isSavePlanned = true;
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        isSavePlanned = false;
        SaveNow();
    }

    public void SaveNow()
    {
        if (isOnlyForThisLaunch)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string newFile = path + ".new";
            File.WriteAllText(newFile, values.ToJsonString(Json.Options));
            File.Move(newFile, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The choice still counts until the app closes. The next change tries again.
        }
    }
}

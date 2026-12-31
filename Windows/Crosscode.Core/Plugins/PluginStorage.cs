using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crosscode.Core;

/// <summary>
/// The files of one plugin, read into memory.
///
/// The user agrees to exactly what is in here. An agent can change the files of a draft
/// at any moment, so installing never reads them a second time.
/// </summary>
public sealed record PluginPackage
{
    internal const string ManifestFile = "plugin.json";
    internal const string ScriptFile = "main.js";
    internal const string InstructionsFile = "instructions.md";
    internal const string ReadmeFile = "README.md";
    /// <summary>A plugin never has all of these. It has a script or instructions, but not both.</summary>
    public static readonly ValueList<string> AllFiles = [ManifestFile, ReadmeFile, ScriptFile, InstructionsFile];
    private const int MaxFileBytes = 1_000_000;

    // Without the "true", damaged text would be replaced by other characters without a word.
    private static readonly UTF8Encoding StrictEncoding =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public required PluginManifest Manifest { get; init; }
    /// <summary>The script of a UI plugin. Empty for a chat plugin.</summary>
    public string Script { get; init; } = "";
    /// <summary>What the agent of a chat plugin is told. Empty for a UI plugin.</summary>
    public string Instructions { get; init; } = "";
    /// <summary>Tells the user about the plugin. Empty when there is no README.md.</summary>
    public string Readme { get; init; } = "";
    internal string ManifestText { get; init; } = "";

    public static bool HasManifest(string folder) => File.Exists(Path.Combine(folder, ManifestFile));

    public static PluginPackage Read(string folder) => Read(name => ReadText(name, folder));

    /// <summary>Reads a plugin from the texts of its files, by their names.</summary>
    internal static PluginPackage Read(IReadOnlyDictionary<string, string> files)
    {
        return Read(name => files.GetValueOrDefault(name));
    }

    /// <param name="readText">Gives the text of the file with that name, or null when there is no such file.</param>
    private static PluginPackage Read(Func<string, string?> readText)
    {
        string ReadNeededText(string name)
        {
            return readText(name) ?? throw new CrosscodeError($"The file {name} is missing.");
        }

        string manifestText = ReadNeededText(ManifestFile);
        PluginManifest manifest = PluginManifest.Read(manifestText);
        var package = new PluginPackage { Manifest = manifest, ManifestText = manifestText };
        package = manifest.Kind switch
        {
            PluginManifestKind.Ui => package with { Script = ReadNeededText(ScriptFile) },
            _ => package with { Instructions = ReadNeededText(InstructionsFile) }
        };
        return package with { Readme = readText(ReadmeFile) ?? "" };
    }

    /// <summary>Null when there is no such file.</summary>
    private static string? ReadText(string name, string folder)
    {
        string path = Path.Combine(folder, name);
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            // A link could point at any other file on this computer.
            const FileAttributes unusualKinds =
                FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device;
            if ((attributes & unusualKinds) != 0)
            {
                throw new CrosscodeError($"{name} is not a normal file.");
            }
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                throw new CrosscodeError($"{name} is too big.");
            }
            return File.ReadAllText(path, StrictEncoding);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (DecoderFallbackException)
        {
            throw new CrosscodeError($"{name} has characters that Crosscode can't read. Save it as UTF-8 text.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CrosscodeError($"Crosscode can't read {name}: {error.Message}");
        }
    }

    internal void Write(string folder)
    {
        Directory.CreateDirectory(folder);
        WriteText(ManifestText, ManifestFile, folder);
        switch (Manifest.Kind)
        {
            case PluginManifestKind.Ui:
                WriteText(Script, ScriptFile, folder);
                break;
            case PluginManifestKind.Chat:
                WriteText(Instructions, InstructionsFile, folder);
                break;
        }
        if (Readme != "")
        {
            WriteText(Readme, ReadmeFile, folder);
        }
    }

    internal static void WriteText(string text, string name, string folder)
    {
        PathTools.WriteWholeFile(Path.Combine(folder, name), Encoding.UTF8.GetBytes(text));
    }
}

/// <summary>A plugin that the user installed.</summary>
/// <param name="Id">Also the name of its folder.</param>
/// <param name="Problem">Why it can't be used. Null when it can.</param>
public sealed record InstalledPlugin(string Id, PluginPackage? Package = null, string? Problem = null)
{
    public string Name => Package?.Manifest.Name ?? Id;
}

/// <summary>A plugin that the user is making. The agent works in the folder of its project.</summary>
public sealed record PluginDraft
{
    public required Guid Id { get; init; }
    /// <summary>Never shown with the user's own projects.</summary>
    public required Project Project { get; init; }
    /// <summary>The conversation in which it is made.</summary>
    public required Guid SessionId { get; init; }
    /// <summary>The project that the preview works with.</summary>
    public Guid? PreviewProjectId { get; init; }
    /// <summary>The id of the installed plugin that was made from this draft. Null when it was never installed.</summary>
    public string? InstalledId { get; init; }

    public string Folder => Project.Folder;
    /// <summary>The preview keeps its data apart from the installed plugin.</summary>
    public string DataId => "draft-" + Id;
}

/// <summary>Where Crosscode keeps plugins.</summary>
public sealed partial record Storage
{
    private const string GuideFile = "PLUGIN_GUIDE.md";

    public string PluginsFolder => Path.Combine(Folder, "plugins");
    public string PluginDraftsFolder => Path.Combine(Folder, "plugin-drafts");
    internal string PluginDataFolder => Path.Combine(Folder, "plugin-data");
    /// <summary>What the user agreed to for each plugin.</summary>
    private string PluginApprovalsFile => Path.Combine(Folder, "plugin-approvals.json");

    public ValueList<InstalledPlugin> InstalledPlugins()
    {
        if (!Directory.Exists(PluginsFolder))
        {
            // Nothing has been installed yet.
            return [];
        }
        ValueMap<string, PluginPermissions> approvals = ReadApprovals();
        List<InstalledPlugin> plugins = [];
        foreach (string folder in Directory.EnumerateDirectories(PluginsFolder))
        {
            string id = Path.GetFileName(folder);
            if (PluginManifest.IsUsable(id))
            {
                plugins.Add(ReadPlugin(id, folder, approvals.GetValueOrDefault(id)));
            }
        }
        // Puts "Plugin 2" before "Plugin 10".
        StringComparer nameOrder = StringComparer.Create(
            CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return plugins.OrderBy(plugin => plugin.Name, nameOrder).ToValueList();
    }

    private static InstalledPlugin ReadPlugin(string id, string folder, PluginPermissions? approved)
    {
        try
        {
            PluginPackage package = PluginPackage.Read(folder);
            if (package.Manifest.Id != id)
            {
                throw new CrosscodeError("Its folder has another name than its \"id\".");
            }
            // Someone may have changed the file after the user agreed to it.
            if (package.Manifest.Allowed != approved)
            {
                throw new CrosscodeError("Its permissions changed after you installed it. Install it again to use it.");
            }
            return new InstalledPlugin(id, package);
        }
        catch (CrosscodeError error)
        {
            return new InstalledPlugin(id, Problem: error.Message);
        }
    }

    /// <summary>
    /// Takes the place of an earlier version with the same id. The data of the plugin stays.
    /// The app uses InstallVersion, which also keeps the version.
    /// </summary>
    public void Install(PluginPackage package)
    {
        string id = package.Manifest.Id;
        ValueMap<string, PluginPermissions> approvals = ReadApprovalsForChange();
        string pluginFolder = Path.Combine(PluginsFolder, id);
        PathTools.DeleteFolder(pluginFolder);
        package.Write(pluginFolder);
        SaveApprovals(approvals.Setting(id, package.Manifest.Allowed));
    }

    public void RemovePlugin(string id)
    {
        if (!PluginManifest.IsUsable(id))
        {
            return;
        }
        ValueMap<string, PluginPermissions> approvals = ReadApprovalsForChange();
        PathTools.DeleteFolder(Path.Combine(PluginsFolder, id));
        SaveApprovals(approvals.Removing(id));
        new PluginData(id, this).Remove();
        new PluginHistory(id, this).Remove();
    }

    private ValueMap<string, PluginPermissions> ReadApprovals()
    {
        try
        {
            return ReadApprovalsForChange();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CrosscodeError)
        {
            // Without a readable list, every plugin asks to be installed again. Nothing runs by accident.
            return ValueMap<string, PluginPermissions>.Empty;
        }
    }

    private ValueMap<string, PluginPermissions> ReadApprovalsForChange()
    {
        if (!File.Exists(PluginApprovalsFile))
        {
            return ValueMap<string, PluginPermissions>.Empty;
        }
        byte[] data = File.ReadAllBytes(PluginApprovalsFile);
        try
        {
            return JsonSerializer.Deserialize<ValueMap<string, PluginPermissions>>(data, Json.Options)
                ?? ValueMap<string, PluginPermissions>.Empty;
        }
        catch (JsonException)
        {
            throw new CrosscodeError(
                $"The list of what you allowed your plugins is damaged. Delete {PluginApprovalsFile}, "
                + "and then install your plugins again.");
        }
    }

    private void SaveApprovals(ValueMap<string, PluginPermissions> approvals)
    {
        Directory.CreateDirectory(Folder);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(approvals, Json.Options);
        PathTools.WriteWholeFile(PluginApprovalsFile, data);
    }

    // MARK: Drafts

    /// <summary>
    /// Makes the folder for a new plugin, with the guide for the agent in it.
    /// With a package, the draft starts as a copy of that plugin.
    /// </summary>
    public PluginDraft MakePluginDraft(
        Guid sessionId, Guid? previewProjectId, PluginPackage? copyOf = null)
    {
        Guid id = Guid.NewGuid();
        string draftFolder = Path.Combine(PluginDraftsFolder, id.ToString());
        Directory.CreateDirectory(draftFolder);
        PluginPackage.WriteText(PluginGuide.Text, GuideFile, draftFolder);
        copyOf?.Write(draftFolder);
        return new PluginDraft
        {
            Id = id,
            Project = new Project("Plugin", draftFolder, Environments: []) { UsesGit = false },
            SessionId = sessionId,
            PreviewProjectId = previewProjectId
        };
    }

    /// <summary>
    /// Gives the draft the guide of this version of Crosscode. An older one misses what plugins can do now.
    /// </summary>
    public void UpdateGuideOf(PluginDraft draft)
    {
        if (File.ReadAllText(Path.Combine(draft.Folder, GuideFile)) != PluginGuide.Text)
        {
            PluginPackage.WriteText(PluginGuide.Text, GuideFile, draft.Folder);
        }
    }

    public void RemovePluginDraft(PluginDraft draft)
    {
        new PluginData(draft.DataId, this).Remove();
        PathTools.DeleteFolder(draft.Folder);
        PathTools.DeleteFolder(Path.Combine(ChangeRecordsFolder, draft.Project.Id.ToString()));
    }
}

/// <summary>The values that a plugin keeps between launches.</summary>
internal sealed class PluginData(string id, Storage storage)
{
    private const int MaxBytes = 1_000_000;
    private readonly string file = Path.Combine(storage.PluginDataFolder, id + ".json");

    private ValueMap<string, PluginValue> ReadAll()
    {
        if (!File.Exists(file))
        {
            return ValueMap<string, PluginValue>.Empty;
        }
        try
        {
            byte[] data = File.ReadAllBytes(file);
            return JsonSerializer.Deserialize<ValueMap<string, PluginValue>>(data, PluginValue.JsonOptions)
                ?? ValueMap<string, PluginValue>.Empty;
        }
        catch (JsonException)
        {
            throw new CrosscodeError($"The saved values of this plugin are damaged. They are in {file}.");
        }
    }

    public PluginValue ValueFor(string name) => ReadAll().GetValueOrDefault(name, new PluginValue.Nothing());

    public void Set(PluginValue value, string name)
    {
        ValueMap<string, PluginValue> values = ReadAll().Setting(name, value);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(values, PluginValue.JsonOptions);
        if (data.Length > MaxBytes)
        {
            throw new CrosscodeError("This plugin keeps too much data. The limit is 1 MB.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        PathTools.WriteWholeFile(file, data);
    }

    public void Remove()
    {
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }
}

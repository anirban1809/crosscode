using System.Globalization;

namespace Crosscode.Core;

/// <summary>One version of a plugin that was installed at some time.</summary>
/// <param name="Id">The commit that has the files of this version.</param>
/// <param name="Number">The version number from plugin.json, such as "1.2.0". Null when the plugin has none.</param>
/// <param name="Note">What changed, in the words of the user or of Crosscode.</param>
public sealed record PluginVersion(string Id, string? Number, string Note, DateTimeOffset Date)
{
    /// <summary>Example: "version 1.2.0"</summary>
    public string NameInSentence => Number is null ? "an earlier version" : $"version {Number}";
}

/// <summary>
/// Keeps every version of a plugin that was installed.
///
/// Each plugin has a git repository of its own in Crosscode's folder, with one commit for each version.
/// It is apart from the folder that the plugin runs from, so a problem in here can't break the plugin.
/// </summary>
public sealed class PluginHistory
{
    private const string NumberLabel = "Version: ";

    private readonly string folder;
    private readonly Git git;

    public PluginHistory(string pluginId, Storage storage)
    {
        if (!PluginManifest.IsUsable(pluginId))
        {
            throw new CrosscodeError($"\"{pluginId}\" can't be the id of a plugin.");
        }
        folder = Path.Combine(storage.PluginVersionsFolder, pluginId);
        // With a record folder, git does not use settings of the user such as signing.
        git = new Git(folder, RecordFolder: Path.Combine(folder, ".git"));
    }

    private async Task<bool> HasVersions(CancellationToken cancellationToken)
    {
        return Directory.Exists(folder) && await Workspace.HasCommit(git, cancellationToken);
    }

    /// <summary>The newest version comes first.</summary>
    public async Task<ValueList<PluginVersion>> Versions(CancellationToken cancellationToken = default)
    {
        if (!await HasVersions(cancellationToken))
        {
            return [];
        }
        // The parts of a version end with a zero byte, and each version ends with the byte 1E.
        const int partCount = 4;
        string output = await git.Run(["log", "--format=%H%x00%at%x00%s%x00%b%x1e"], cancellationToken: cancellationToken);
        List<PluginVersion> versions = [];
        foreach (string entry in output.Split('\u001E'))
        {
            string[] parts = entry.Split('\0');
            if (parts.Length != partCount
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            {
                continue;
            }
            string? number = null;
            if (parts[3].StartsWith(NumberLabel, StringComparison.Ordinal))
            {
                number = parts[3][NumberLabel.Length..].Trim();
            }
            versions.Add(new PluginVersion(
                parts[0].Trim(), number, parts[2], DateTimeOffset.FromUnixTimeSeconds(seconds)));
        }
        return versions.ToValueList();
    }

    /// <summary>Adds a version. Does nothing when the newest version has the same files.</summary>
    /// <param name="date">Null means now.</param>
    internal async Task Add(
        PluginPackage package, string note, DateTimeOffset? date = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        if (!await HasVersions(cancellationToken))
        {
            await git.Run(["init", "--quiet"], cancellationToken: cancellationToken);
        }
        foreach (string name in PluginPackage.AllFiles)
        {
            File.Delete(Path.Combine(folder, name));
        }
        package.Write(folder);
        // The user may have told git to leave out some kinds of files in all of their projects.
        await git.Run(["add", "--all", "--force"], cancellationToken: cancellationToken);
        if (!await git.HasUncommittedChanges(cancellationToken))
        {
            return;
        }
        // The first line is the title of a commit, so a note with more lines would lose the rest.
        string message = note.ReplaceLineEndings(" ");
        if (package.Manifest.PluginVersion is { } number)
        {
            message += "\n\n" + NumberLabel + number;
        }
        long seconds = (date ?? DateTimeOffset.Now).ToUnixTimeSeconds();
        await git.Run(
            ["commit", "--quiet", "--date", $"{seconds} +0000", "--message", message],
            cancellationToken: cancellationToken);
    }

    /// <summary>What this version changed. For the first version, that is all of its files.</summary>
    public async Task<ValueList<FileDiff>> ChangesIn(PluginVersion version, CancellationToken cancellationToken = default)
    {
        string output = await git.Run(
            [
                "-c", "core.quotepath=off", "-c", "log.showRoot=true", "show", "--format=",
                "--no-color", "--no-ext-diff", "--no-renames", "--unified=3", version.Id
            ],
            cancellationToken: cancellationToken);
        return DiffParser.Parse(output);
    }

    /// <summary>The files of an earlier version, ready to be installed again.</summary>
    public async Task<PluginPackage> PackageOf(PluginVersion version, CancellationToken cancellationToken = default)
    {
        string names = await git.Run(["ls-tree", "--name-only", version.Id], cancellationToken: cancellationToken);
        Dictionary<string, string> files = [];
        foreach (string name in names.Lines())
        {
            if (PluginPackage.AllFiles.Contains(name))
            {
                files[name] = await git.Run(["show", $"{version.Id}:{name}"], cancellationToken: cancellationToken);
            }
        }
        return PluginPackage.Read(files);
    }

    internal void Remove() => PathTools.DeleteFolder(folder);
}

public sealed partial record Storage
{
    internal string PluginVersionsFolder => Path.Combine(Folder, "plugin-versions");

    /// <summary>
    /// Installs a plugin and keeps it as a new version.
    /// Returns the reason when the plugin was installed, but the version could not be kept.
    /// </summary>
    public async Task<string?> InstallVersion(
        PluginPackage package, string note = "", CancellationToken cancellationToken = default)
    {
        string id = package.Manifest.Id;
        string? problem = null;
        try
        {
            // The plugin may be from before Crosscode kept versions, or someone may have changed its files.
            await KeepInstalledVersion(id, cancellationToken);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            // Without git there are no versions, but the user can still install plugins.
            problem = error.Message;
        }
        Install(package);
        try
        {
            var history = new PluginHistory(id, this);
            string usedNote = note.Trim();
            if (usedNote == "")
            {
                usedNote = (await history.Versions(cancellationToken)).IsEmpty ? "First version" : "Updated";
            }
            await history.Add(package, usedNote, cancellationToken: cancellationToken);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            problem = error.Message;
        }
        return problem;
    }

    /// <summary>Adds the plugin as it is now to its versions. Does nothing when that version is already there.</summary>
    public async Task KeepInstalledVersion(string id, CancellationToken cancellationToken = default)
    {
        if (InstalledPlugins().FirstOrDefault(plugin => plugin.Id == id)?.Package is not { } package)
        {
            return;
        }
        var history = new PluginHistory(id, this);
        bool isFirst = (await history.Versions(cancellationToken)).IsEmpty;
        await history.Add(
            package, isFirst ? "Was already installed" : "Changed outside Crosscode", LastChangeOf(id), cancellationToken);
    }

    /// <summary>When a file of the installed plugin last changed. Null when it has no files.</summary>
    private DateTimeOffset? LastChangeOf(string id)
    {
        DateTimeOffset? lastChange = null;
        foreach (string name in PluginPackage.AllFiles)
        {
            var file = new FileInfo(Path.Combine(PluginsFolder, id, name));
            if (file.Exists && (lastChange is null || file.LastWriteTimeUtc > lastChange))
            {
                lastChange = file.LastWriteTimeUtc;
            }
        }
        return lastChange;
    }
}

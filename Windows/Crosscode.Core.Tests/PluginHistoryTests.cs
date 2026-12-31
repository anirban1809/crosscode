using Xunit;

namespace Crosscode.Core.Tests;

public class PluginDetailsTests
{
    private static PluginManifest Read(string extraValues)
    {
        return PluginManifest.Read(TestPlugin.Manifest().Replace("""{"version": 1,""", $$"""{"version": 1, {{extraValues}},"""));
    }

    [Fact]
    public void ReadsWhoMadeThePlugin()
    {
        PluginManifest manifest = Read("""
            "pluginVersion": "1.2.0", "homepage": "https://example.com/notes", "license": "MIT",
            "author": {"name": "Mira", "email": "mira@example.com", "website": "https://example.com"}
            """);
        Assert.Equal("1.2.0", manifest.PluginVersion);
        Assert.Equal("https://example.com/notes", manifest.Homepage);
        Assert.Equal("MIT", manifest.License);
        Assert.Equal(new PluginManifestAuthor("Mira", "mira@example.com", "https://example.com"), manifest.Author);
        Assert.Equal(new PluginManifestAuthor("Mira"), Read("""
            "author": "Mira"
            """).Author);
    }

    [Fact]
    public void ThesePartsCanBeMissing()
    {
        PluginManifest manifest = PluginManifest.Read(TestPlugin.Manifest());
        Assert.Null(manifest.PluginVersion);
        Assert.Null(manifest.Author);
    }

    [Theory]
    [InlineData("\"pluginVersion\": \"new\"")]
    [InlineData("\"pluginVersion\": \"\"")]
    [InlineData("\"pluginVersion\": \"1 0\"")]
    [InlineData("\"homepage\": \"file:///etc/hosts\"")]
    [InlineData("\"homepage\": \"example.com\"")]
    [InlineData("\"homepage\": \"https://\"")]
    [InlineData("\"author\": {\"name\": \"Mira\", \"website\": \"javascript:alert(1)\"}")]
    [InlineData("\"author\": {\"email\": \"mira@example.com\"}")]
    public void RefusesUnusableValues(string values)
    {
        Assert.Throws<CrosscodeError>(() => Read(values));
    }
}

public sealed class PluginHistoryTests : IDisposable
{
    private const string Id = "release-notes";
    private readonly Storage storage = new(Path.Combine(Path.GetTempPath(), $"crosscode-versions-{Guid.NewGuid()}"));

    public void Dispose() => PathTools.DeleteFolder(storage.Folder);

    private static PluginPackage MakePackage(string? number, string script = TestPlugin.Script, string readme = "")
    {
        string manifest = TestPlugin.Manifest();
        if (number is not null)
        {
            manifest = manifest.Replace("""{"version": 1,""", $$"""{"version": 1, "pluginVersion": "{{number}}",""");
        }
        Dictionary<string, string> files = new() { ["plugin.json"] = manifest, ["main.js"] = script };
        if (readme != "")
        {
            files["README.md"] = readme;
        }
        return PluginPackage.Read(files);
    }

    private Task<ValueList<PluginVersion>> Versions() => new PluginHistory(Id, storage).Versions();

    private async Task<IEnumerable<string>> Notes() => (await Versions()).Select(version => version.Note);

    [Fact]
    public async Task KeepsEachVersionThatIsInstalled()
    {
        Assert.True((await Versions()).IsEmpty);

        PluginPackage first = MakePackage("1.0.0", TestPlugin.Script + "\n", "Writes notes.\r\n\n# Not a comment\n");
        PluginPackage second = MakePackage("1.1.0", TestPlugin.Script + "\n// ä\n");
        Assert.Null(await storage.InstallVersion(first));
        Assert.Null(await storage.InstallVersion(second, " Added\na search "));
        // The same files again are no new version.
        Assert.Null(await storage.InstallVersion(second));

        ValueList<PluginVersion> kept = await Versions();
        Assert.Equal(["1.1.0", "1.0.0"], kept.Select(version => version.Number));
        Assert.Equal(["Added a search", "First version"], kept.Select(version => version.Note));
        Assert.True((DateTimeOffset.Now - kept[0].Date).Duration() < TimeSpan.FromMinutes(1));

        var history = new PluginHistory(Id, storage);
        Assert.Equal(first, await history.PackageOf(kept[1]));
        Assert.Equal(second, await history.PackageOf(kept[0]));
        string[] allPaths = ["README.md", "main.js", "plugin.json"];
        Assert.Equal(allPaths, (await history.ChangesIn(kept[1])).Select(file => file.Path));
        ValueList<FileDiff> changes = await history.ChangesIn(kept[0]);
        Assert.Equal(allPaths, changes.Select(file => file.Path));
        Assert.Equal(1, changes[1].AddedCount);
        Assert.Equal(0, changes[1].RemovedCount);
    }

    [Fact]
    public async Task GoesBackByInstallingAnEarlierVersion()
    {
        PluginPackage first = MakePackage(null);
        await storage.InstallVersion(first);
        await storage.InstallVersion(MakePackage("2.0.0"));

        PluginVersion earlier = (await Versions())[^1];
        Assert.Equal("an earlier version", earlier.NameInSentence);
        await storage.InstallVersion(await new PluginHistory(Id, storage).PackageOf(earlier), "Went back");

        Assert.Equal(first, Assert.Single(storage.InstalledPlugins()).Package);
        Assert.Equal(["Went back", "Updated", "First version"], await Notes());
    }

    [Fact]
    public async Task KeepsAPluginFromBeforeThereWereVersions()
    {
        storage.Install(MakePackage(null));
        DateTimeOffset installDate = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        foreach (string name in new[] { "plugin.json", "main.js" })
        {
            File.SetLastWriteTimeUtc(Path.Combine(storage.PluginsFolder, Id, name), installDate.UtcDateTime);
        }
        Assert.Null(await storage.InstallVersion(MakePackage("1.0.0")));
        Assert.Equal(["Updated", "Was already installed"], await Notes());
        Assert.Equal(installDate, (await Versions())[^1].Date);

        // Someone changes a file with another program.
        await File.WriteAllTextAsync(
            Path.Combine(storage.PluginsFolder, Id, "main.js"), "plugin({ view: () => text(\"Hi\") });");
        await storage.KeepInstalledVersion(Id);
        await storage.KeepInstalledVersion(Id);
        Assert.Equal(["Changed outside Crosscode", "Updated", "Was already installed"], await Notes());
    }

    [Fact]
    public async Task RemovingAPluginRemovesItsVersions()
    {
        await storage.InstallVersion(MakePackage("1.0.0"));
        storage.RemovePlugin(Id);
        Assert.True((await Versions()).IsEmpty);
        Assert.Throws<CrosscodeError>(() => new PluginHistory("../outside", storage));
    }

    [Fact]
    public async Task InstallsEvenWhenTheVersionCanNotBeKept()
    {
        Directory.CreateDirectory(storage.Folder);
        // A file in the place of the folder.
        await File.WriteAllTextAsync(storage.PluginVersionsFolder, "");
        PluginPackage package = MakePackage("1.0.0");
        Assert.NotNull(await storage.InstallVersion(package));
        Assert.Equal(package, Assert.Single(storage.InstalledPlugins()).Package);
    }

    [Fact]
    public void GivesADraftTheNewestGuide()
    {
        PluginDraft draft = storage.MakePluginDraft(Guid.NewGuid(), previewProjectId: null);
        string guide = Path.Combine(draft.Folder, "PLUGIN_GUIDE.md");
        File.WriteAllText(guide, "Old");
        storage.UpdateGuideOf(draft);
        Assert.Equal(PluginGuide.Text, File.ReadAllText(guide));
    }
}

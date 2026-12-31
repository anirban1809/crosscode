using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>A small UI plugin, with one command that has a blank.</summary>
internal static class TestPlugin
{
    public const string Script = """
        plugin({
          state: { name: "Ada" },
          view: (state) => column([field("Name", "name"), text("Hello " + state.name)])
        });
        """;

    public static string Manifest(
        string id = "release-notes", string kind = "ui",
        string permissions = """{"commands": {"log": ["git", "log"]}}""")
    {
        return $$"""
            {"version": 1, "id": "{{id}}", "name": "Release notes", "description": "Writes notes",
             "kind": "{{kind}}", "permissions": {{permissions}}}
            """;
    }

    public static void Write(string manifest, string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifest);
        File.WriteAllText(Path.Combine(folder, "main.js"), Script);
    }
}

public class PluginManifestTests
{
    private static string? ProblemIn(string manifest)
    {
        try
        {
            PluginManifest.Read(manifest);
            return null;
        }
        catch (CrosscodeError error)
        {
            return error.Message;
        }
    }

    [Fact]
    public void ReadsAManifest()
    {
        PluginManifest manifest = PluginManifest.Read(TestPlugin.Manifest());
        Assert.Equal("/release-notes", manifest.TypedText);
        Assert.Equal(PluginManifestPlace.Page, manifest.Place);
        Assert.Equal(["git log"], manifest.Allowed.CommandLines);
        Assert.False(manifest.Allowed.CanReadFiles);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("Release Notes")]
    [InlineData("")]
    [InlineData("-start")]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData("a\\\\b")]
    [InlineData("c:a")]
    [InlineData("nul")]
    [InlineData("com1")]
    public void RefusesAnIdThatIsNoFolderName(string id)
    {
        Assert.Contains("\"id\"", ProblemIn(TestPlugin.Manifest(id: id)));
    }

    [Fact]
    public void SaysWhatIsWrong()
    {
        Assert.Equal("plugin.json: this is not valid JSON.", ProblemIn("{"));
        Assert.Equal("plugin.json: \"id\" is missing.", ProblemIn("""{"version": 1}"""));
        Assert.Equal("plugin.json: \"version\" has the wrong kind of value.", ProblemIn("""{"version": "1"}"""));
        Assert.Equal(
            "plugin.json: \"kind\" has a value that Crosscode does not know.",
            ProblemIn(TestPlugin.Manifest(kind: "web")));
        Assert.Equal(
            "plugin.json: \"permissions.commands.x\" has the wrong kind of value.",
            ProblemIn(TestPlugin.Manifest(permissions: """{"commands": {"x": "git log"}}""")));
        Assert.Contains("already a command", ProblemIn(TestPlugin.Manifest(id: "skills")));
    }

    [Theory]
    [InlineData("""["sh", "-c", "{code}"]""")]
    [InlineData("""["{program}", "x"]""")]
    [InlineData("""["/bin/ls"]""")]
    [InlineData("""["./run.sh"]""")]
    [InlineData("[]")]
    [InlineData("""["cmd", "/c", "{code}"]""")]
    [InlineData("""["C:\\Windows\\notepad.exe"]""")]
    [InlineData("""["C:notepad"]""")]
    [InlineData("""["..\\run"]""")]
    [InlineData("""["POWERS~1", "x"]""")]
    [InlineData("""["cmd ", "x"]""")]
    [InlineData("""["cmd.", "x"]""")]
    public void RefusesCommandsThatCouldBecomeAnyCommand(string command)
    {
        string permissions = """{"commands": {"x": COMMAND}}""".Replace("COMMAND", command);
        Assert.NotNull(ProblemIn(TestPlugin.Manifest(permissions: permissions)));
    }

    [Fact]
    public void AsksTheQuestionsOfAChatPlugin()
    {
        PluginManifest manifest = PluginManifest.Read("""
            {"version": 1, "id": "bug", "name": "Bug", "description": "", "kind": "chat", "form": [
              {"label": "What?", "kind": "longText"}, {"label": "How bad?", "kind": "choice", "options": ["Very"]}
            ]}
            """);
        Assert.Equal("**What?**\nIt stops\n\n**How bad?**\nVery", manifest.FirstMessage([" It stops\n", "Very"]));
        Assert.Null(manifest.FirstMessage(["", " "]));
        Assert.Single((manifest with { Form = null }).Questions);
    }
}

public class PluginMentionTests
{
    private readonly PluginManifest notes = PluginManifest.Read(TestPlugin.Manifest());
    private readonly PluginManifest bugReport =
        PluginManifest.Read(TestPlugin.Manifest(id: "bug-report", kind: "chat")) with { Name = "Report a problem" };

    private ValueList<PluginManifest> All => [bugReport, notes];

    [Fact]
    public void FindsThePluginAtTheStartOfAMessage()
    {
        Assert.Equal(new PluginMention(notes), PluginMention.FindIn("@release-notes", All));
        Assert.Equal(new PluginMention(notes, "for v2"), PluginMention.FindIn(" @Release-Notes \n for v2 \n", All));
    }

    [Theory]
    [InlineData("")]
    [InlineData("@")]
    [InlineData("release-notes")]
    [InlineData("/release-notes")]
    [InlineData("@release")]
    [InlineData("@release-notes.md")]
    [InlineData("@release-notes/index.js")]
    [InlineData("Use @release-notes")]
    public void LeavesOtherMessagesToTheAgent(string message)
    {
        Assert.Null(PluginMention.FindIn(message, All));
    }

    [Fact]
    public void SuggestsWhatTheUserMayBeTyping()
    {
        Assert.Equal([bugReport, notes], PluginMention.SuggestionsFor("@", All));
        Assert.Equal([notes], PluginMention.SuggestionsFor("@REL", All));
        // "Report a problem" also has this text in it, but further on.
        Assert.Equal([notes, bugReport], PluginMention.SuggestionsFor("@r", All));
        Assert.Equal([bugReport], PluginMention.SuggestionsFor("@problem", All));
        foreach (string message in new[] { "", "/rel", "@release-notes ", "@x", "Hi @rel" })
        {
            Assert.Empty(PluginMention.SuggestionsFor(message, All));
        }
    }

    [Fact]
    public void OnlyAChatPluginWithARequestGoesToTheAgent()
    {
        Assert.True(new PluginMention(notes).OpensInChat);
        Assert.True(new PluginMention(notes, "for v2").OpensInChat);
        Assert.True(new PluginMention(bugReport).OpensInChat);
        Assert.False(new PluginMention(bugReport, "It crashes").OpensInChat);
    }

    [Fact]
    public void GivesTheAgentTheInstructionsAndTheRequest()
    {
        var mention = new PluginMention(bugReport, "It crashes");
        Assert.Equal("@bug-report It crashes", mention.Message);
        Assert.Equal(mention, PluginMention.FindIn(mention.Message, All));
        string message = mention.MessageForAgent("Look for the cause first.");
        Assert.Contains("<plugin>\nLook for the cause first.\n</plugin>", message);
        Assert.EndsWith("My request: It crashes", message);
    }
}

/// <summary>A plugin can be opened while the agent is still writing.</summary>
public class PluginInChatTests
{
    private readonly ChatItem plugin = new(new ChatItemContent.Plugin(
        PluginUse.Of(new PluginMention(PluginManifest.Read(TestPlugin.Manifest()), "for v2"))));

    private static ValueList<ChatItemContent> ContentsOf(ValueList<ChatItem> items)
    {
        return items.Select(item => item.Content).ToValueList();
    }

    [Fact]
    public void TheAgentGoesOnInItsOwnMessage()
    {
        var question = new ChatItemContent.User("Hi");
        ValueList<ChatItem> items = [new ChatItem(question)];
        bool isMessageOpen = false;
        items = items.Apply(new ChatEvent.TextAdded("Hel"), ref isMessageOpen);
        items = items.Adding(plugin);
        items = items.Apply(new ChatEvent.TextAdded("lo"), ref isMessageOpen);
        Assert.Equal([question, new ChatItemContent.Agent("Hello"), plugin.Content], ContentsOf(items));

        var answer = new ChatItemContent.Agent("Hello!");
        items = items.Apply(new ChatEvent.TextFinished("Hello!"), ref isMessageOpen);
        Assert.Equal([question, answer, plugin.Content], ContentsOf(items));
        Assert.Equal(answer, items.LatestMessage()?.Content);

        // The next message is newer than the plugin.
        items = items.Apply(new ChatEvent.TextAdded("Bye"), ref isMessageOpen);
        Assert.Equal([question, answer, plugin.Content, new ChatItemContent.Agent("Bye")], ContentsOf(items));
    }

    [Fact]
    public void TheAgentDoesNotSeeIt()
    {
        ValueList<ChatItem> items = [plugin];
        Assert.Empty(items.Transcript(maxCharacters: 1_000));
        Assert.Null(items.LatestMessage());
    }

    [Fact]
    public void IsSavedWithTheConversation()
    {
        string saved = JsonSerializer.Serialize(plugin);
        Assert.Equal(plugin, JsonSerializer.Deserialize<ChatItem>(saved));
    }
}

public class PluginCommandTests
{
    private static readonly ValueList<string> LogOfVersion = ["git", "log", "{version}"];

    [Fact]
    public void FillsBlanksWithoutMakingNewWords()
    {
        ValueList<string> words = PluginCommand.Fill(
            ["git", "log", "{start}..{end}"],
            new Dictionary<string, string> { ["start"] = "v1; rm -rf /", ["end"] = "HEAD" });
        Assert.Equal(["git", "log", "v1; rm -rf /..HEAD"], words);
    }

    [Fact]
    public void DoesNotFillABlankInsideAValue()
    {
        ValueList<string> words = PluginCommand.Fill(
            ["echo", "{first} {second}"], new Dictionary<string, string> { ["first"] = "{second}", ["second"] = "2" });
        Assert.Equal(["echo", "{second} 2"], words);
    }

    [Theory]
    [InlineData("--output=file")]
    [InlineData("\u2013-output=file")]
    [InlineData("a\0b")]
    public void RefusesOptionsAndUnusualValues(string value)
    {
        Assert.Throws<CrosscodeError>(
            () => PluginCommand.Fill(LogOfVersion, new Dictionary<string, string> { ["version"] = value }));
    }

    [Fact]
    public void RefusesMissingValues()
    {
        Assert.Throws<CrosscodeError>(() => PluginCommand.Fill(LogOfVersion, new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("CMD.EXE")]
    [InlineData("PowerShell.exe")]
    [InlineData("pwsh")]
    [InlineData("wscript")]
    [InlineData("cscript.exe")]
    [InlineData("mshta")]
    [InlineData("rundll32.exe")]
    [InlineData("regsvr32")]
    [InlineData("wsl")]
    [InlineData("ubuntu2204.exe")]
    [InlineData("start")]
    [InlineData("conhost")]
    [InlineData("forfiles")]
    [InlineData("python3")]
    [InlineData("python3.12.exe")]
    [InlineData("py")]
    [InlineData("Node.cmd")]
    [InlineData("bash.exe")]
    public void KnowsProgramsThatRunCode(string program)
    {
        Assert.True(PluginCommand.RunsCode(program));
        Assert.NotNull(PluginCommand.FindProblem([program, "{value}"]));
        // The user can agree to a command that is always the same.
        Assert.Null(PluginCommand.FindProblem([program, "value"]));
    }

    [Theory]
    [InlineData("git")]
    [InlineData("gh.exe")]
    [InlineData("npm.cmd")]
    [InlineData("go")]
    [InlineData("7z")]
    public void AllowsBlanksForOtherPrograms(string program)
    {
        Assert.Null(PluginCommand.FindProblem([program, "{value}"]));
    }

    [Theory]
    [InlineData("/delete", true, false, false)]
    [InlineData("/delete", false, false, true)]
    [InlineData("a & b", false, true, false)]
    [InlineData("%PATH%", false, true, false)]
    [InlineData("a\" b", false, true, false)]
    [InlineData("a\r\nb", false, true, false)]
    [InlineData("a & b", false, false, true)]
    [InlineData("a\uFF02 b", false, false, false)]
    [InlineData("two words", true, true, true)]
    public void ChecksValuesForWindows(string value, bool isPartOfWindows, bool usesShell, bool isAllowed)
    {
        void Check() => PluginCommand.CheckForWindows(["tool", "{value}"], ["tool", value], isPartOfWindows, usesShell);
        if (isAllowed)
        {
            Check();
            return;
        }
        Assert.Throws<CrosscodeError>(Check);
    }

    [Fact]
    public void LeavesTheWordsOfTheManifestAlone()
    {
        // The user agreed to these, so they can have any character.
        ValueList<string> words = ["tool", "/all", "a&b"];
        PluginCommand.CheckForWindows(words, words, isPartOfWindows: true, usesShell: true);
    }
}

public sealed class PluginFilePathTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"crosscode-paths-{Guid.NewGuid()}");
    private string Project => Path.Combine(folder, "project");

    public PluginFilePathTests()
    {
        Directory.CreateDirectory(Path.Combine(Project, "src"));
        // Its name starts in the same way as the project.
        Directory.CreateDirectory(Path.Combine(folder, "project-private"));
        File.WriteAllText(Path.Combine(Project, "src", "app.ts"), "app");
        File.WriteAllText(Path.Combine(folder, "project-private", "secret.txt"), "secret");
    }

    public void Dispose() => PathTools.DeleteFolder(folder);

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("src/app.ts")]
    [InlineData(".gitignore")]
    [InlineData("a b/c..d/[id].ts")]
    [InlineData("console/community.txt")]
    public void AllowsPlainPaths(string path)
    {
        Assert.True(PluginFilePath.IsPlain(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../secret.txt")]
    [InlineData("src/../../secret.txt")]
    [InlineData("src/./app.ts")]
    [InlineData("src//app.ts")]
    [InlineData("src/")]
    [InlineData("..\\secret.txt")]
    [InlineData("src\\app.ts")]
    [InlineData("/etc/hosts")]
    [InlineData("\\Windows\\win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:secret.txt")]
    [InlineData("\\\\server\\share\\file.txt")]
    [InlineData("//server/share/file.txt")]
    [InlineData("\\\\?\\C:\\Windows\\win.ini")]
    [InlineData("\\\\.\\C:")]
    [InlineData("//./PhysicalDrive0")]
    [InlineData("//?/C:/Windows/win.ini")]
    [InlineData("notes.txt:hidden")]
    [InlineData("notes.txt::$DATA")]
    [InlineData("NUL")]
    [InlineData("src/con")]
    [InlineData("Con.txt")]
    [InlineData("aux .txt")]
    [InlineData("com1.log")]
    [InlineData("LPT9")]
    [InlineData("com\u00B9")]
    [InlineData("CONIN$")]
    [InlineData("notes.txt.")]
    [InlineData("notes.txt ")]
    [InlineData(".. /secret.txt")]
    [InlineData("...")]
    [InlineData("notes\0.txt")]
    [InlineData("notes\n.txt")]
    [InlineData("*.txt")]
    public void RefusesOtherPaths(string path)
    {
        Assert.False(PluginFilePath.IsPlain(path));
        Assert.Throws<CrosscodeError>(() => PluginFilePath.CheckIsInProject(Project, path));
    }

    [Fact]
    public void FindsFilesInTheProject()
    {
        PluginFilePath.CheckIsInProject(Project, "src/app.ts");
        Assert.Throws<CrosscodeError>(() => PluginFilePath.CheckIsInProject(Project, "src/missing.ts"));
    }

    [Fact]
    public void RefusesFoldersThatLeadOut()
    {
        // On Windows this can be a junction, which everyone may make.
        FolderLinks.Make(Path.Combine(Project, "outside"), Path.Combine(folder, "project-private"));
        FolderLinks.Make(Path.Combine(Project, "inside"), Path.Combine(Project, "src"));
        Assert.Throws<CrosscodeError>(() => PluginFilePath.CheckIsInProject(Project, "outside/secret.txt"));
        PluginFilePath.CheckIsInProject(Project, "inside/app.ts");
    }

    [Fact]
    public void AllowsAProjectThatIsALinkItself()
    {
        string link = Path.Combine(folder, "link");
        FolderLinks.Make(link, Project);
        PluginFilePath.CheckIsInProject(link, "src/app.ts");
    }

    [Fact]
    public void RefusesFilesThatLeadOut()
    {
        string link = Path.Combine(Project, "link.txt");
        if (TestLink.TryMakeFileLink(link, Path.Combine(folder, "project-private", "secret.txt")))
        {
            Assert.Throws<CrosscodeError>(() => PluginFilePath.CheckIsInProject(Project, "link.txt"));
        }
    }
}

internal static class TestLink
{
    /// <summary>False on a Windows computer where the user may not make links to files.</summary>
    public static bool TryMakeFileLink(string link, string destination)
    {
        try
        {
            File.CreateSymbolicLink(link, destination);
            return true;
        }
        catch (Exception error) when (
            OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

public sealed class PluginStorageTests : IDisposable
{
    private readonly Storage storage = new(Path.Combine(Path.GetTempPath(), $"crosscode-plugins-{Guid.NewGuid()}"));
    private string Source => Path.Combine(storage.Folder, "source");

    public void Dispose() => PathTools.DeleteFolder(storage.Folder);

    private void Install(string manifest)
    {
        TestPlugin.Write(manifest, Source);
        storage.Install(PluginPackage.Read(Source));
    }

    [Fact]
    public void InstallsAndRemoves()
    {
        Assert.True(storage.InstalledPlugins().IsEmpty);
        Install(TestPlugin.Manifest());
        new PluginData("release-notes", storage).Set(new PluginValue.Text("kept"), "name");
        Install(TestPlugin.Manifest());

        InstalledPlugin plugin = Assert.Single(storage.InstalledPlugins());
        Assert.Equal("release-notes", plugin.Id);
        Assert.Null(plugin.Problem);
        Assert.Equal(TestPlugin.Script, plugin.Package?.Script);
        Assert.Equal(new PluginValue.Text("kept"), new PluginData("release-notes", storage).ValueFor("name"));

        storage.RemovePlugin("release-notes");
        Assert.True(storage.InstalledPlugins().IsEmpty);
        Assert.Equal(new PluginValue.Nothing(), new PluginData("release-notes", storage).ValueFor("name"));
    }

    [Fact]
    public void AsksAgainWhenPermissionsChangeAfterInstalling()
    {
        Install(TestPlugin.Manifest());
        string changed = TestPlugin.Manifest(permissions: """{"commands": {"log": ["git", "push"]}}""");
        TestPlugin.Write(changed, Path.Combine(storage.PluginsFolder, "release-notes"));

        InstalledPlugin plugin = Assert.Single(storage.InstalledPlugins());
        Assert.Null(plugin.Package);
        Assert.Contains("permissions changed", plugin.Problem);
    }

    [Fact]
    public void RunsNothingWhenTheListOfPermissionsIsDamaged()
    {
        Install(TestPlugin.Manifest());
        File.WriteAllText(Path.Combine(storage.Folder, "plugin-approvals.json"), "{");
        Assert.Null(Assert.Single(storage.InstalledPlugins()).Package);
        Assert.Throws<CrosscodeError>(() => Install(TestPlugin.Manifest()));
    }

    [Fact]
    public void DoesNotFollowLinks()
    {
        TestPlugin.Write(TestPlugin.Manifest(), Source);
        string script = Path.Combine(Source, "main.js");
        string otherFile = Path.Combine(storage.Folder, "other.txt");
        File.WriteAllText(otherFile, "secret");
        File.Delete(script);
        if (!TestLink.TryMakeFileLink(script, otherFile))
        {
            return;
        }
        var error = Assert.Throws<CrosscodeError>(() => PluginPackage.Read(Source));
        Assert.Equal("main.js is not a normal file.", error.Message);
    }

    [Fact]
    public void SaysWhyAFileCannotBeRead()
    {
        TestPlugin.Write(TestPlugin.Manifest(), Source);
        string script = Path.Combine(Source, "main.js");

        File.WriteAllBytes(script, [0x61, 0xFF, 0x62]);
        Assert.Contains("UTF-8", Assert.Throws<CrosscodeError>(() => PluginPackage.Read(Source)).Message);
        File.WriteAllBytes(script, new byte[1_000_001]);
        Assert.Equal("main.js is too big.", Assert.Throws<CrosscodeError>(() => PluginPackage.Read(Source)).Message);
        File.Delete(script);
        Assert.Equal(
            "The file main.js is missing.", Assert.Throws<CrosscodeError>(() => PluginPackage.Read(Source)).Message);
        Directory.CreateDirectory(script);
        Assert.Equal(
            "main.js is not a normal file.", Assert.Throws<CrosscodeError>(() => PluginPackage.Read(Source)).Message);
    }

    [Fact]
    public void ReadsFilesWithAMarkAtTheStart()
    {
        // Notepad and other editors on Windows can put this mark in front of a text.
        TestPlugin.Write(TestPlugin.Manifest(), Source);
        byte[] mark = [0xEF, 0xBB, 0xBF];
        string manifestFile = Path.Combine(Source, "plugin.json");
        File.WriteAllBytes(manifestFile, [.. mark, .. File.ReadAllBytes(manifestFile)]);
        Assert.Equal("release-notes", PluginPackage.Read(Source).Manifest.Id);
    }

    [Fact]
    public void MakesAndRemovesADraft()
    {
        TestPlugin.Write(TestPlugin.Manifest(), Source);
        PluginPackage package = PluginPackage.Read(Source);
        PluginDraft draft = storage.MakePluginDraft(Guid.NewGuid(), previewProjectId: null, copyOf: package);
        Assert.True(File.Exists(Path.Combine(draft.Folder, "PLUGIN_GUIDE.md")));
        Assert.Equal(package, PluginPackage.Read(draft.Folder));

        storage.Install(PluginPackage.Read(draft.Folder));
        Assert.False(File.Exists(Path.Combine(storage.PluginsFolder, "release-notes", "PLUGIN_GUIDE.md")));

        storage.RemovePluginDraft(draft);
        Assert.False(Directory.Exists(draft.Folder));
    }

    [Fact]
    public void KeepsADraftInTheLibrary()
    {
        PluginDraft draft = storage.MakePluginDraft(Guid.NewGuid(), previewProjectId: Guid.NewGuid());
        storage.Save(new Library { PluginDrafts = [draft] });
        Assert.Equal([draft], storage.Load().PluginDrafts);
    }

    [Fact]
    public void OpensALibraryWithoutDrafts()
    {
        Library? library = JsonSerializer.Deserialize<Library>(
            """{"projects": [], "groups": [], "sessions": []}""", Json.Options);
        Assert.NotNull(library);
        Assert.Null(library.PluginDrafts);
    }
}

public class PluginMessageTests
{
    [Fact]
    public void WritesTheSameMessagesAsOnTheMac()
    {
        var request = new PluginRequest(1, new PluginRequestContent.Start("one\ntwo"));
        Assert.Equal("{\"id\":1,\"content\":{\"start\":{\"script\":\"one\\ntwo\",\"request\":\"\"}}}\n", PluginLine.Write(request));
        PluginReply problem = new PluginReply.Problem(new PluginProblem("Oh", 4));
        Assert.Equal("{\"problem\":{\"_0\":{\"message\":\"Oh\",\"line\":4}}}\n", PluginLine.Write(problem));
    }

    [Fact]
    public void ReadsWhatItWrites()
    {
        var fields = new Dictionary<string, PluginValue>
        {
            ["a"] = new PluginValue.Nothing(), ["b"] = new PluginValue.YesOrNo(true),
            ["c"] = new PluginValue.List([new PluginValue.Number(1.5), new PluginValue.Text("é\r\n\"")])
        };
        var value = new PluginValue.Fields(fields.ToValueMap());
        PluginRequestContent[] contents = [
            new PluginRequestContent.Act("go", value), new PluginRequestContent.Change("name", value, "go"),
            new PluginRequestContent.Change("name", value), new PluginRequestContent.Answer(3, value, "No")
        ];
        foreach (PluginRequestContent content in contents)
        {
            var request = new PluginRequest(2, content);
            Assert.Equal(request, PluginLine.Read<PluginRequest>(PluginLine.Write(request)));
        }
        PluginReply[] replies = [
            new PluginReply.Show("{}", ["go"]), new PluginReply.Call(1, "run", [value]), new PluginReply.Handled(4)
        ];
        foreach (PluginReply reply in replies)
        {
            Assert.Equal(reply, PluginLine.Read<PluginReply>(PluginLine.Write(reply)));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("[]")]
    [InlineData("""{"unknown":{"id":1}}""")]
    [InlineData("""{"handled":{}}""")]
    [InlineData("""{"show":{"view":null,"busyActions":[]}}""")]
    public void IgnoresOtherLines(string line)
    {
        Assert.Null(PluginLine.Read<PluginReply>(line));
    }
}

/// <summary>Runs scripts without a separate process.</summary>
public class PluginScriptTests
{
    private readonly List<PluginReply> replies = [];
    private readonly PluginScript script;
    private int nextId = 1;

    public PluginScriptTests()
    {
        script = new PluginScript(replies.Add);
    }

    private void Send(PluginRequestContent content)
    {
        replies.Clear();
        script.Handle(new PluginRequest(nextId, content));
        nextId += 1;
    }

    private void Start(string source) => Send(new PluginRequestContent.Start(source));

    private PluginReply.Show? Shown => replies.OfType<PluginReply.Show>().FirstOrDefault();
    private PluginBlock? View => Shown is null ? null : PluginBlock.Read(Shown.View);
    private ValueList<string> BusyActions => Shown?.BusyActions ?? [];
    private PluginProblem? Problem => replies.OfType<PluginReply.Problem>().FirstOrDefault()?.Details;

    private static PluginBlock NormalText(string text) => new PluginBlock.Text(text, PluginBlockTextStyle.Normal);

    private string TextOnScreen(string expression)
    {
        Start("plugin({ view: () => text(String(" + expression + ")) });");
        Assert.Null(Problem);
        return Assert.IsType<PluginBlock.Text>(View).Content;
    }

    [Fact]
    public void ShowsAndChangesValues()
    {
        Start(TestPlugin.Script);
        var name = new PluginBlockInput("Name", "name", new PluginValue.Text("Ada"));
        Assert.Equal(
            new PluginBlock.Column([new PluginBlock.Field(name, "", false), NormalText("Hello Ada")]), View);
        Send(new PluginRequestContent.Change("name", new PluginValue.Text("Bo")));
        var column = Assert.IsType<PluginBlock.Column>(View);
        Assert.Equal(NormalText("Hello Bo"), column.Children[1]);
    }

    [Fact]
    public void HearsWhatTheUserTypedAfterItsName()
    {
        const string source = """
            plugin({
              state: { request: "none" }, view: (state) => text("For " + state.request),
              actions: { open(state, request) { state.request = request; } }
            });
            """;
        Send(new PluginRequestContent.Start(source, "\"v2\" only"));
        Assert.Equal(NormalText("For \"v2\" only"), View);
    }

    [Fact]
    public void WaitsForTheApp()
    {
        Start("""
            plugin({
              state: { log: "" },
              view: (state) => text(state.log),
              actions: { async load(state) {
                state.log = "Loading";
                state.log = await crosscode.run("log", { version: "v1" });
              } }
            });
            """);
        Send(new PluginRequestContent.Act("load", new PluginValue.Nothing()));
        Assert.Equal(NormalText("Loading"), View);
        Assert.Equal(["load"], BusyActions);
        var call = Assert.IsType<PluginReply.Call>(replies[0]);
        Assert.Equal("run", call.Name);
        var version = new Dictionary<string, PluginValue> { ["version"] = new PluginValue.Text("v1") };
        Assert.Equal([new PluginValue.Text("log"), new PluginValue.Fields(version.ToValueMap())], call.Arguments);

        Send(new PluginRequestContent.Answer(call.Id, new PluginValue.Text("one\ntwo")));
        Assert.Equal(NormalText("one\ntwo"), View);
        Assert.True(BusyActions.IsEmpty);
    }

    [Fact]
    public void WaitsForMoreThanOneCall()
    {
        Start("""
            plugin({
              state: { all: "" },
              view: (state) => text(state.all),
              actions: { async open(state) {
                const parts = await Promise.all([1, 2, 3].map((n) => crosscode.store.get("part" + n)));
                for (const part of parts) {
                  state.all += await part;
                }
              } }
            });
            """);
        Assert.Equal([1, 2, 3], replies.OfType<PluginReply.Call>().Select(call => call.Id));
        foreach (int id in new[] { 3, 1, 2 })
        {
            Send(new PluginRequestContent.Answer(id, new PluginValue.Text(id.ToString())));
        }
        Assert.Equal(NormalText("123"), View);
        Assert.True(BusyActions.IsEmpty);
    }

    [Fact]
    public void SaysInWhichLineACallFailed()
    {
        Start("""
            plugin({
              view: () => text("Hi"),
              actions: { async open() {
                await crosscode.run("log");
              } }
            });
            """);
        Send(new PluginRequestContent.Answer(1, new PluginValue.Nothing(), "Not allowed"));
        Assert.Equal(new PluginProblem("Not allowed", 4), Problem);
        Assert.True(BusyActions.IsEmpty);
    }

    [Fact]
    public void SaysInWhichLineALaterCallFailed()
    {
        Start("""
            plugin({
              view: () => text("Hi"),
              actions: { async open() {
                await crosscode.run("log");
                const more = 1;
                await crosscode.run("log");
              } }
            });
            """);
        Send(new PluginRequestContent.Answer(1, new PluginValue.Nothing()));
        Send(new PluginRequestContent.Answer(2, new PluginValue.Nothing(), "Not allowed"));
        Assert.Equal(new PluginProblem("Not allowed", 6), Problem);
    }

    [Fact]
    public void LetsTheScriptHandleAFailedCall()
    {
        Start("""
            plugin({
              state: { message: "" },
              view: (state) => text(state.message),
              actions: { async open(state) {
                try { await crosscode.run("log"); } catch (error) { state.message = error.message; }
              } }
            });
            """);
        Send(new PluginRequestContent.Answer(1, new PluginValue.Nothing(), "Not allowed"));
        Assert.Null(Problem);
        Assert.Equal(NormalText("Not allowed"), View);
    }

    [Theory]
    [InlineData("plugin({\n view: () => 1,\n actions: { a: }\n});", "Unexpected token", 3)]
    [InlineData("const x = 1;", "has to call plugin", null)]
    [InlineData("plugin({\n view: () =>\n  choice(\"Kind\", \"kind\", [])\n});", "no such name in state", 3)]
    [InlineData(
        "plugin({ state: { a: \"\" },\n view: () => choice(\"Kind\", \"a\") });", "needs a list of options", 2)]
    [InlineData("plugin({ view: () => button(\"Go\", \"go\") });", "no such name in actions", 1)]
    [InlineData("plugin({ view: () => column([\"text\"]) });", "can only have blocks", 1)]
    [InlineData("plugin({ view: () => text(\"Hi\", \"huge\") });", "\"style\" that Crosscode does not know", null)]
    [InlineData("plugin({ view: () => text(fetch(\"https://example.com\")) });", "fetch", 1)]
    [InlineData("plugin({ view: () => {\n throw \"oh\"; } });", "oh", 2)]
    [InlineData("plugin({ view: () => { throw { toString() { throw 1; } }; } });", "The script failed.", 1)]
    [InlineData("plugin({ view: () => {\n const f = () => f() + 1;\n return f(); } });", "call stack", 2)]
    public void ExplainsMistakes(string source, string message, int? line)
    {
        Start(source);
        Assert.Contains(message, Problem?.Message);
        Assert.Equal(line, Problem?.Line);
        Assert.Null(View);
    }

    [Fact]
    public void DoesNotRepeatThePlaceInTheMessage()
    {
        Start("plugin({\n view: () => 1,\n actions: { a: }\n});");
        Assert.Equal("SyntaxError: Unexpected token '}'", Problem?.Message);
    }

    [Fact]
    public void KeepsWorkingAfterAMistake()
    {
        Start("""
            plugin({
              state: { isBroken: false },
              view: (state) => state.isBroken ? nothing() : text("Fine")
            });
            """);
        Send(new PluginRequestContent.Change("isBroken", new PluginValue.YesOrNo(true)));
        Assert.Equal(3, Problem?.Line);
        Send(new PluginRequestContent.Change("isBroken", new PluginValue.YesOrNo(false)));
        Assert.Null(Problem);
        Assert.Equal(NormalText("Fine"), View);
    }

    /// <summary>A script must not get anything from .NET, the computer or the internet.</summary>
    [Theory]
    [InlineData("System")]
    [InlineData("importNamespace")]
    [InlineData("clr")]
    [InlineData("host")]
    [InlineData("require")]
    [InlineData("process")]
    [InlineData("fetch")]
    [InlineData("setTimeout")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    [InlineData("sendCall")]
    [InlineData("reportProblem")]
    [InlineData("ShadowRealm")]
    public void HasNothingFromTheComputer(string name)
    {
        Assert.Equal("undefined", TextOnScreen("typeof " + name));
        Assert.Equal("undefined", TextOnScreen($"(() => {{}}).constructor('return typeof {name}')()"));
    }

    [Fact]
    public void HasNoOtherNames()
    {
        string names = TextOnScreen("Object.getOwnPropertyNames(globalThis).join(' ')");
        string[] onlyInJint = ["Generator", "AsyncIterator", "Temporal", "SharedArrayBuffer", "ShadowRealm"];
        Assert.Empty(onlyInJint.Intersect(names.Split(' ')));
        string[] ownNames = ["plugin", "crosscode", "console", .. BlockNames];
        // The names of the language itself, as on the Mac.
        const int languageNames = 61;
        Assert.Equal(languageNames + ownNames.Length, names.Split(' ').Length);
        Assert.Empty(ownNames.Except(names.Split(' ')));
    }

    [Fact]
    public void HasAConsoleThatShowsNothing()
    {
        Assert.Equal("undefined", TextOnScreen("console.log('Hi')"));
    }

    [Fact]
    public void SaysThatItCannotImport()
    {
        Start("plugin({\n view: () => text('Hi'),\n actions: { async open() {\n await import('fs'); } } });");
        Assert.Equal(new PluginProblem("A plugin is one file, so it can't import anything.", 4), Problem);
        Assert.NotNull(View);
        Assert.True(BusyActions.IsEmpty);
    }

    [Fact]
    public void StopsUsingAScriptThatEndedHalfway()
    {
        Start("""
            plugin({ view: () => text("Hi"), actions: { break() { eval("(".repeat(100000)); } } });
            """);
        for (int i = 0; i < 2; i++)
        {
            Send(new PluginRequestContent.Act("break", new PluginValue.Nothing()));
            Assert.Contains("too many parts", Problem?.Message);
            Assert.True(BusyActions.IsEmpty);
            Assert.IsType<PluginReply.Handled>(replies.Last());
        }
    }

    [Fact]
    public void ReadsEveryBlock()
    {
        Start("""
            plugin({
              state: { words: "", kind: "a", isOn: true, count: 2, chosen: "1" },
              actions: { go() {} },
              view: () => column([
                row([text("t", "title"), null, false]), card([markdown("m")]), section("s", [code("c")]),
                split(diff("d"), note("n")), line(), loading("l"), progress(0.5),
                field("f", "words", { example: "e", isLong: true, changed: "go" }), choice("c", "kind", ["a", "b"]),
                toggle("t", "isOn"), number("n", "count", { largest: 5 }), checkbox("c", true, "go", 1),
                button("b", "go", { isMain: true }), link("l", "go"), menu("m", [{ title: "x", action: "go" }]),
                list("chosen", [{ id: 1, title: "One", color: "green" }]), list("", []),
                table("chosen", ["A"], [{ id: "1", cells: [1, null] }])
              ])
            });
            """);
        Assert.Null(Problem);
        var go = new PluginBlockAction("go", new PluginValue.Nothing());
        PluginBlockInput Input(string label, string name, PluginValue value) => new(label, name, value);
        var chosen = Input("", "chosen", new PluginValue.Text("1"));
        ValueList<PluginBlock> expected = [
            new PluginBlock.Row([new PluginBlock.Text("t", PluginBlockTextStyle.Title)]),
            new PluginBlock.Card([new PluginBlock.Markdown("m")]),
            new PluginBlock.Section("s", [new PluginBlock.Code("c")]),
            new PluginBlock.Split(new PluginBlock.Diff("d"), new PluginBlock.Note("n")),
            new PluginBlock.Line(),
            new PluginBlock.Loading("l"),
            new PluginBlock.Progress(0.5),
            new PluginBlock.Field(Input("f", "words", new PluginValue.Text("")) with { ChangeAction = "go" }, "e", true),
            new PluginBlock.Choice(Input("c", "kind", new PluginValue.Text("a")), ["a", "b"]),
            new PluginBlock.Toggle(Input("t", "isOn", new PluginValue.YesOrNo(true))),
            new PluginBlock.Number(Input("n", "count", new PluginValue.Number(2)), 0, 5, 1),
            new PluginBlock.Checkbox("c", true, go with { Argument = new PluginValue.Number(1) }),
            new PluginBlock.Button("b", go, IsMain: true, IsEnabled: true),
            new PluginBlock.Link("l", go),
            new PluginBlock.Menu("m", [new PluginBlockMenuChoice("x", go)]),
            new PluginBlock.List(chosen, [new PluginBlockListItem("1", "One", Color: PluginBlockColor.Green)]),
            new PluginBlock.List(Input("", "", new PluginValue.Nothing()), []),
            new PluginBlock.Table(chosen, ["A"], [new PluginBlockTableRow("1", ["1", ""])])
        ];
        Assert.Equal(expected, Assert.IsType<PluginBlock.Column>(View).Children);
    }

    [Fact]
    public void SaysThatHalfAnEmojiCannotBeShown()
    {
        Start("plugin({ view: () => text('😀'.slice(0, 1)) });");
        Assert.Contains("can't show", Problem?.Message);
        Start("plugin({ view: () => text('Hi') });");
    }

    private static readonly string[] BlockNames = [
        "column", "row", "card", "section", "split", "line", "text", "markdown", "code", "diff", "note", "loading",
        "progress", "field", "choice", "toggle", "number", "checkbox", "button", "link", "menu", "list", "table"
    ];

    /// <summary>The agent only knows what the guide says, so everything has to be in there.</summary>
    [Fact]
    public void ExplainsEveryBlockAndCallInTheGuide()
    {
        foreach (string block in BlockNames)
        {
            Assert.Contains($" {block}: (", PluginScriptLibrary.Source);
            Assert.Contains($"`{block}(", PluginGuide.Text);
        }
        string[] calls = [
            "files.list", "files.read", "files.open", "run", "tryToRun", "ask", "chat.draft", "chat.start", "store.get",
            "store.set", "copy"
        ];
        foreach (string call in calls)
        {
            Assert.Contains($"\"{call}\"", PluginScriptLibrary.Source);
            Assert.Contains($"`crosscode.{call}(", PluginGuide.Text);
        }
    }

    [Fact]
    public void TheExampleInTheGuideWorks()
    {
        string example = PluginGuide.Text.Split("```js\n").Last().Split("\n```")[0];
        Start(example);
        Assert.Null(Problem);
        Send(new PluginRequestContent.Answer(1, new PluginValue.Text("v2\r\nv1\n")));
        Assert.Null(Problem);
        var column = Assert.IsType<PluginBlock.Column>(View);
        var choice = Assert.IsType<PluginBlock.Choice>(column.Children[0]);
        Assert.Equal(["v2", "v1"], choice.Options);
        Assert.Equal(new PluginValue.Text("v2"), choice.Input.Value);

        string[] manifests = PluginGuide.Text.Split("```json\n").Skip(1).ToArray();
        Assert.Equal(2, manifests.Length);
        foreach (string json in manifests)
        {
            PluginManifest.Read(json.Split("\n```")[0]);
        }
    }
}

public class PluginServicesTests
{
    private static PluginServices MakeServices(
        TestProject project, PluginPermissions permissions, ScriptedAgent? agent = null, bool isAccepted = true)
    {
        ScriptedAgent usedAgent = agent ?? new ScriptedAgent([]);
        return new PluginServices(
            permissions, "test", project.Storage, new CodeFolder(project.ProjectPath, UsesGit: true),
            new AgentChoice(HarnessKind.ClaudeCode), _ => Task.FromResult(isAccepted), makeAgent: _ => usedAgent);
    }

    private static PluginValue Text(string text) => new PluginValue.Text(text);

    private static PluginValue Fields(string name, PluginValue value)
    {
        return new PluginValue.Fields(new Dictionary<string, PluginValue> { [name] = value }.ToValueMap());
    }

    private static ValueMap<string, ValueList<string>> Commands(params (string Name, ValueList<string> Words)[] commands)
    {
        return commands.ToDictionary(command => command.Name, command => command.Words).ToValueMap();
    }

    [Fact]
    public async Task ReadsOnlyListedFiles()
    {
        using TestProject project = await TestProject.Make();
        File.WriteAllText(Path.Combine(project.ProjectPath, ".gitignore"), ".env\n");
        File.WriteAllText(Path.Combine(project.ProjectPath, ".env"), "KEY=1");
        PluginServices services = MakeServices(project, new PluginPermissions(Files: true));

        PluginValue files = await services.Answer("files.list", []);
        Assert.Equal(new PluginValue.List([Text(".gitignore"), Text("notes.txt")]), files);
        Assert.Equal(Text("one\ntwo\nthree\n"), await services.Answer("files.read", [Text("notes.txt")]));
        string[] refusedPaths = [
            ".env", "/etc/hosts", "../home/library.json", "./notes.txt", "NOTES.TXT", ".env::$DATA", "notes.txt:x",
            "C:\\Windows\\win.ini", Path.Combine(project.ProjectPath, "notes.txt")
        ];
        foreach (string path in refusedPaths)
        {
            await Assert.ThrowsAsync<CrosscodeError>(() => services.Answer("files.read", [Text(path)]));
        }
    }

    [Fact]
    public async Task DoesNotReadThroughLinks()
    {
        using TestProject project = await TestProject.Make();
        string outside = Path.Combine(project.Folder, "secret.txt");
        File.WriteAllText(outside, "secret");
        if (!TestLink.TryMakeFileLink(Path.Combine(project.ProjectPath, "link.txt"), outside))
        {
            return;
        }
        PluginServices services = MakeServices(project, new PluginPermissions(Files: true));
        // Git lists a link as a file.
        var files = Assert.IsType<PluginValue.List>(await services.Answer("files.list", []));
        Assert.Contains(Text("link.txt"), files.Values);
        await Assert.ThrowsAsync<CrosscodeError>(() => services.Answer("files.read", [Text("link.txt")]));
    }

    [Fact]
    public async Task RunsOnlyListedCommands()
    {
        using TestProject project = await TestProject.Make();
        var permissions = new PluginPermissions(Commands: Commands(
            ("log", ["git", "log", "--format=%s", "-n", "{count}"]), ("broken", ["git", "log", "missing-branch"])));
        PluginServices services = MakeServices(project, permissions);
        PluginValue log = await services.Answer("run", [Text("log"), Fields("count", new PluginValue.Number(1))]);
        Assert.Equal(Text("Start\n"), log);
        await Assert.ThrowsAsync<CrosscodeError>(() => services.Answer("run", [Text("push")]));
        await Assert.ThrowsAsync<CrosscodeError>(() => services.Answer("run", [Text("broken")]));
        var result = Assert.IsType<PluginValue.Fields>(await services.Answer("tryToRun", [Text("broken")]));
        Assert.Equal(new PluginValue.YesOrNo(false), result.Values["worked"]);
    }

    [Fact]
    public async Task GivesValuesToACommandWithoutChangingThem()
    {
        using TestProject project = await TestProject.Make();
        var permissions = new PluginPermissions(Commands: Commands(("quote", ["git", "rev-parse", "--sq-quote", "{text}"])));
        PluginServices services = MakeServices(project, permissions);
        const string text = "a \"b\" & %PATH% ^ | \\\" ü \\";
        PluginValue quoted = await services.Answer("run", [Text("quote"), Fields("text", Text(text))]);
        Assert.Equal(Text($" '{text}'\n"), quoted);
    }

    [Fact]
    public async Task RefusesWhatIsNotInTheManifestOrNotAccepted()
    {
        using TestProject project = await TestProject.Make();
        var agent = new ScriptedAgent([new ScriptedAgentReply("{}")]);
        var permissions = new PluginPermissions(Files: true, Agent: true, Commands: Commands(("log", ["git", "log"])));
        PluginServices withoutPermission = MakeServices(project, new PluginPermissions(), agent);
        PluginServices notAccepted = MakeServices(project, permissions, agent, isAccepted: false);
        (string Name, string Argument)[] calls = [
            ("files.list", ""), ("files.read", "notes.txt"), ("run", "log"), ("tryToRun", "log"), ("ask", "Hi")
        ];
        foreach (PluginServices services in new[] { withoutPermission, notAccepted })
        {
            foreach ((string name, string argument) in calls)
            {
                await Assert.ThrowsAsync<CrosscodeError>(() => services.Answer(name, [Text(argument)]));
            }
        }
        Assert.Empty(agent.Turns);
    }

    [Fact]
    public async Task AsksTheAgent()
    {
        using TestProject project = await TestProject.Make();
        var agent = new ScriptedAgent([
            new ScriptedAgentReply("""{"notes": "Faster"}"""), new ScriptedAgentReply("""{"answer": "Yes"}""")
        ]);
        PluginServices services = MakeServices(project, new PluginPermissions(Agent: true), agent);
        PluginValue shape = Fields("notes", Text("string"));
        Assert.Equal(Fields("notes", Text("Faster")), await services.Answer("ask", [Text("Q"), shape]));
        Assert.Equal(Text("Yes"), await services.Answer("ask", [Text("Q"), new PluginValue.Nothing()]));
        AgentTurn turn = agent.Turns[0];
        Assert.False(turn.CanEditFiles);
        Assert.True(turn.IsQuickQuestion);
        Assert.Contains("additionalProperties", turn.AnswerSchema);
    }

    [Fact]
    public async Task KeepsValues()
    {
        using TestProject project = await TestProject.Make();
        PluginServices services = MakeServices(project, new PluginPermissions());
        var list = new PluginValue.List([new PluginValue.Number(1)]);
        await services.Answer("store.set", [Text("a"), list]);
        Assert.Equal(list, await services.Answer("store.get", [Text("a")]));
        Assert.Equal(new PluginValue.Nothing(), await services.Answer("store.get", [Text("b")]));
    }
}

/// <summary>Does one piece of work after the other on the same thread, like the thread of a window.</summary>
internal sealed class WindowThread : SynchronizationContext
{
    private readonly BlockingCollection<Action> work = [];
    private readonly Thread thread;

    public WindowThread()
    {
        thread = new Thread(DoWork) { IsBackground = true };
        thread.Start();
    }

    public int ThreadId => thread.ManagedThreadId;

    public void Post(Action action) => work.Add(action);
    public override void Post(SendOrPostCallback callback, object? state) => work.Add(() => callback(state));

    private void DoWork()
    {
        SetSynchronizationContext(this);
        foreach (Action action in work.GetConsumingEnumerable())
        {
            action();
        }
    }
}

/// <summary>Runs scripts in a real separate process.</summary>
public class PluginProcessTests
{
    private readonly Lock changeLock = new();
    private readonly List<PluginProcessEvent> events = [];

    private void Add(PluginProcessEvent newEvent)
    {
        lock (changeLock)
        {
            events.Add(newEvent);
        }
    }

    private List<PluginProcessEvent> Events
    {
        get
        {
            lock (changeLock)
            {
                return [.. events];
            }
        }
    }

    private List<string> Texts
    {
        get
        {
            List<string> texts = [];
            foreach (PluginProcessEvent.Show show in Events.OfType<PluginProcessEvent.Show>())
            {
                texts.Add(Assert.IsType<PluginBlock.Text>(show.View).Content);
            }
            return texts;
        }
    }

    private string? EndReason => Events.OfType<PluginProcessEvent.Ended>().FirstOrDefault()?.Reason;

    // The tests and the helper are built into the same folder.
    private static readonly string Helper = Path.Combine(AppContext.BaseDirectory, "Crosscode.PluginTestHelper.dll");

    private static string FindDotnet()
    {
        // The program "dotnet" is three folders above the files of .NET itself.
        string folder = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        return ToolFinder.FindProgram(folder, "dotnet")!;
    }

    private PluginProcess MakeProcess(double secondsToAnswer = 30, Action<PluginProcessEvent>? onEvent = null)
    {
        return new PluginProcess(onEvent ?? Add, FindDotnet(), [Helper, PluginHelper.Argument], secondsToAnswer);
    }

    private static async Task WaitUntil(Func<bool> isDone)
    {
        for (int i = 0; i < 600 && !isDone(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(isDone());
    }

    [Fact]
    public async Task TalksToTheProcess()
    {
        PluginProcess process = MakeProcess();
        process.Start("""
            plugin({
              state: { count: 0 }, view: (state) => text(state.count),
              actions: { add(state, amount) { state.count += amount; } }
            });
            """);
        process.Act("add", new PluginValue.Number(2));
        await WaitUntil(() => Texts.Contains("2"));
        Assert.Equal(["0", "2"], Texts);
        process.Stop();
        Assert.Null(EndReason);
    }

    /// <summary>The app counts on this, because only that thread may change what is in a window.</summary>
    [Fact]
    public async Task SendsEventsToTheThreadThatStartedIt()
    {
        var window = new WindowThread();
        List<int> threads = [];
        int eventsAfterStop = 0;
        bool isStopped = false;
        PluginProcess? process = null;
        var stopped = new TaskCompletionSource();
        window.Post(() =>
        {
            process = MakeProcess(onEvent: _ =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                if (isStopped)
                {
                    eventsAfterStop += 1;
                    return;
                }
                // The next events are already on their way.
                process!.Stop();
                isStopped = true;
                stopped.SetResult();
            });
            process.Start(TestPlugin.Script);
        });
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(300);
        Assert.Equal([window.ThreadId], threads);
        Assert.Equal(0, eventsAfterStop);
    }

    [Fact]
    public async Task SendsEveryCharacter()
    {
        PluginProcess process = MakeProcess();
        process.Start("""
            plugin({ state: { name: "" }, view: (state) => text(state.name + " é") });
            """);
        process.Change("name", new PluginValue.Text("日本 😀\r\n\u2028"), action: null);
        await WaitUntil(() => Texts.Contains("日本 😀\r\n\u2028 é"));
        process.Stop();
    }

    [Fact]
    public async Task StopsAScriptThatNeverFinishes()
    {
        PluginProcess process = MakeProcess(secondsToAnswer: 5);
        process.Start("""
            plugin({ view: () => text("Ready"), actions: { hang() { while (true) {} } } });
            """);
        await WaitUntil(() => Texts.Contains("Ready"));
        process.Act("hang", new PluginValue.Nothing());
        await WaitUntil(() => EndReason is not null);
        Assert.Contains("stopped answering", EndReason);
    }

    [Fact]
    public async Task StopsAScriptThatUsesTooMuchMemory()
    {
        PluginProcess process = MakeProcess();
        process.Start("""
            plugin({ view: () => text("Ready"), actions: { fill() {
              const all = [];
              while (true) { all.push(new Uint8Array(10000000)); }
            } } });
            """);
        await WaitUntil(() => Texts.Contains("Ready"));
        process.Act("fill", new PluginValue.Nothing());
        await WaitUntil(() => Events.OfType<PluginProcessEvent.Problem>().Any());
        Assert.Contains("too much memory", Events.OfType<PluginProcessEvent.Problem>().First().Details.Message);
        process.Stop();
    }

    [Fact]
    public async Task SurvivesTooManyFunctionsInsideEachOther()
    {
        PluginProcess process = MakeProcess();
        process.Start("""
            plugin({
              state: { message: "Ready" }, view: (state) => text(state.message),
              actions: { dig(state) {
                const dig = () => [1].map(() => dig());
                try { dig(); } catch (error) { state.message = error.message; }
              } }
            });
            """);
        process.Act("dig", new PluginValue.Nothing());
        await WaitUntil(() => Texts.Contains("Maximum call stack size exceeded"));
        process.Stop();
    }

    [Fact]
    public async Task SaysWhenTheProcessCannotStart()
    {
        var process = new PluginProcess(Add, Path.Combine(Path.GetTempPath(), "missing-program"));
        process.Start("");
        await WaitUntil(() => EndReason is not null);
        Assert.Contains("Could not start", EndReason);
    }

    [Fact]
    public async Task EndsWithTheApp()
    {
        // The app closing this connection is all that the helper notices, also after a crash.
        string script = "plugin({ view: () => { while (true) {} } });";
        string line = PluginLine.Write(new PluginRequest(1, new PluginRequestContent.Start(script)));
        var request = new CommandRequest(FindDotnet(), [Helper], Path.GetTempPath()) { Input = line };
        CommandResult result = await CommandRunner.Run(request).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, result.ExitCode);
    }
}

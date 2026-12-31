using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public class SlashCommandTests
{
    [Fact]
    public void SuggestsCommandsWhileTyping()
    {
        Assert.Equal(SlashCommands.All, SlashCommands.SuggestionsFor("/"));
        Assert.Equal([SlashCommand.Skills], SlashCommands.SuggestionsFor("/Sk"));
        Assert.Equal([SlashCommand.Skills], SlashCommands.SuggestionsFor("/skills"));
        Assert.Empty(SlashCommands.SuggestionsFor(""));
        Assert.Empty(SlashCommands.SuggestionsFor("skills"));
        Assert.Empty(SlashCommands.SuggestionsFor("/skills are great"));
    }

    [Fact]
    public void LeavesOtherMessagesForTheAgent()
    {
        Assert.Equal(SlashCommand.Skills, SlashCommands.FindIn(" /skills\n"));
        Assert.Null(SlashCommands.FindIn("/skill"));
        Assert.Null(SlashCommands.FindIn("/grill-me about this plan"));
        Assert.Null(SlashCommands.FindIn("/Users/me/notes.txt"));
    }
}

public class SkillFinderTests
{
    [Fact]
    public void ReadsClaudeSkillsWithoutBuiltInCommands()
    {
        const string line = """
            {"type":"control_response","response":{"response":{"commands":[
            {"name":"release","description":"Makes a release (user)","source":"user","descriptionEnding":" (user)"},
            {"name":"compact","description":"Free up context","builtin":true},
            {"name":"deep-research","builtin":true,"source":"workflow"},
            {"name":"grill-me","description":"Asks","source":"synced"}]}}}
            """;
        using var files = new SkillTestFiles();
        var claudeFiles = new ClaudeSkillFiles(files.PathOf("nowhere"), files.PathOf("nowhere"));
        Assert.Equal(
            [
                new Skill("release", "Makes a release", SkillOrigin.Personal, HarnessKind.ClaudeCode),
                new Skill("grill-me", "Asks", SkillOrigin.Account, HarnessKind.ClaudeCode)
            ],
            SkillFinder.ReadClaudeSkills(line, claudeFiles));
    }

    [Fact]
    public void ReadsCodexSkillsThatTheUserAdded()
    {
        const string line = """
            {"id":2,"result":{"data":[{"cwd":"/x","skills":[
            {"name":"design","description":"Designs","path":"/Users/me/.codex/skills/design/SKILL.md","scope":"user","enabled":true},
            {"name":"pdf:pdf","description":"Reads","path":"/Users/me/.codex/plugins/cache/pdf/SKILL.md","scope":"user","enabled":true},
            {"name":"off","scope":"user","enabled":false},
            {"name":"imagegen","scope":"system","enabled":true},
            {"name":"local","description":"","scope":"repo","enabled":true}]}]}}
            """;
        Assert.Equal(
            [
                new Skill(
                    "design", "Designs", SkillOrigin.Personal, HarnessKind.Codex,
                    "/Users/me/.codex/skills/design/SKILL.md"),
                new Skill(
                    "pdf:pdf", "Reads", SkillOrigin.Plugin, HarnessKind.Codex,
                    "/Users/me/.codex/plugins/cache/pdf/SKILL.md"),
                new Skill("local", "", SkillOrigin.Project, HarnessKind.Codex)
            ],
            SkillFinder.ReadCodexSkills(line));
    }

    [Fact]
    public void ReadsCodexSkillsWithPathsFromWindows()
    {
        const string line = """
            {"id":2,"result":{"data":[{"skills":[
            {"name":"pdf","path":"C:\\Users\\me\\.codex\\plugins\\cache\\pdf\\SKILL.md","scope":"user"},
            {"name":"notes","path":"\\\\?\\C:\\Users\\me\\.codex\\skills\\notes\\SKILL.md","scope":"user"}]}]}}
            """;
        List<Skill> skills = SkillFinder.ReadCodexSkills(line);
        Assert.Equal(SkillOrigin.Plugin, skills[0].Origin);
        Assert.Equal(SkillOrigin.Personal, skills[1].Origin);
        Assert.Equal(@"C:\Users\me\.codex\skills\notes\SKILL.md", skills[1].File);
    }

    [Fact]
    public void ReadsAntigravitySkillsFromItsFolders()
    {
        using var files = new SkillTestFiles();
        files.Write("", "project/.git/HEAD");
        files.Write("", "project/app/main.go");
        files.Write("---\nname: deploy\ndescription: Of the project\n---\n", "project/.agents/skills/deploy/SKILL.md");
        files.Write("---\nname: outside\n---\n", ".agents/skills/outside/SKILL.md");
        files.Write("---\nname: deploy\ndescription: Of the user\n---\n", "home/.gemini/config/skills/deploy/SKILL.md");
        files.Write("No fields", "home/.gemini/config/skills/plain/SKILL.md");
        files.Write("---\r\nname: chart\r\n---\r\n", "home/.gemini/config/plugins/charts/skills/chart/SKILL.md");
        files.Write("---\nname: hidden\n---\n", "home/.gemini/config/plugins/off/skills/hidden/SKILL.md");
        files.Write("""{"plugins":{"off":{"enabled":false}}}""", "home/.gemini/config/config.json");

        List<Skill> skills = SkillFinder.ReadAntigravitySkills(files.PathOf("project/app"), files.PathOf("home"));
        Assert.Equal(["deploy", "plain", "chart"], skills.Select(skill => skill.Name));
        Assert.Equal(["Of the project", "", ""], skills.Select(skill => skill.Details));
        Assert.Equal(
            [SkillOrigin.Project, SkillOrigin.Personal, SkillOrigin.Plugin], skills.Select(skill => skill.Origin));
        Assert.Equal(files.PathOf("project/.agents/skills/deploy/SKILL.md"), skills[0].File);
    }

    [Fact]
    public void ReadsTheClosestSkillOfOtherAgentsFirst()
    {
        using var files = new SkillTestFiles();
        files.Write("", "project/.git/HEAD");
        files.Write("---\nname: deploy\ndescription: Of the app\n---\n", "project/app/.opencode/skills/deploy/SKILL.md");
        files.Write("---\nname: deploy\ndescription: Of the project\n---\n", "project/.agents/skills/deploy/SKILL.md");
        files.Write("---\nname: notes\n---\n", "home/.config/opencode/skills/notes/SKILL.md");

        List<Skill> skills = SkillFinder.ReadSkillFolders(
            HarnessKind.OpenCode, files.PathOf("project/app"), files.PathOf("home"));
        Assert.Equal(["deploy", "notes"], skills.Select(skill => skill.Name));
        Assert.Equal("Of the app", skills[0].Details);
        Assert.All(skills, skill => Assert.Equal(HarnessKind.OpenCode, skill.Harness));
    }

    [Fact]
    public void FindsTheFilesOfClaudeSkills()
    {
        using var files = new SkillTestFiles();
        string[] paths = [
            "project/.claude/skills/deploy/SKILL.md",
            "home/.claude/commands/commit.md",
            "home/.claude/plugins/synced/me/grill-me/skills/grill-me/SKILL.md",
            "home/.claude/skills/synced/me/docs/SKILL.md",
            "tools/skills/pdf/SKILL.md"
        ];
        files.Write("", "project/.git/HEAD");
        foreach (string path in paths)
        {
            files.Write("x", path);
        }
        var installation = new JsonObject { ["installPath"] = files.PathOf("tools") };
        var plugins = new JsonObject { ["tools@shop"] = new JsonArray(installation) };
        files.Write(
            new JsonObject { ["plugins"] = plugins }.ToLine(), "home/.claude/plugins/installed_plugins.json");

        var finder = new ClaudeSkillFiles(files.PathOf("project"), files.PathOf("home"));
        string?[] found = [
            finder.Find("deploy", SkillOrigin.Project),
            finder.Find("commit", SkillOrigin.Personal),
            finder.Find("grill-me:grill-me", SkillOrigin.Account),
            finder.Find("anthropic-skills:docs", SkillOrigin.Account),
            finder.Find("tools:pdf", SkillOrigin.Plugin)
        ];
        Assert.Equal(paths.Select(files.PathOf), found);
        Assert.Null(finder.Find("deploy", SkillOrigin.Personal));
        Assert.Null(finder.Find("other:pdf", SkillOrigin.Plugin));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ReadsLongAndQuotedFields(string lineEnding)
    {
        string text = string.Join(
            lineEnding, "---", "name: \"release-notes\"", "description: >-", "  Writes the notes.",
            "  Use it for: releases.", "other: 'yes'", "---", "name: not a field");
        Assert.Equal("name: not a field", SkillFile.Instructions(text));
        Assert.Equal("Only text", SkillFile.Instructions("Only text"));
        var expectedFields = new Dictionary<string, string>
        {
            ["name"] = "release-notes",
            ["description"] = "Writes the notes. Use it for: releases.",
            ["other"] = "yes"
        };
        Assert.Equal(expectedFields, SkillFile.Fields(text));
    }
}

public class SkillUseTests
{
    private readonly Skill grillMe =
        new("tools:grill-me", "", SkillOrigin.Account, HarnessKind.ClaudeCode, "/x/SKILL.md");
    private readonly Skill design = new("design", "", SkillOrigin.Personal, HarnessKind.Codex, "/y/SKILL.md");

    [Fact]
    public void OffersTheSkillsOfAllAgents()
    {
        var ownGrillMe = new Skill("grill-me", "", SkillOrigin.Personal, HarnessKind.Codex);
        var withoutFile = new Skill("lost", "", SkillOrigin.Other, HarnessKind.ClaudeCode);
        ValueList<Skill> all = [grillMe, withoutFile, design, ownGrillMe];
        Assert.Equal([grillMe, withoutFile, design], SkillUse.SkillsFor(HarnessKind.ClaudeCode, all));
        Assert.Equal([design, ownGrillMe], SkillUse.SkillsFor(HarnessKind.Codex, all));
        Assert.Equal([grillMe, design], SkillUse.SkillsFor(HarnessKind.Antigravity, all));
        Assert.Equal([grillMe, ownGrillMe], SkillUse.SuggestionsFor("/GR", all));
        Assert.Empty(SkillUse.SuggestionsFor("/grill-me ", all));
        Assert.Empty(SkillUse.SuggestionsFor("", all));
    }

    [Fact]
    public void LetsAnAgentStartItsOwnSkill()
    {
        ValueList<Skill> all = [grillMe, design];
        Assert.Equal(
            "/tools:grill-me about this", SkillUse.Prepare("/grill-me about this", HarnessKind.ClaudeCode, all));
        Assert.Equal("$design", SkillUse.Prepare("/design", HarnessKind.Codex, all));
    }

    [Theory]
    [InlineData(HarnessKind.Codex, "\n")]
    [InlineData(HarnessKind.Antigravity, "\r\n")]
    public void GivesTheInstructionsToOtherAgents(HarnessKind harness, string lineEnding)
    {
        using var files = new SkillTestFiles();
        string text = string.Join(lineEnding, "---", "name: notes", "---", "Write notes for $ARGUMENTS.");
        files.Write(text, "notes/SKILL.md");
        var notes = new Skill(
            "notes", "", SkillOrigin.Personal, HarnessKind.ClaudeCode, files.PathOf("notes/SKILL.md"));

        string message = SkillUse.Prepare("/notes version 2\nin Dutch", harness, [notes]);
        Assert.Contains("<skill>\nWrite notes for version 2\nin Dutch.\n</skill>", message);
        Assert.Contains("are in " + files.PathOf("notes"), message);
        Assert.EndsWith("My request: version 2\nin Dutch", message);
        Assert.DoesNotContain("name: notes", message);
        // The file of this one does not exist.
        Assert.Throws<CrosscodeError>(() => SkillUse.Prepare("/grill-me", HarnessKind.Codex, [grillMe]));
    }

    [Fact]
    public void LeavesOtherMessagesAlone()
    {
        string[] messages = ["/compact", "/Users/me/design is wrong", "hello /design", "/", ""];
        foreach (string message in messages)
        {
            Assert.Equal(message, SkillUse.Prepare(message, HarnessKind.ClaudeCode, [grillMe, design]));
        }
        Assert.False(SkillUse.MayUseSkill("/Users/me"));
    }
}

public class SkillTextTests
{
    private const string Example =
        "---\nname: notes\ndescription: >-\n  Writes the notes.\n  Use it often.\nallowed-tools: Read\n---\n"
        + "\nRead the commits.\n";

    [Fact]
    public void ChangesOnePartAndKeepsTheRest()
    {
        var text = new SkillText(Example);
        Assert.Equal("Writes the notes. Use it often.", text.Details);
        text = text with { Details = "New" };
        text = text with { Name = "release-notes" };
        text = text with { Instructions = text.Instructions + "\nMore\n" };
        Assert.Equal(
            "---\nname: release-notes\ndescription: New\nallowed-tools: Read\n---\n\nRead the commits.\n\nMore\n",
            text.WholeFile);
    }

    /// <summary>Otherwise the text would jump while the user types.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a ")]
    [InlineData(" a")]
    [InlineData("a: b")]
    [InlineData("say \"hi\"")]
    [InlineData("C:\\new")]
    [InlineData("# x")]
    [InlineData("true")]
    [InlineData("12")]
    [InlineData("two\nlines")]
    [InlineData("it's")]
    [InlineData("'a'")]
    [InlineData("é 🎉")]
    [InlineData("\"")]
    [InlineData("- a")]
    [InlineData("a\n")]
    public void GivesBackExactlyWhatWasTyped(string typedText)
    {
        string[] starts = ["", "No fields", Example];
        foreach (string start in starts)
        {
            SkillText text = new SkillText(start) with
            {
                Details = typedText,
                Instructions = typedText,
                Name = typedText
            };
            Assert.Equal(typedText, text.Details);
            Assert.Equal(typedText, text.Name);
            Assert.Equal(typedText, text.Instructions);
        }
    }

    /// <summary>A text box on Windows ends its lines with two characters.</summary>
    [Fact]
    public void AcceptsLineEndingsOfWindows()
    {
        var text = new SkillText(Example.Replace("\n", "\r\n"));
        Assert.Equal(new SkillText(Example), text);
        text = text with { Details = "one\r\ntwo", Instructions = "three\r\nfour" };
        Assert.Equal("one\ntwo", text.Details);
        Assert.Equal("three\nfour", text.Instructions);
        Assert.DoesNotContain("\r", text.WholeFile);
    }

    [Fact]
    public void SettingTheSameValueChangesNothing()
    {
        var text = new SkillText(Example);
        SkillText sameText = text with
        {
            Name = text.Name,
            Details = text.Details,
            Instructions = text.Instructions
        };
        Assert.Equal(new SkillText(Example), sameText);
    }

    [Fact]
    public void ReadsQuotes()
    {
        var text = new SkillText("---\nname: 'it''s'\ndescription: \"a \\\"b\\\"\n  c\"\n---\nx");
        Assert.Equal("it's", text.Name);
        Assert.Equal("a \"b\" c", text.Details);
        Assert.Equal("x", text.Instructions);
    }

    [Theory]
    [InlineData("Release Notes", "release-notes")]
    [InlineData("  a  --b_c ", "a-b-c")]
    [InlineData("Café!", "cafe")]
    [InlineData("../x", "x")]
    [InlineData("???", "")]
    public void CleansNames(string typedName, string expected)
    {
        Assert.Equal(expected, SkillText.CleanName(typedName));
    }
}

public class SkillStorageTests
{
    private static readonly HarnessKind[] Agents =
        [HarnessKind.ClaudeCode, HarnessKind.Codex, HarnessKind.Antigravity];

    private static SkillStorage MakeStorage(SkillTestFiles files)
    {
        files.Write("", "project/.git/HEAD");
        // Without this, the tests would leave files in the user's own Recycle Bin.
        return new SkillStorage(
            files.PathOf("project"), files.PathOf("home"),
            moveToRecycleBin: item => RecycleBin.MoveIntoFolder(item, files.PathOf("bin")));
    }

    private static SkillText MakeText(string name)
    {
        return new SkillText($"---\nname: {name}\ndescription: Old\n---\n\nDo it\n");
    }

    private static Skill ClaudeSkill(string name, SkillOrigin origin, string file)
    {
        return new Skill(name, "", origin, HarnessKind.ClaudeCode, file);
    }

    /// <summary>The paths of the skill in the folder of each agent.</summary>
    private static string[] Places(string name, SkillOrigin origin)
    {
        string[] folders = origin == SkillOrigin.Personal
            ? ["home/.agents", "home/.claude", "home/.gemini/config"]
            : ["project/.agents", "project/.claude"];
        return folders.Select(folder => $"{folder}/skills/{name}").ToArray();
    }

    [Theory]
    [InlineData(SkillOrigin.Personal)]
    [InlineData(SkillOrigin.Project)]
    public void CreatesRenamesAndDeletesForAllAgents(SkillOrigin origin)
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        ValueList<Skill> skills = storage.Create(MakeText("My Notes"), Agents, origin);
        Assert.Equal(Agents, skills.Select(skill => skill.Harness));
        Assert.All(skills, skill => Assert.Equal("my-notes", skill.Name));
        Assert.All(skills, skill => Assert.True(storage.IsShared(skill)));
        foreach (string place in Places("my-notes", origin))
        {
            Assert.True(File.Exists(files.PathOf(place + "/SKILL.md")));
        }
        Assert.Throws<CrosscodeError>(() => storage.Create(MakeText("my-notes"), Agents, origin));

        // Also works from the link in the folder of one agent.
        Skill linkedSkill = skills[0] with { File = files.PathOf(Places("my-notes", origin)[1] + "/SKILL.md") };
        var document = new SkillDocument(linkedSkill);
        document = document with { Text = document.Text with { Name = "Other Notes", Details = "New" } };
        document = storage.Save(document);
        Assert.Equal("other-notes", document.Skill.Name);
        Assert.False(document.HasUnsavedEdits);
        foreach (string place in Places("other-notes", origin))
        {
            Assert.Contains("New", File.ReadAllText(files.PathOf(place + "/SKILL.md")));
        }

        Assert.False(storage.DeletionOf(document.Skill)?.IsLink);
        Assert.NotNull(storage.Delete(document.Skill));
        string[] oldPlaces = [.. Places("my-notes", origin), .. Places("other-notes", origin)];
        foreach (string place in oldPlaces)
        {
            Assert.False(FolderLinks.IsTaken(files.PathOf(place)));
        }
        Assert.True(File.Exists(files.PathOf("bin/other-notes/SKILL.md")));
    }

    /// <summary>The project can be in another place on the computer of a colleague.</summary>
    [Fact]
    public void LinksInAProjectStillWorkAfterMovingIt()
    {
        using var files = new SkillTestFiles();
        Assert.SkipUnless(files.CanMakeSymbolicLinks(), "This user may only make junctions, which have a full path.");
        MakeStorage(files).Create(MakeText("notes"), Agents, SkillOrigin.Project);
        Directory.Move(files.PathOf("project"), files.PathOf("moved"));
        Assert.True(File.Exists(files.PathOf("moved/.claude/skills/notes/SKILL.md")));
    }

    [Fact]
    public void WorksWhenTheWholeFolderIsALink()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write("", "home/.agents/skills/notes.txt");
        files.Write("", "home/.claude/settings.json");
        FolderLinks.Make(files.PathOf("home/.claude/skills"), files.PathOf("home/.agents/skills"));
        Skill skill = storage.Create(MakeText("notes"), Agents, SkillOrigin.Personal)[0];
        Assert.True(File.Exists(files.PathOf("home/.claude/skills/notes/SKILL.md")));

        var document = new SkillDocument(skill);
        document = storage.Save(document with { Text = document.Text with { Name = "other" } });
        Assert.True(File.Exists(files.PathOf("home/.claude/skills/other/SKILL.md")));
        storage.Delete(document.Skill);
        Assert.False(Path.Exists(files.PathOf("home/.agents/skills/other")));
    }

    [Fact]
    public void DoesNotHideTheSkillOfOneAgent()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write("x", "home/.claude/skills/notes/SKILL.md");
        Assert.Throws<CrosscodeError>(() => storage.Create(MakeText("notes"), Agents, SkillOrigin.Personal));
        Assert.False(Path.Exists(files.PathOf("home/.agents/skills/notes")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("---\nname: a\n---\nx")]
    [InlineData("---\nname: a\ndescription: b\n---\n")]
    [InlineData("---\nname: ?\ndescription: b\n---\nx")]
    public void RefusesIncompleteSkills(string text)
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        Assert.Throws<CrosscodeError>(() => storage.Create(new SkillText(text), Agents, SkillOrigin.Personal));
        Assert.False(Path.Exists(files.PathOf("home/.agents")));
    }

    [Fact]
    public void DoesNotRenameToTheNameOfAnotherSkill()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        Skill first = storage.Create(MakeText("first"), Agents, SkillOrigin.Personal)[0];
        storage.Create(MakeText("second"), Agents, SkillOrigin.Personal);
        var document = new SkillDocument(first);
        document = document with { Text = document.Text with { Name = "second" } };
        Assert.Throws<CrosscodeError>(() => storage.Save(document));
        Assert.Equal("first", new SkillDocument(first).Text.Name);
    }

    /// <summary>Windows and most Macs see "Notes" and "notes" as the same folder.</summary>
    [Fact]
    public void ChangesOnlyTheCapitalsOfAName()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write(MakeText("Notes").WholeFile, "home/.claude/skills/Notes/SKILL.md");
        string file = files.PathOf("home/.claude/skills/Notes/SKILL.md");
        var document = new SkillDocument(ClaudeSkill("Notes", SkillOrigin.Personal, file));
        storage.Save(document with { Text = document.Text with { Name = "notes" } });
        string folder = Assert.Single(Directory.GetDirectories(files.PathOf("home/.claude/skills")));
        Assert.Equal("notes", Path.GetFileName(folder));
    }

    [Fact]
    public void CopiesTheOtherFilesToo()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write("x", "home/.claude/skills/notes/SKILL.md");
        files.Write("echo", "home/.claude/skills/notes/scripts/run.sh");
        Skill source = ClaudeSkill(
            "notes", SkillOrigin.Personal, files.PathOf("home/.claude/skills/notes/SKILL.md"));
        Skill copy = storage.Create(MakeText("copy"), Agents, SkillOrigin.Personal, copying: source)[0];
        Assert.True(File.Exists(files.PathOf("home/.agents/skills/copy/scripts/run.sh")));
        Assert.Equal(1, storage.DeletionOf(copy)?.OtherFileCount);
    }

    /// <summary>Codex tells where a link leads to. Only the link may be deleted or renamed.</summary>
    [Fact]
    public void LeavesTheOriginalOfALinkAlone()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write(MakeText("notes").WholeFile, "elsewhere/notes/SKILL.md");
        files.Write("", "home/.codex/skills/other.txt");
        FolderLinks.Make(files.PathOf("home/.codex/skills/notes"), files.PathOf("elsewhere/notes"));
        string original = files.PathOf("elsewhere/notes/SKILL.md");
        var skill = new Skill("notes", "", SkillOrigin.Personal, HarnessKind.Codex, original);

        var document = new SkillDocument(skill);
        document = storage.Save(document with { Text = document.Text with { Name = "renamed" } });
        Assert.True(File.Exists(files.PathOf("home/.codex/skills/renamed/SKILL.md")));
        Assert.Contains("name: renamed", File.ReadAllText(original));

        Assert.True(storage.DeletionOf(document.Skill)?.IsLink);
        storage.Delete(document.Skill);
        Assert.False(FolderLinks.IsTaken(files.PathOf("home/.codex/skills/renamed")));
        Assert.True(File.Exists(original));
    }

    [Theory]
    [InlineData(SkillOrigin.Personal, "elsewhere/SKILL.md")]
    [InlineData(SkillOrigin.Account, "home/.claude/skills/synced/account/a/SKILL.md")]
    public void DeletesOnlyTheUsersOwnSkills(SkillOrigin origin, string path)
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write("x", path);
        Skill skill = ClaudeSkill("a", origin, files.PathOf(path));
        Assert.Null(storage.DeletionOf(skill));
        Assert.Throws<CrosscodeError>(() => storage.Delete(skill));
        Assert.True(File.Exists(files.PathOf(path)));
    }

    /// <summary>Without this, a file directly in the folder would take all other skills with it.</summary>
    [Theory]
    [InlineData("home/.claude/skills/SKILL.md")]
    [InlineData("home/.claude/commands/review.md")]
    public void DeletesOnlyTheFileWhenItHasNoFolder(string path)
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write("x", path);
        Skill skill = ClaudeSkill("a", SkillOrigin.Personal, files.PathOf(path));
        Assert.Equal(files.PathOf(path), storage.DeletionOf(skill)?.Item);
        Assert.Equal(0, storage.DeletionOf(skill)?.OtherFileCount);
        storage.Delete(skill);
        Assert.False(File.Exists(files.PathOf(path)));
    }

    [Fact]
    public void DoesNotWriteOverChangesOfAnotherApp()
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        Skill skill = storage.Create(MakeText("notes"), Agents, SkillOrigin.Personal)[0];
        var document = new SkillDocument(skill);
        document = document with { Text = document.Text with { Instructions = "mine" } };
        files.Write("theirs", "home/.agents/skills/notes/SKILL.md");
        Assert.Throws<SkillDocumentOtherVersionError>(() => storage.Save(document));
        Assert.True(document.HasUnsavedEdits);
        storage.Save(document, replacesOtherVersion: true);
        Assert.Equal("mine", new SkillDocument(skill).Text.Instructions);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void KeepsTheLineEndingsOfAFile(string lineEnding)
    {
        using var files = new SkillTestFiles();
        SkillStorage storage = MakeStorage(files);
        files.Write(MakeText("notes").WholeFile.Replace("\n", lineEnding), "home/.claude/skills/notes/SKILL.md");
        string file = files.PathOf("home/.claude/skills/notes/SKILL.md");
        var document = new SkillDocument(ClaudeSkill("notes", SkillOrigin.Personal, file));
        Assert.Equal("Do it\n", document.Text.Instructions);
        Assert.False(document.HasUnsavedEdits);

        SkillDocument saved = storage.Save(
            document with { Text = document.Text with { Details = "New", Instructions = "One\nTwo\n" } });
        Assert.False(saved.HasUnsavedEdits);
        string expected = "---\nname: notes\ndescription: New\n---\n\nOne\nTwo\n".Replace("\n", lineEnding);
        // Compares bytes, so that a byte order mark would be noticed too.
        Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(file));
        // Nothing else changed the file, so saving again works.
        storage.Save(saved with { Text = saved.Text with { Details = "Newer" } });
    }

    [Fact]
    public void RefusesAFileThatHoldsNoText()
    {
        using var files = new SkillTestFiles();
        files.Write("", "SKILL.md");
        File.WriteAllBytes(files.PathOf("SKILL.md"), [0x61, 0xFF, 0x62]);
        Skill skill = ClaudeSkill("a", SkillOrigin.Personal, files.PathOf("SKILL.md"));
        Assert.Throws<CrosscodeError>(() => new SkillDocument(skill));
    }

    [Fact]
    public void FindsClaudeSkillsInFoldersWithAnotherName()
    {
        using var files = new SkillTestFiles();
        files.Write(MakeText("release-notes").WholeFile, "home/.claude/skills/notes/SKILL.md");
        var finder = new ClaudeSkillFiles(files.PathOf("project"), files.PathOf("home"));
        string? file = finder.Find("release-notes", SkillOrigin.Personal);
        Assert.Equal(files.PathOf("home/.claude/skills/notes/SKILL.md"), file);
    }
}

public class FolderLinksTests
{
    [Fact]
    public void FollowsLinksToTheRealPlace()
    {
        using var files = new SkillTestFiles();
        files.Write("x", "real/inside/file.txt");
        FolderLinks.Make(files.PathOf("link"), files.PathOf("real"));
        Assert.True(FolderLinks.IsLink(files.PathOf("link")));
        Assert.False(FolderLinks.IsLink(files.PathOf("real")));
        Assert.Equal(
            files.PathOf("real/inside/file.txt"), FolderLinks.RealPathOf(files.PathOf("link/inside/file.txt")));
        Assert.Equal(files.PathOf("real/new.txt"), FolderLinks.RealPathOf(files.PathOf("link/new.txt")));

        FolderLinks.Remove(files.PathOf("link"));
        Assert.False(FolderLinks.IsTaken(files.PathOf("link")));
        Assert.True(File.Exists(files.PathOf("real/inside/file.txt")));
    }

    [Fact]
    public void NoticesLinksThatLeadNowhere()
    {
        using var files = new SkillTestFiles();
        files.Write("x", "real/file.txt");
        FolderLinks.Make(files.PathOf("link"), files.PathOf("real"));
        Directory.Delete(files.PathOf("real"), recursive: true);
        Assert.True(FolderLinks.IsTaken(files.PathOf("link")));
        FolderLinks.Remove(files.PathOf("link"));
        Assert.False(FolderLinks.IsTaken(files.PathOf("link")));
    }

    [Theory]
    [InlineData(@"\\?\C:\code\shop", @"C:\code\shop")]
    [InlineData(@"\\?\UNC\server\code", @"\\server\code")]
    [InlineData(@"C:\code", @"C:\code")]
    [InlineData("/code", "/code")]
    public void RemovesTheMarkOfLongPaths(string path, string expected)
    {
        Assert.Equal(expected, FolderLinks.WithoutLongPathMark(path));
    }

    /// <summary>A mistake in this form would only show up on Windows, for users without special rights.</summary>
    [Fact]
    public void DescribesAJunctionTheWayWindowsReadsIt()
    {
        byte[] note = FolderLinks.JunctionNote(@"C:\a");
        const string pathForWindows = @"\??\C:\a";
        const string pathToShow = @"C:\a";
        const int headerLength = 8;
        const int pathsStart = 16;
        Assert.Equal(0xA0000003, BitConverter.ToUInt32(note, 0));
        Assert.Equal(note.Length - headerLength, BitConverter.ToUInt16(note, 4));
        Assert.Equal(0, BitConverter.ToUInt16(note, 8));
        Assert.Equal(pathForWindows.Length * 2, BitConverter.ToUInt16(note, 10));
        Assert.Equal(pathForWindows.Length * 2 + 2, BitConverter.ToUInt16(note, 12));
        Assert.Equal(pathToShow.Length * 2, BitConverter.ToUInt16(note, 14));
        Assert.Equal(
            pathForWindows + "\0" + pathToShow + "\0", Encoding.Unicode.GetString(note[pathsStart..]));
    }
}

/// <summary>A temporary folder with files for one test.</summary>
internal sealed class SkillTestFiles : IDisposable
{
    private readonly string root;

    public SkillTestFiles()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"crosscode-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        // The temporary folder can be behind a link, as on a Mac. Real paths are easier to compare.
        root = FolderLinks.RealPathOf(folder);
    }

    public string PathOf(string path) => FilePaths.InFolder(root, path);

    public void Write(string text, string path)
    {
        string file = PathOf(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    /// <summary>Windows only allows this with special rights, or in its developer mode.</summary>
    public bool CanMakeSymbolicLinks()
    {
        string link = PathOf("test-link");
        try
        {
            Directory.CreateSymbolicLink(link, root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        FolderLinks.Remove(link);
        return true;
    }

    public void Dispose() => PathTools.DeleteFolder(root);
}

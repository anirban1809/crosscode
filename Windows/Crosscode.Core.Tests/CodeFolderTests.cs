using System.Text.Json;
using Xunit;

namespace Crosscode.Core.Tests;

public class CodeFolderTests
{
    /// <summary>A name with signs that need care. Windows does not allow a ":" in the name of a file.</summary>
    private static readonly string ListFile = OperatingSystem.IsWindows() ? "src/list view 1.ts" : "src/list view:1.ts";

    private static readonly string[] CommitArguments = [
        "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
        "commit", "--quiet", "--message", "Start"
    ];

    private static void Write(TestFolder folder, string path, string text)
    {
        string file = Path.Combine(folder.Path, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static async Task<CodeFolder> MakeCode(TestFolder folder, bool usesGit)
    {
        Write(folder, ListFile, "let Order = 1\n\torder(\u00FC)\n");
        Write(folder, "src/deep/other.ts", "nothing\r\nORDER here\r\n");
        Write(folder, "readme.md", "An order\n");
        Write(folder, ".gitignore", usesGit ? "*.log\nnode_modules/\n" : "*.log\n");
        Write(folder, "debug.log", "order\n");
        Write(folder, "node_modules/x/index.js", "order\n");
        File.WriteAllBytes(Path.Combine(folder.Path, "picture.dat"), [1, 0, 2]);
        if (usesGit)
        {
            await new Git(folder.Path).Run(["init", "--quiet"]);
        }
        return new CodeFolder(folder.Path, usesGit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchesFiles(bool usesGit)
    {
        using var folder = new TestFolder();
        CodeFolder code = await MakeCode(folder, usesGit);

        ValueList<string> files = await code.Files();
        Assert.Contains(ListFile, files);
        Assert.Contains("src/deep/other.ts", files);
        Assert.DoesNotContain("debug.log", files);
        Assert.DoesNotContain("node_modules/x/index.js", files);

        ValueList<FileMatches> matches = await code.Search("order", matchesCase: false);
        string[] expectedPaths = [ListFile, "src/deep/other.ts", "readme.md"];
        Assert.Equivalent(expectedPaths, matches.Select(match => match.Path), strict: true);
        FileMatches listMatches = matches.Single(match => match.Path == ListFile);
        Assert.Equal<ValueList<FileMatchesMatch>>(
            [new FileMatchesMatch(1, "let Order = 1"), new FileMatchesMatch(2, "order(\u00FC)")], listMatches.Matches);

        ValueList<FileMatches> exactMatches = await code.Search("ORDER", matchesCase: true);
        Assert.Equal<ValueList<FileMatches>>(
            [new FileMatches("src/deep/other.ts", [new FileMatchesMatch(2, "ORDER here")])], exactMatches);
        Assert.Empty(await code.Search("not in any file", matchesCase: false));
        // Signs with a meaning in search patterns, and text that looks like an option.
        Assert.Single(await code.Search("order(", matchesCase: false));
        Assert.Empty(await code.Search("--help", matchesCase: false));
        // Without git, searching leaves nothing behind in the folder.
        Assert.Equal(usesGit, Path.Exists(Path.Combine(folder.Path, ".git")));
    }

    [Fact]
    public async Task SortsFilesLikeFileExplorer()
    {
        using var folder = new TestFolder();
        foreach (string name in new[] { "step 10.md", "step 2.md", "Beta.md", "alpha.md" })
        {
            Write(folder, name, "text\n");
        }
        ValueList<string> files = await new CodeFolder(folder.Path, UsesGit: false).Files();
        Assert.Equal<ValueList<string>>(["alpha.md", "Beta.md", "step 2.md", "step 10.md"], files);
    }

    [Fact]
    public async Task OpensOnlyTextInsideTheProject()
    {
        using var folder = new TestFolder();
        using var otherFolder = new TestFolder();
        CodeFolder code = await MakeCode(folder, usesGit: false);
        Assert.Equal<ValueList<string>>(["nothing", "ORDER here"], code.Open("src/deep/other.ts").Lines);
        foreach (string path in new[] { "picture.dat", "src", "gone.ts", "../outside.ts" })
        {
            Assert.Throws<CrosscodeError>(() => code.Open(path));
        }

        Write(otherFolder, "secret.txt", "secret\n");
        FolderLinks.Make(Path.Combine(folder.Path, "link"), otherFolder.Path);
        var error = Assert.Throws<CrosscodeError>(() => code.Open("link/secret.txt"));
        Assert.Equal("link/secret.txt is a link to a file outside the project.", error.Message);
    }

    [Fact]
    public async Task SeesEditsThatAreNotCommitted()
    {
        using var folder = new TestFolder();
        CodeFolder code = await MakeCode(folder, usesGit: true);
        var git = new Git(folder.Path);
        await git.Run(["add", "--all"]);
        await git.Run(CommitArguments);
        Assert.False(await code.HasUncommittedEdits("readme.md"));
        Write(folder, "readme.md", "New\n");
        Assert.True(await code.HasUncommittedEdits("readme.md"));
        Assert.False(await code.HasUncommittedEdits(ListFile));

        // A branch can have another version of a file that has no edits in the folder itself.
        await git.Run(["branch", "old"]);
        await git.Run(["add", "--all"]);
        await git.Run(CommitArguments);
        Assert.False(await code.HasUncommittedEdits("readme.md"));
        Assert.True(await code.HasUncommittedEdits("readme.md", startBranch: "old"));
        Assert.False(await code.HasUncommittedEdits("readme.md", startBranch: "gone"));
    }

    [Fact]
    public async Task FindsChangesSinceTheLastCommit()
    {
        using var folder = new TestFolder();
        CodeFolder code = await MakeCode(folder, usesGit: true);
        // Before the first commit, every file is new.
        Assert.Equal(FileChange.Added, (await code.Changes()).OfFile("readme.md"));

        var git = new Git(folder.Path);
        await git.Run(["add", "--all"]);
        await git.Run(CommitArguments);
        Assert.Equal(new FileChanges(), await code.Changes());

        Write(folder, ListFile, "New\n");
        Write(folder, "src/deep/caf\u00E9.ts", "New\n");
        Write(folder, "ready.ts", "New\n");
        await git.Run(["add", "ready.ts"]);
        File.Delete(Path.Combine(folder.Path, "readme.md"));

        FileChanges changes = await code.Changes();
        var expected = new Dictionary<string, FileChange>
        {
            [ListFile] = FileChange.Edited,
            ["src/deep/caf\u00E9.ts"] = FileChange.Added,
            ["ready.ts"] = FileChange.Added,
            ["readme.md"] = FileChange.Deleted
        };
        Assert.Equal(new FileChanges(expected), changes);
        Assert.Null(changes.OfFile("src/deep/other.ts"));

        // A project can be a folder inside a repository. Its paths then start at that folder.
        var innerCode = new CodeFolder(Path.Combine(folder.Path, "src"), UsesGit: true);
        var expectedInside = new Dictionary<string, FileChange>
        {
            [ListFile["src/".Length..]] = FileChange.Edited,
            ["deep/caf\u00E9.ts"] = FileChange.Added
        };
        Assert.Equal(new FileChanges(expectedInside), await innerCode.Changes());
        Assert.Equal(new FileChanges(), await new CodeFolder(folder.Path, UsesGit: false).Changes());
    }

    [Fact]
    public void ReadsConflicts()
    {
        FileChanges changes = FileChanges.Parse("UU a.ts\0AA b.ts\0DU c.ts\0MM d.ts\0AM e.ts\0", projectPath: "");
        var expected = new Dictionary<string, FileChange>
        {
            ["a.ts"] = FileChange.Conflicted,
            ["b.ts"] = FileChange.Conflicted,
            ["c.ts"] = FileChange.Conflicted,
            ["d.ts"] = FileChange.Edited,
            ["e.ts"] = FileChange.Added
        };
        Assert.Equal(new FileChanges(expected), changes);
    }

    [Fact]
    public void CombinesTheChangesInsideAFolder()
    {
        var changes = new FileChanges(new Dictionary<string, FileChange>
        {
            ["new/deep/one.ts"] = FileChange.Added,
            ["new/two.ts"] = FileChange.Added,
            ["mixed/one.ts"] = FileChange.Added,
            ["mixed/two.ts"] = FileChange.Deleted,
            ["merge/one.ts"] = FileChange.Edited,
            ["merge/two.ts"] = FileChange.Conflicted,
            ["top.ts"] = FileChange.Edited
        });
        Assert.Equal(FileChange.Added, changes.InsideFolder("new"));
        Assert.Equal(FileChange.Added, changes.InsideFolder("new/deep"));
        Assert.Equal(FileChange.Edited, changes.InsideFolder("mixed"));
        Assert.Equal(FileChange.Conflicted, changes.InsideFolder("merge"));
        Assert.Null(changes.InsideFolder("other"));
    }

    [Fact]
    public void DescribesSelectedLines()
    {
        var file = new CodeFile("a.md", "one\n```\ntwo\n```\nfive\n");
        Assert.Equal(5, file.Lines.Count);
        CodeSelection firstLine = file.Selection(new LineRange(1, 1));
        Assert.Equal("The user selected line 1 of a.md.\n\n```\none\n```", firstLine.ExplanationForAgent);
        Assert.Contains(
            "lines 2 to 4 of a.md.\n\n````\n```\ntwo\n```\n````",
            file.Selection(new LineRange(2, 4)).ExplanationForAgent);
        Assert.Equal(5, file.Selection(new LineRange(4, 99)).LastLine);
        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.Code(firstLine)), new ChatItem(new ChatItemContent.User("Why?"))
        ];
        Assert.Contains("selected line 1", items.Transcript(maxCharacters: 1_000));
    }

    [Fact]
    public void DescribesTheOpenFile()
    {
        var file = new OpenFile("a.md", "one\n```\ntwo");
        Assert.Equal(
            "The user has a.md open, and selected nothing in it.",
            file.ExplanationForAgent(hasUncommittedEdits: false, wasSentBefore: false));

        // The agent can't see these edits, so it gets the text, but only once.
        string edited = file.ExplanationForAgent(hasUncommittedEdits: true, wasSentBefore: false);
        Assert.EndsWith("This is the user's version:\n\n````\none\n```\ntwo\n````", edited);
        string editedAndSent = file.ExplanationForAgent(hasUncommittedEdits: true, wasSentBefore: true);
        Assert.Contains("not in your copy", editedAndSent);
        Assert.DoesNotContain("two", editedAndSent);

        var longFile = new OpenFile("a.md", new string('x', 40_001));
        string tooLong = longFile.ExplanationForAgent(hasUncommittedEdits: true, wasSentBefore: false);
        Assert.EndsWith("It is too long to repeat here.", tooLong);
        // The agent never got the text, so the next message must not say that it did.
        Assert.Equal(tooLong, longFile.ExplanationForAgent(hasUncommittedEdits: true, wasSentBefore: true));
    }

    [Fact]
    public void RemembersTheFileOfAConversation()
    {
        CodeSelection selection = new CodeFile("a.md", "one\n").Selection(new LineRange(1, 1));
        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.User("Hello"))];
        Assert.Null(items.LatestFilePath());
        items = items.Adding(new ChatItem(new ChatItemContent.Code(selection)));
        Assert.Equal("a.md", items.LatestFilePath());
        items = items.AddingAll([
            new ChatItem(new ChatItemContent.OpenFile("b.md")), new ChatItem(new ChatItemContent.User("Why?"))
        ]);
        Assert.Equal("b.md", items.LatestFilePath());
        Assert.Contains("The user had b.md open.", items.Transcript(maxCharacters: 1_000));

        string saved = JsonSerializer.Serialize(items, Json.Options);
        Assert.Equal(items, JsonSerializer.Deserialize<ValueList<ChatItem>>(saved, Json.Options));
    }

    [Fact]
    public void KnowsWhichViewASessionStartedIn()
    {
        var session = new ChatSession(
            "Why?", Guid.NewGuid(), EnvironmentId: null, new AgentChoice(HarnessKind.Codex), SessionMode.Ask);
        Assert.False(session.IsCodeThread);

        // A question about the whole project has no selected lines.
        session = session with
        {
            Items = [new ChatItem(new ChatItemContent.User("Why?"))],
            StartedInCodeView = true
        };
        string saved = JsonSerializer.Serialize(session, Json.Options);
        Assert.True(JsonSerializer.Deserialize<ChatSession>(saved, Json.Options)!.IsCodeThread);
    }

    [Fact]
    public void ArrangesFilesInFolders()
    {
        var tree = new FileTree(["a/b/one.ts", "a/two.ts", "c.ts"]);
        Assert.Equal(["a", "c.ts"], tree.Rows(new HashSet<string>()).Select(row => row.Path));
        ValueList<FileTreeRow> openRows = tree.Rows(new HashSet<string> { "a", "a/b" });
        Assert.Equal(["a", "a/b", "a/b/one.ts", "a/two.ts", "c.ts"], openRows.Select(row => row.Path));
        Assert.Equal([0, 1, 2, 1, 0], openRows.Select(row => row.Depth));
        Assert.Equal<ValueList<string>>(["a/b", "a"], FileTree.FoldersAbove("a/b/one.ts"));
        // A file outside the project, on Windows.
        Assert.Equal("print.go", FileTree.NameOf(@"C:\Go\src\fmt\print.go"));
    }

    [Fact]
    public void ShortensLongLines()
    {
        string line = new string('x', 5_000) + "Needle" + new string('y', 5_000);
        string shortLine = CodeFolder.Shorten(line, "needle", matchesCase: false);
        Assert.True(shortLine.Length < 250);
        Assert.Contains("Needle", shortLine);
        Assert.StartsWith("...", shortLine);
    }
}

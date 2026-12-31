using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public sealed class ProjectFinderTests : IDisposable
{
    /// <summary>A made-up home folder, filled with the files that other agents would write.</summary>
    private readonly string home = MakeHome();

    private static string MakeHome()
    {
        // Not in the temporary folder, because projects in there are skipped on purpose.
        string realHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string caches = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Path.Combine(realHome, "Library", "Caches");
        string home = Path.Combine(caches, $"crosscode-test-{Guid.NewGuid()}");
        string[] folders = [
            "code/shop/.claude/worktrees/calm-owl", "code/my notes", "code/robot", "code/web", "Documents/Codex/chat"
        ];
        foreach (string folder in folders)
        {
            Directory.CreateDirectory(FilePaths.InFolder(home, folder));
        }
        return FolderLinks.RealPathOf(home);
    }

    public void Dispose() => PathTools.DeleteFolder(home);

    private string PathOf(string path) => FilePaths.InFolder(home, path);

    private async Task StartGitInShop()
    {
        var git = new Git(PathOf("code/shop"));
        await git.Run(["init", "--quiet"]);
        await git.Run([
            "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false",
            "commit", "--quiet", "--allow-empty", "--message", "Start"
        ]);
    }

    private void Write(string text, string path)
    {
        string file = PathOf(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private void WriteForApp(JsonObject content, string path)
    {
        string file = FilePaths.InFolder(ProjectFinder.SupportFolderIn(home), path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content.ToLine());
    }

    private void WriteClaudeProjects(params string[] folders)
    {
        var projects = new JsonObject();
        foreach (string folder in folders)
        {
            projects[folder] = new JsonObject();
        }
        Write(new JsonObject { ["projects"] = projects }.ToLine(), ".claude.json");
    }

    /// <summary>The address of a folder as Visual Studio Code writes it.</summary>
    private static string AddressOf(string folder)
    {
        string path = folder.Replace('\\', '/');
        return "file:///" + Uri.EscapeDataString(path.TrimStart('/')).Replace("%2F", "/");
    }

    [Fact]
    public async Task FindsProjectsOfAllAgents()
    {
        await StartGitInShop();
        string shop = PathOf("code/shop");
        string copy = PathOf("code/shop/.claude/worktrees/calm-owl");
        WriteClaudeProjects(shop, copy, PathOf("code/gone"), home);
        WriteForApp(
            new JsonObject { ["cwd"] = copy, ["originCwd"] = shop, ["lastActivityAt"] = 4_000_000_000_000 },
            "Claude/claude-code-sessions/a/b/local_1.json");
        // Single quotes, because a backslash has another meaning between double ones.
        string[] settings = [
            "model = \"x\"", $"[projects.'{PathOf("code/my notes")}']", "trust_level = \"trusted\"",
            $"[projects.'{PathOf("Documents/Codex/chat")}']", ""
        ];
        Write(string.Join("\r\n", settings), ".codex/config.toml");
        WriteForApp(
            new JsonObject { ["folder"] = AddressOf(PathOf("code/web")) },
            "Cursor/User/workspaceStorage/1/workspace.json");
        WriteForApp(
            new JsonObject { ["folder"] = AddressOf(PathOf("code/robot")) },
            "Antigravity/User/workspaceStorage/1/workspace.json");

        ValueList<FoundProject> found = await new ProjectFinder(home).Find();
        Assert.Equal(["my notes", "robot", "shop", "web"], found.Select(entry => entry.Project.Name).Order());
        // The shop was used last, and two agents know it.
        Assert.Equal("shop", found[0].Project.Name);
        Assert.Equal([FoundProjectSource.ClaudeCode, FoundProjectSource.ClaudeDesktop], found[0].Sources);
        Assert.True(found[0].Project.UsesGit);
        FoundProject notes = found.Single(entry => entry.Project.Name == "my notes");
        Assert.Equal([FoundProjectSource.Codex], notes.Sources);
        Assert.Null(notes.LastUsed);
        Assert.False(notes.Project.UsesGit);
        Assert.False(Path.Exists(PathOf("code/my notes/.git")));
    }

    [Fact]
    public async Task FindsEnvironments()
    {
        const string robot = "code/robot";
        WriteClaudeProjects(PathOf(robot));
        Write("{}", robot + "/package.json");
        Write("""{"env":{"PORT":"1","MODE":"test"}}""", robot + "/.claude/settings.json");
        Write("""{"env":{"PORT":"2"}}""", robot + "/.claude/settings.local.json");
        Write("name = \"No tests\"", robot + "/.codex/environments/other.toml");
        Write("""
            version = 1
            name = "Robot"

            [setup]
            script = '''
            npm ci
            npm run build
            '''

            [[actions]]
            name = "Run"
            icon = "run"
            command = "npm start"

            [[actions]]
            name = "Test"
            icon = "test"
            command = "npm run \"all\""
            """, robot + "/.codex/environments/environment.toml");

        ValueList<FoundProject> found = await new ProjectFinder(home).Find();
        FoundProject project = Assert.Single(found);
        ValueList<WorkEnvironment> environments = project.Project.Environments;
        Assert.Equal(["Default", "Robot"], environments.Select(environment => environment.Name));
        ValueMap<string, string> expectedValues =
            ValueMap<string, string>.Empty.Setting("PORT", "2").Setting("MODE", "test");
        Assert.Equal(expectedValues, environments[0].VariableValues);
        Assert.Equal("npm run \"all\"", environments[1].CheckCommand);
        Assert.Equal(2, project.VariableCount);
    }

    /// <summary>Agents on Windows write "C:\code" as "c:/code" too. That has to stay one project.</summary>
    [Fact]
    public async Task FindsOneProjectForAllWaysToWriteItsPath()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has more than one way to write a path.");
        string robot = PathOf("code/robot");
        string otherWay = char.ToLowerInvariant(robot[0]) + robot[1..].Replace('\\', '/').ToUpperInvariant();
        WriteClaudeProjects(robot, otherWay);
        Write($"[projects.'\\\\?\\{robot}']", ".codex/config.toml");
        FoundProject project = Assert.Single(await new ProjectFinder(home).Find());
        Assert.Equal([FoundProjectSource.ClaudeCode, FoundProjectSource.Codex], project.Sources);
    }

    [Fact]
    public async Task FindsProjectsOfClaudeDesktopWhenItIsAPackage()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has these packages.");
        string robot = PathOf("code/robot");
        Write(
            new JsonObject { ["cwd"] = robot }.ToLine(),
            "AppData/Local/Packages/Claude_abc/LocalCache/Roaming/Claude/claude-code-sessions/a/local_1.json");
        FoundProject project = Assert.Single(await new ProjectFinder(home).Find());
        Assert.Equal([FoundProjectSource.ClaudeDesktop], project.Sources);
    }

    [Theory]
    [InlineData("/code/my shop", "-code-my-shop")]
    [InlineData(@"C:\code\my shop", "C--code-my-shop")]
    [InlineData("C:/code/my shop", "C--code-my-shop")]
    public void KnowsWhereClaudeKeepsItsChats(string folder, string expected)
    {
        Assert.Equal(expected, ProjectFinder.ClaudeChatFolderName(folder));
    }

    [Theory]
    [InlineData("/code/shop/.claude/worktrees/calm-owl", "/code/shop")]
    [InlineData(@"C:\code\shop\.claude\worktrees\calm-owl", @"C:\code\shop")]
    [InlineData(@"C:\code\shop", @"C:\code\shop")]
    public void CountsACopyAsTheProjectItself(string folder, string expected)
    {
        Assert.Equal(expected, ProjectFinder.ProjectFolderOf(folder));
    }

    [Theory]
    [InlineData("file:///code/my%20shop", "/code/my shop")]
    [InlineData("file:///c%3A/code/my%20shop", "c:/code/my shop")]
    [InlineData("file:///C:/code", "C:/code")]
    [InlineData("file://server/code", null)]
    [InlineData("vscode-remote://wsl%2Bubuntu/home/me/code", null)]
    public void ReadsTheAddressOfAFolder(string address, string? expected)
    {
        Assert.Equal(expected, ProjectFinder.FolderFromAddress(address));
    }

    [Fact]
    public void ReadsTheProjectsOfCodexOnWindows()
    {
        const string settings =
            "[projects.'c:\\code\\new shop']\r\ntrust_level = \"trusted\"\r\n\r\n[projects.\"C:\\\\code\\\\notes\"]\r\n"
            + "[mcp_servers.x]\r\n";
        Assert.Equal([@"c:\code\new shop", @"C:\code\notes"], ProjectFinder.CodexFolders(settings));
    }

    [Fact]
    public void ReadsTomlWithLineEndingsOfWindows()
    {
        const string text =
            "name = \"Robot\"\r\n[setup]\r\nscript = '''\r\none\r\ntwo\r\n'''\r\n# x = \"y\"\r\nport = 1\r\n";
        List<SimpleToml.Section> sections = SimpleToml.ReadSections(text);
        Assert.Equal(["", "setup"], sections.Select(section => section.Name));
        Assert.Equal("Robot", sections[0].Values["name"]);
        Assert.Equal("one\ntwo\n", sections[1].Values["script"]);
        Assert.Single(sections[1].Values);
    }
}

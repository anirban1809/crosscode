using Xunit;

namespace Crosscode.Core.Tests;

public class WorkPlaceTests
{
    private static void Write(string text, string name, string folder)
    {
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string Read(string name, string folder) => File.ReadAllText(Path.Combine(folder, name));

    private static ChatSession MakeSession(Project project, WorkPlace? workPlace)
    {
        var agent = new AgentChoice(HarnessKind.ClaudeCode);
        return new ChatSession("Hello", project.Id, EnvironmentId: null, agent, SessionMode.Edit)
        {
            WorkPlace = workPlace
        };
    }

    [Fact]
    public async Task ChangesAGitProjectDirectlyWithoutTouchingItsRepository()
    {
        using TestProject test = await TestProject.Make();
        string folder = test.ProjectPath;
        var userGit = new Git(folder);

        // The user has a staged file, an edit that is not staged, and a new file.
        Write("staged\n", "staged.txt", folder);
        await userGit.Run(["add", "staged.txt"]);
        Write("my edit\n", "notes.txt", folder);
        Write("mine\n", "mine.txt", folder);
        string statusBefore = await userGit.Run(["status", "--porcelain"]);
        string commitBefore = await userGit.HeadCommit();

        Project project = await ProjectMaker.OpenExisting(folder, usesGit: true);
        Workspace workspace = await Workspace.UseFolder(project, test.Storage);
        Assert.True(workspace.IsProjectFolder);
        Assert.Equal(project.Folder, workspace.Folder);
        var worktree = new Worktree(workspace, test.Storage);
        // The user's own edits are not changes to review.
        Assert.Empty(await worktree.UncommittedDiff());

        // The agent's changes are in the project folder right away.
        Write("agent\n", "notes.txt", workspace.Folder);
        Write("agent\n", "extra.txt", workspace.Folder);
        Assert.Equal("agent\n", Read("notes.txt", folder));
        ValueList<FileDiff> changes = await worktree.UncommittedDiff();
        Assert.Equal(["extra.txt", "notes.txt"], changes.Select(file => file.Path));

        // Discarding only takes away what the agent did.
        await worktree.Reset("HEAD");
        Assert.Equal("my edit\n", Read("notes.txt", folder));
        Assert.Equal("mine\n", Read("mine.txt", folder));
        Assert.False(File.Exists(Path.Combine(folder, "extra.txt")));
        Assert.Equal(statusBefore, await userGit.Run(["status", "--porcelain"]));

        // Keeping changes does not commit them to the user's branch.
        Write("agent\n", "notes.txt", workspace.Folder);
        await worktree.CommitAll("Keep");
        Assert.Equal("agent\n", Read("notes.txt", folder));
        Assert.Equal(commitBefore, await userGit.HeadCommit());
        Assert.Equal("main", await userGit.CurrentBranch());
        Assert.Equal("* main\n", await userGit.Run(["branch", "--list"]));
        Assert.Equal(statusBefore, await userGit.Run(["status", "--porcelain"]));
    }

    [Fact]
    public async Task AWorktreeLeavesTheProjectFolderAlone()
    {
        using TestProject test = await TestProject.Make();
        Workspace workspace = await Workspace.Create("Try", test.ProjectPath, test.Storage);
        Assert.False(workspace.IsProjectFolder);
        Write("agent\n", "notes.txt", workspace.Folder);
        Assert.Equal("one\ntwo\nthree\n", Read("notes.txt", test.ProjectPath));
    }

    /// <summary>Discarding deletes files, so a wrong folder must never get that far.</summary>
    [Fact]
    public void RefusesFoldersThatAreNotItsOwn()
    {
        string home = Path.Combine(Path.GetTempPath(), "crosscode-home");
        var storage = new Storage(home);
        string project = Path.Combine(Path.GetTempPath(), "my-project");
        string[] wrongFolders =
        [
            project,
            home,
            storage.WorktreesFolder,
            storage.WorktreesFolder + Path.DirectorySeparatorChar,
            storage.WorktreesFolder + "-old",
            Path.Combine(storage.WorktreesFolder + "-old", "a"),
            Path.Combine(storage.WorktreesFolder, "a", "..", "..", "..", "my-project"),
            Path.Combine(storage.WorktreesFolder, "..", "a")
        ];
        foreach (string folder in wrongFolders)
        {
            Assert.Throws<CrosscodeError>(() => new Worktree(new Workspace(folder, "b"), storage));
        }

        string[] wrongRecords =
        [
            Path.Combine(project, ".git"),
            storage.ChangeRecordsFolder,
            storage.ChangeRecordsFolder + "-old",
            Path.Combine(storage.ChangeRecordsFolder, "..", "..", "my-project", ".git"),
            Path.Combine(storage.WorktreesFolder, "a")
        ];
        foreach (string record in wrongRecords)
        {
            Assert.Throws<CrosscodeError>(() => new Worktree(new Workspace(project, "", record), storage));
        }

        Assert.NotNull(new Worktree(new Workspace(Path.Combine(storage.WorktreesFolder, "a"), "b"), storage));
        string goodRecord = Path.Combine(storage.ChangeRecordsFolder, "a");
        Assert.NotNull(new Worktree(new Workspace(project, "", goodRecord), storage));
    }

    [Fact]
    public void ComparesPathsLikeWindowsDoes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has paths like these.");
        Assert.True(PathTools.IsInside(@"c:\DATA\worktrees/a", @"C:\data\Worktrees\"));
        Assert.True(PathTools.IsInside(@"C:\a", @"C:\"));
        Assert.False(PathTools.IsInside(@"\\?\C:\data\worktrees\..\..\x", @"\\?\C:\data\worktrees"));
        Assert.False(PathTools.IsInside(@"D:\data\worktrees\a", @"C:\data\worktrees"));
    }

    [Fact]
    public void FollowsTheChoiceOfTheUser()
    {
        var withGit = new Project("a", "/a", Environments: []);
        Assert.True(MakeSession(withGit, WorkPlace.ProjectFolder).WorksInProjectFolder(withGit));
        Assert.False(MakeSession(withGit, WorkPlace.SeparateCopy).WorksInProjectFolder(withGit));
        Assert.False(MakeSession(withGit, workPlace: null).WorksInProjectFolder(withGit));

        // A separate copy needs git.
        var withoutGit = new Project("b", "/b", Environments: []) { UsesGit = false };
        Assert.True(MakeSession(withoutGit, WorkPlace.SeparateCopy).WorksInProjectFolder(withoutGit));

        // Once the agent has a folder, that is where it stays.
        ChatSession started = MakeSession(withGit, WorkPlace.ProjectFolder) with
        {
            Workspace = new Workspace("/copy", "crosscode/a")
        };
        Assert.False(started.WorksInProjectFolder(withGit));
    }

    [Fact]
    public void ReadsSessionsWithoutAWorkPlace()
    {
        var project = new Project("a", "/a", Environments: []);
        ChatSession session = MakeSession(project, workPlace: null);
        Assert.DoesNotContain("workPlace", SavedCopy.TextOf(session));
        ChatSession loaded = SavedCopy.Of(session);
        Assert.Null(loaded.WorkPlace);
        Assert.False(loaded.WorksInProjectFolder(project));
    }

    [Theory]
    [InlineData("my work/", "Fix login!", "mywork/fix-login-4f2a91")]
    [InlineData("", "Retry failed carrier calls, please!", "retry-failed-carrier-calls-4f2a91")]
    [InlineData("-x//é", "...", "x/session-4f2a91")]
    public void MakesBranchNamesThatGitAccepts(string prefix, string name, string expected)
    {
        Assert.Equal(expected, Workspace.MakeBranchName(prefix, name, "4f2a91"));
    }
}

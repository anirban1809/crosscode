using Xunit;

namespace Crosscode.Core.Tests;

public class ProjectTests
{
    /// <summary>A folder with one file and no git, plus a storage folder for Crosscode's own files.</summary>
    private sealed class PlainFolder : IDisposable
    {
        private readonly TestFolder testFolder = new();

        public string Parent => testFolder.Path;
        public string Project { get; }
        public Storage Storage { get; }

        public PlainFolder()
        {
            Project = Path.Combine(Parent, "plain");
            Storage = new Storage(Path.Combine(Parent, "home"));
            Directory.CreateDirectory(Project);
            Write("one\n", "notes.txt");
        }

        public void Write(string text, string name) => File.WriteAllText(Path.Combine(Project, name), text);
        public string Read(string name) => File.ReadAllText(Path.Combine(Project, name));
        public bool Exists(string name) => Path.Exists(Path.Combine(Project, name));
        public void Dispose() => testFolder.Dispose();
    }

    [Fact]
    public async Task StartsGitInAFolderWithFiles()
    {
        using var folder = new PlainFolder();
        folder.Write("SECRET=1\n", ".env");
        Assert.IsType<ProjectMakerFolderStatus.DoesNotUseGit>(await ProjectMaker.StatusOf(folder.Project));

        Project project = await ProjectMaker.OpenExisting(folder.Project, usesGit: true);
        Assert.True(project.UsesGit);
        Assert.Equal(".gitignore\nnotes.txt\n", await new Git(project.Folder).Run(["ls-files"]));
        Assert.IsType<ProjectMakerFolderStatus.UsesGit>(await ProjectMaker.StatusOf(folder.Project));
        // Sessions can make their own copy right away.
        Workspace workspace = await Workspace.Create("Try", project.Folder, folder.Storage);
        Assert.True(File.Exists(Path.Combine(workspace.Folder, "notes.txt")));
    }

    [Fact]
    public async Task WorksWithoutGit()
    {
        using var folder = new PlainFolder();
        Project project = await ProjectMaker.OpenExisting(folder.Project, usesGit: false);
        Assert.False(project.UsesGit);

        Workspace workspace = await Workspace.UseFolder(project, folder.Storage);
        Assert.Equal(folder.Project, workspace.Folder);
        var worktree = new Worktree(workspace, folder.Storage);
        Assert.Empty(await worktree.UncommittedDiff());

        folder.Write("two\n", "notes.txt");
        folder.Write("new\n", "extra.txt");
        ValueList<FileDiff> changes = await worktree.UncommittedDiff();
        Assert.Equal(["extra.txt", "notes.txt"], changes.Select(file => file.Path));
        await worktree.Reset("HEAD");
        Assert.Equal("one\n", folder.Read("notes.txt"));
        Assert.False(folder.Exists("extra.txt"));

        folder.Write("three\n", "notes.txt");
        await worktree.CommitAll("Keep");
        // Opening the folder again must not start a new record.
        await Workspace.UseFolder(project, folder.Storage);
        await worktree.Reset("HEAD");
        Assert.Equal("three\n", folder.Read("notes.txt"));

        // Nothing of git is left in the user's folder.
        Assert.False(folder.Exists(".git"));
        Assert.False(folder.Exists(".gitignore"));
    }

    [Fact]
    public async Task ResetsReadOnlyFiles()
    {
        using var folder = new PlainFolder();
        Project project = await ProjectMaker.OpenExisting(folder.Project, usesGit: false);
        Workspace workspace = await Workspace.UseFolder(project, folder.Storage);
        folder.Write("two\n", "notes.txt");
        folder.Write("new\n", "extra.txt");
        File.SetAttributes(Path.Combine(folder.Project, "notes.txt"), FileAttributes.ReadOnly);
        File.SetAttributes(Path.Combine(folder.Project, "extra.txt"), FileAttributes.ReadOnly);

        await new Worktree(workspace, folder.Storage).Reset("HEAD");
        Assert.Equal("one\n", folder.Read("notes.txt"));
        Assert.False(folder.Exists("extra.txt"));
    }

    [Fact]
    public async Task LeavesARepositoryWithoutCommitsAlone()
    {
        using var folder = new PlainFolder();
        await new Git(folder.Project).Run(["init", "--quiet"]);
        Assert.IsType<ProjectMakerFolderStatus.HasNoCommits>(await ProjectMaker.StatusOf(folder.Project));

        Project project = await ProjectMaker.OpenExisting(folder.Project, usesGit: false);
        Workspace workspace = await Workspace.UseFolder(project, folder.Storage);
        folder.Write("two\n", "notes.txt");
        var worktree = new Worktree(workspace, folder.Storage);
        ValueList<FileDiff> changes = await worktree.UncommittedDiff();
        Assert.Equal(["notes.txt"], changes.Select(file => file.Path));
        await worktree.Reset("HEAD");
        Assert.True(folder.Exists(Path.Combine(".git", "HEAD")));
    }

    [Fact]
    public async Task CreatesProjectsWithAndWithoutGit()
    {
        using var folder = new PlainFolder();
        Project withGit = await ProjectMaker.CreateNew("with", folder.Parent, usesGit: true);
        Assert.True(Directory.Exists(Path.Combine(withGit.Folder, ".git")));
        Project without = await ProjectMaker.CreateNew("without", folder.Parent, usesGit: false);
        Assert.Empty(Directory.GetFileSystemEntries(without.Folder));
        Assert.NotNull(ProjectMaker.ProblemWithName("with", folder.Parent));
        Assert.Null(ProjectMaker.ProblemWithName("other", folder.Parent));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("what?")]
    [InlineData("a:b")]
    [InlineData("a\tb")]
    [InlineData("shop.")]
    [InlineData("con")]
    [InlineData("NUL.txt")]
    [InlineData("COM1")]
    public void RefusesNamesThatWindowsDoesNotAllow(string name)
    {
        Assert.NotNull(ProjectMaker.ProblemWithName(name, Path.GetTempPath()));
    }

    [Theory]
    [InlineData("console")]
    [InlineData("company")]
    [InlineData("my shop 2.0")]
    [InlineData(" shop ")]
    public void AllowsOrdinaryNames(string name)
    {
        using var folder = new TestFolder();
        Assert.Null(ProjectMaker.ProblemWithName(name, folder.Path));
    }

    [Fact]
    public async Task RefusesFoldersThatAreTooBroad()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string> folders =
        [
            Path.GetPathRoot(home)!, Path.GetDirectoryName(home)!, home, home + Path.DirectorySeparatorChar,
            Path.Combine(home, "Documents"), Path.Combine(home, "Desktop", "..", "Downloads")
        ];
        if (OperatingSystem.IsWindows())
        {
            folders.AddRange([home.ToUpperInvariant(), Path.Combine(home, "AppData"), Path.Combine(home, "OneDrive")]);
        }
        foreach (string folder in folders)
        {
            await Assert.ThrowsAsync<CrosscodeError>(() => ProjectMaker.StatusOf(folder));
        }
    }

    [Fact]
    public async Task StepsKeepTheUsersOwnEditsWithoutGit()
    {
        using var folder = new PlainFolder();
        Project project = await ProjectMaker.OpenExisting(folder.Project, usesGit: false);
        Workspace workspace = await Workspace.UseFolder(project, folder.Storage);
        var agent = new ScriptedAgent(
            new ScriptedAgentReply(TestAnswers.TwoStepPlan),
            new ScriptedAgentReply(TestAnswers.ExplainedStep) { Files = new() { ["notes.txt"] = "TWO\n" } });
        var engine = new StepEngine(folder.Storage, _ => agent);
        var task = new CodingTask(
            "Change", "Change", workspace.Folder, BranchName: "", new AgentChoice(HarnessKind.ClaudeCode),
            CheckCommand: "")
        {
            RecordFolder = workspace.RecordFolder
        };
        (task, _) = await engine.Plan(task, _ => { });

        folder.Write("mine\n", "mine.txt");
        (task, _) = await engine.WriteStep(task, stepIndex: 0, onActivity: _ => { });
        Assert.Equal("mine\n", folder.Read("mine.txt"));
        task = await engine.AcceptStep(task, stepIndex: 0);
        Assert.Equal(1, task.CurrentStepIndex);
    }

    [Fact]
    public void ReadsProjectsThatDoNotSayWhetherTheyUseGit()
    {
        const string saved =
            """{"id":"6F9619FF-8B86-D011-B42D-00CF4FC964FF","name":"old","folder":"/old","environments":[]}""";
        Assert.True(SavedCopy.Read<Project>(saved).UsesGit);
    }

    [Fact]
    public void SavesAndLoadsTheLibrary()
    {
        using var folder = new TestFolder();
        var storage = new Storage(Path.Combine(folder.Path, "home"));
        Assert.Equal(new Library(), storage.Load());

        var environment = new WorkEnvironment("Default", "npm test")
        {
            Variables = [new WorkEnvironmentVariable("PORT", "80"), new WorkEnvironmentVariable("", "unused")]
        };
        var project = new Project("shop", folder.Path, [environment]) { UsesGit = false };
        var task = new CodingTask(
            "Change", "Change it", folder.Path, "crosscode/a", new AgentChoice(HarnessKind.Codex), "npm test")
        {
            Variables = environment.VariableValues,
            Steps = [new Step("One", "Do it") { Status = StepStatus.Review }]
        };
        var agent = new AgentChoice(HarnessKind.ClaudeCode, "opus", new EffortLevel("high"));
        var session = new ChatSession("Hello", project.Id, environment.Id, agent, SessionMode.Steps)
        {
            PermissionMode = PermissionMode.DontAsk,
            WorkPlace = WorkPlace.SeparateCopy,
            Workspace = new Workspace(folder.Path, "crosscode/a"),
            ContextUsage = new ContextUsage(10, 100),
            Items = [new ChatItem(new ChatItemContent.User("Hello"))],
            Plans = [task],
            FileRecords = ValueMap<Guid, FileRecord>.Empty.Setting(Guid.NewGuid(), new FileRecord("a"))
        };
        var library = new Library { Projects = [project], Groups = [new SessionGroup("Mine")], Sessions = [session] };
        storage.Save(library);
        storage.Save(library);
        Assert.Equal(library, storage.Load());
        Assert.Equal(["library.json"], Directory.GetFiles(storage.Folder).Select(Path.GetFileName));
        Assert.Equal(["PORT"], environment.VariableValues.Keys);
    }
}

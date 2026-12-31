using Xunit;

namespace Crosscode.Core.Tests;

public class StepEngineTests
{
    private const string AddedFileStep = """{"summary":"Added a file.","explanations":[]}""";

    private static string ReadText(string folder, string name) => File.ReadAllText(Path.Combine(folder, name));

    private static IEnumerable<string> PathsOf(ValueList<FileDiff> files) => files.Select(file => file.Path);

    [Fact]
    public async Task GoesFromRequestToAcceptedCommits()
    {
        using TestProject project = await TestProject.Make();
        var agent = new ScriptedAgent(
            new ScriptedAgentReply(TestAnswers.TwoStepPlan),
            new ScriptedAgentReply(TestAnswers.ExplainedStep) { Files = { ["notes.txt"] = "one\nTWO\nthree\n" } },
            new ScriptedAgentReply(AddedFileStep) { Files = { ["docs/new.txt"] = "hello\n" } });
        var engine = new StepEngine(project.Storage, _ => agent);

        CodingTask task = await project.MakeTask();
        Assert.StartsWith("crosscode/change-the-notes-", task.BranchName);
        (task, _) = await engine.Plan(task, _ => { });
        Assert.Equal("Change notes", task.Title);
        Assert.Equal(2, task.Steps.Count);
        Assert.False(agent.Turns[0].CanEditFiles);

        (task, _) = await engine.WriteStep(task, 0, _ => { });
        Assert.Equal(StepStatus.Review, task.Steps[0].Status);
        Assert.True(task.Steps[0].Check?.Passed);
        Assert.Equal("session-1", agent.Turns[1].SessionId);
        ValueList<FileDiff> files = await engine.Diff(task, 0);
        Assert.Equal(["notes.txt"], PathsOf(files));
        Assert.False(NoteMatcher.HasUnexplainedChange(task.Steps[0], files));

        task = await engine.AcceptStep(task, 0);
        Assert.Equal(1, task.CurrentStepIndex);

        (task, _) = await engine.WriteStep(task, 1, _ => { });
        files = await engine.Diff(task, 1);
        Assert.Equal(["docs/new.txt"], PathsOf(files));
        Assert.True(NoteMatcher.HasUnexplainedChange(task.Steps[1], files));
        task = await engine.AcceptStep(task, 1);
        Assert.True(task.IsFinished);

        // An accepted step still shows only its own change.
        files = await engine.Diff(task, 0);
        Assert.Equal(["notes.txt"], PathsOf(files));

        string log = await new Git(task.WorktreePath).Run(["log", "--format=%B"]);
        Assert.Contains($"Step-Id: {task.Steps[0].Id}", log);

        // The user's own folder has not changed.
        Assert.Equal("one\ntwo\nthree\n", File.ReadAllText(Path.Combine(project.ProjectPath, "notes.txt")));
        Assert.False(await new Git(project.ProjectPath).HasUncommittedChanges());
    }

    [Fact]
    public async Task DiscardAndRewindRestoreFiles()
    {
        using TestProject project = await TestProject.Make();
        var agent = new ScriptedAgent(
            new ScriptedAgentReply(TestAnswers.TwoStepPlan),
            new ScriptedAgentReply(TestAnswers.ExplainedStep)
            {
                Files = { ["notes.txt"] = "changed\n", ["extra.txt"] = "x\n" }
            },
            new ScriptedAgentReply(TestAnswers.ExplainedStep) { Files = { ["notes.txt"] = "one\nTWO\nthree\n" } });
        var engine = new StepEngine(project.Storage, _ => agent);
        CodingTask task = await project.MakeTask();
        (task, _) = await engine.Plan(task, _ => { });

        (task, _) = await engine.WriteStep(task, 0, _ => { });
        task = await engine.DiscardStep(task, 0);
        Assert.Equal("one\ntwo\nthree\n", ReadText(task.WorktreePath, "notes.txt"));
        Assert.False(File.Exists(Path.Combine(task.WorktreePath, "extra.txt")));
        Assert.Equal(StepStatus.Planned, task.Steps[0].Status);
        Assert.Null(task.SessionId);

        (task, _) = await engine.WriteStep(task, 0, _ => { });
        task = await engine.AcceptStep(task, 0);
        task = await engine.RewindToBefore(task, 0);
        Assert.Equal("one\ntwo\nthree\n", ReadText(task.WorktreePath, "notes.txt"));
        Assert.Equal(0, task.CurrentStepIndex);
    }

    [Fact]
    public async Task AsksAnotherAgentForItsOpinion()
    {
        using TestProject project = await TestProject.Make();
        const string review =
            """{"findings":[{"file":"notes.txt","line":2,"title":"Too loud","detail":"It shouts."}]}""";
        var agent = new ScriptedAgent(
            new ScriptedAgentReply(TestAnswers.TwoStepPlan),
            new ScriptedAgentReply(AddedFileStep) { Files = { ["notes.txt"] = "one\nTWO\nthree\n" } },
            new ScriptedAgentReply(review),
            new ScriptedAgentReply(TestAnswers.ExplainedStep));
        var engine = new StepEngine(project.Storage, _ => agent);
        CodingTask task = await project.MakeTask(TestCommands.Fail);
        (task, _) = await engine.Plan(task, _ => { });
        (task, _) = await engine.WriteStep(task, 0, _ => { });
        Assert.False(task.Steps[0].Check?.Passed);

        (task, _) = await engine.ReviewStep(task, 0, new AgentChoice(HarnessKind.Codex), _ => { });
        AgentTurn reviewTurn = agent.Turns[2];
        // The reviewer starts fresh, and the writer goes on with its own conversation.
        Assert.Null(reviewTurn.SessionId);
        Assert.Equal("session-1", task.SessionId);
        Assert.Contains("File: notes.txt\n  1 one\n- 2 two\n+ 2 TWO\n  3 three", reviewTurn.Prompt);
        Assert.Equal("Codex", task.Steps[0].ReviewedBy);
        Assert.Equal("Too loud", Assert.Single(task.Steps[0].ReviewNotes).Title);

        ValueList<FileDiff> files = await engine.Diff(task, 0);
        (task, _) = await engine.ExplainMissing(task, 0, [(files[0].Path, files[0].Hunks[0])], _ => { });
        Assert.Contains("- notes.txt, lines 1 to 3", agent.Turns[3].Prompt);
        HunkNotes notes = NoteMatcher.Match(task.Steps[0], files)[files[0].Hunks[0].Id];
        Assert.Single(notes.Explanations);
        Assert.Single(notes.ReviewNotes);
    }

    [Theory]
    [InlineData("Done!")]
    [InlineData("""{"summary":"x"}""")]
    [InlineData("""{"summary":"x","explanations":[{"file":"a.go","line":1}]}""")]
    public async Task RefusesAnAnswerInAnotherForm(string answer)
    {
        using TestProject project = await TestProject.Make();
        var agent = new ScriptedAgent(
            new ScriptedAgentReply(TestAnswers.TwoStepPlan), new ScriptedAgentReply(answer));
        var engine = new StepEngine(project.Storage, _ => agent);
        CodingTask task = await project.MakeTask();
        (task, _) = await engine.Plan(task, _ => { });
        await Assert.ThrowsAsync<CrosscodeError>(() => engine.WriteStep(task, 0, _ => { }));
    }

    [Fact]
    public async Task RefusesToResetTheUsersOwnProject()
    {
        using TestProject project = await TestProject.Make();
        var ownFolder = new Workspace(project.ProjectPath, "");
        Assert.Throws<CrosscodeError>(() => new Worktree(ownFolder, project.Storage));
        string wayBack = Path.Combine(project.Storage.WorktreesFolder, "..", "..", "project");
        Assert.Throws<CrosscodeError>(() => new Worktree(new Workspace(wayBack, ""), project.Storage));
    }

    [Fact]
    public async Task ReportsAFailedCheckWithItsOutput()
    {
        string command = TestCommands.PrintVariable("WORD", exitCode: 3);
        var variables = new Dictionary<string, string> { ["WORD"] = "broken" };
        CheckResult? check = await StepEngine.RunCommand(command, Path.GetTempPath(), variables);
        Assert.False(check?.Passed);
        Assert.Equal("broken" + Environment.NewLine, check?.Output);
        Assert.Equal(command, check?.Command);
    }

    [Fact]
    public async Task ShowsErrorsOfACheckInItsOutput()
    {
        var noVariables = new Dictionary<string, string>();
        CheckResult? check = await StepEngine.RunCommand(
            TestCommands.PrintWithError("first", "second"), Path.GetTempPath(), noVariables);
        Assert.True(check?.Passed);
        // cmd.exe prints a space after a text that goes to the errors.
        Assert.Equal(["first", "second", ""], check!.Output.Replace(" \r\n", "\n").Lines());
        Assert.Null(await StepEngine.RunCommand("", Path.GetTempPath(), noVariables));
    }

    [Fact]
    public async Task RunsAllLinesOfACheck()
    {
        CheckResult? check = await StepEngine.RunCommand(
            "echo one\n\necho two\n", Path.GetTempPath(), new Dictionary<string, string>());
        Assert.Equal(["one", "two", ""], check!.Output.Replace(" \r\n", "\n").Lines());
        Assert.Equal("npm ci & npm test", CommandShell.JoinLines("npm ci\r\n\r\n  npm test\n"));
    }

    /// <summary>These signs mean something to the shell that joins the output, but belong to the command.</summary>
    [Fact]
    public async Task RunsCommandsWithBracketsAndQuotes()
    {
        Dictionary<string, string> noVariables = [];
        CheckResult? result = await StepEngine.RunCommand(
            "echo \"one (1)\" && echo \"two & three\"", Path.GetTempPath(), noVariables);
        Assert.True(result?.Passed);
        Assert.Contains("one (1)", result!.Output);
        Assert.Contains("two & three", result.Output);

        if (OperatingSystem.IsWindows())
        {
            CheckResult? bracketResult = await StepEngine.RunCommand("echo (x) & echo wow!", Path.GetTempPath(), noVariables);
            Assert.Contains("(x)", bracketResult!.Output);
            Assert.Contains("wow!", bracketResult!.Output);
        }
    }

    [Fact]
    public async Task RunsACheckInItsFolder()
    {
        using TestProject project = await TestProject.Make();
        var noVariables = new Dictionary<string, string>();
        CheckResult? found = await StepEngine.RunCommand(
            TestCommands.HasFile("notes.txt"), project.ProjectPath, noVariables);
        CheckResult? missing = await StepEngine.RunCommand(
            TestCommands.HasFile("other.txt"), project.ProjectPath, noVariables);
        Assert.True(found?.Passed);
        Assert.False(missing?.Passed);
    }

    [Fact]
    public async Task RejectsAFolderThatIsNotAGitProject()
    {
        using TestProject project = await TestProject.Make();
        await Assert.ThrowsAsync<CrosscodeError>(
            () => Workspace.Create("x", Path.GetTempPath(), project.Storage));
    }

    [Theory]
    [InlineData("crosscode", "crosscode/fix-login-1")]
    [InlineData("", "fix-login-1")]
    [InlineData("my work//a..b/", "mywork/ab/fix-login-1")]
    [InlineData("--force", "force/fix-login-1")]
    [InlineData("~^:", "fix-login-1")]
    public void MakesSafeBranchNames(string prefix, string expected)
    {
        Assert.Equal(expected, Workspace.MakeBranchName(prefix, "Fix login!", "1"));
    }

    [Fact]
    public void AveragesUsageOfAgentsThatReportedIt()
    {
        var claude = new HarnessInfo(HarnessKind.ClaudeCode, new HarnessInfoStatus.Ready())
        {
            Limits = [new UsageLimit(300, 34), new UsageLimit(10_080, 21)]
        };
        var codex = new HarnessInfo(HarnessKind.Codex, new HarnessInfoStatus.Ready())
        {
            Limits = [new UsageLimit(300, 12)]
        };
        var antigravity = new HarnessInfo(HarnessKind.Antigravity, new HarnessInfoStatus.NotInstalled());
        Assert.Equal(23, HarnessInfo.OverallUsedPercent([claude, codex, antigravity]));
        Assert.Null(HarnessInfo.OverallUsedPercent([antigravity]));
    }

    [Fact]
    public async Task SavesAndLoadsEverything()
    {
        using TestProject test = await TestProject.Make();
        Assert.Equal(new Library(), test.Storage.Load());

        Project project = await ProjectMaker.OpenExisting(test.ProjectPath, usesGit: true);
        var group = new SessionGroup("This week");
        var toolUse = new ToolUse("1", ToolUseKind.Read, "Read a.go");
        var session = new ChatSession(
            "Hello", project.Id, project.Environments[0].Id, new AgentChoice(HarnessKind.Codex, "m"), SessionMode.Steps)
        {
            GroupId = group.Id,
            Items = [
                new ChatItem(new ChatItemContent.User("Hi")), new ChatItem(new ChatItemContent.Tools([toolUse]))
            ],
            Plans = [await test.MakeTask()]
        };
        var library = new Library { Projects = [project], Groups = [group], Sessions = [session] };
        test.Storage.Save(library);
        Library loaded = test.Storage.Load();
        Assert.Equal([project], loaded.Projects);
        Assert.Equal([group], loaded.Groups);
        Assert.Equal(session.Items, loaded.Sessions[0].Items);
        Assert.Equal(session.Plans, loaded.Sessions[0].Plans);
    }

    [Fact]
    public async Task MakesANewProjectThatIsReadyForWork()
    {
        using TestProject test = await TestProject.Make();
        Project project = await ProjectMaker.CreateNew("hello", test.Folder, usesGit: true);
        Assert.Equal("hello", project.Name);
        Assert.Single(project.Environments);
        await Workspace.Create("First", project.Folder, test.Storage);

        await Assert.ThrowsAsync<CrosscodeError>(() => ProjectMaker.CreateNew("hello", test.Folder, usesGit: true));
        await Assert.ThrowsAsync<CrosscodeError>(
            () => ProjectMaker.CreateNew("../outside", test.Folder, usesGit: true));
    }
}

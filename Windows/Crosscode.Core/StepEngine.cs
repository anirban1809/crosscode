using System.Diagnostics;

namespace Crosscode.Core;

/// <summary>
/// Carries out the work on a task: planning, writing, checking and accepting steps.
///
/// Every function takes a task and returns the updated task. It never changes
/// what is on screen or on disk by itself, which keeps it easy to test.
/// </summary>
public sealed class StepEngine(Storage storage, Func<HarnessKind, IAgent>? makeAgent = null)
{
    /// <summary>Longer output would make the saved task file very large.</summary>
    private const int MaxCheckOutputCharacters = 20_000;

    private readonly Func<HarnessKind, IAgent> makeAgent = makeAgent ?? AgentFactory.MakeAgent;

    // MARK: Planning

    public async Task<(CodingTask Task, ValueList<UsageLimit> Limits)> Plan(
        CodingTask task, Action<string> onActivity, IReadOnlyList<string>? imagePaths = null,
        TurnPermissions? permissions = null, CancellationToken cancellationToken = default)
    {
        var question = new Question(Prompts.Plan(task), Prompts.PlanSchema)
        {
            ImagePaths = imagePaths ?? [],
            Permissions = permissions ?? new TurnPermissions()
        };
        (PromptsPlanAnswer answer, AgentReply reply) =
            await Ask<PromptsPlanAnswer>(task, question, onActivity, cancellationToken);

        if (answer.Steps.IsEmpty)
        {
            throw new CrosscodeError(
                "The agent returned an empty plan. Try describing the change in more detail.");
        }
        CodingTask plannedTask = task with
        {
            Title = answer.Title.Length > 0 ? answer.Title : task.Title,
            Steps = answer.Steps.Select(step => new Step(step.Title, step.Goal)).ToValueList()
        };
        return (Remember(plannedTask, reply), reply.Limits);
    }

    // MARK: Writing

    public async Task<(CodingTask Task, ValueList<UsageLimit> Limits)> WriteStep(
        CodingTask task, int stepIndex, Action<string> onActivity, TurnPermissions? permissions = null,
        CancellationToken cancellationToken = default)
    {
        if (!task.Workspace.IsProjectFolder)
        {
            // Start clean, in case an earlier try stopped halfway. Not in the user's own
            // folder, because that would also delete what the user changed there.
            await new Worktree(task.Workspace, storage).Reset("HEAD", cancellationToken);
        }
        string prompt = Prompts.Write(task, stepIndex);
        return await EditStep(task, stepIndex, prompt, onActivity, [], permissions, cancellationToken);
    }

    public Task<(CodingTask Task, ValueList<UsageLimit> Limits)> ChangeStep(
        CodingTask task, int stepIndex, string instructions, Action<string> onActivity,
        IReadOnlyList<string>? imagePaths = null, TurnPermissions? permissions = null,
        CancellationToken cancellationToken = default)
    {
        string prompt = Prompts.Change(task, stepIndex, instructions);
        return EditStep(task, stepIndex, prompt, onActivity, imagePaths ?? [], permissions, cancellationToken);
    }

    private async Task<(CodingTask Task, ValueList<UsageLimit> Limits)> EditStep(
        CodingTask task, int stepIndex, string prompt, Action<string> onActivity, IReadOnlyList<string> imagePaths,
        TurnPermissions? permissions, CancellationToken cancellationToken)
    {
        var question = new Question(prompt, Prompts.StepSchema)
        {
            CanEditFiles = true,
            ImagePaths = imagePaths,
            Permissions = permissions ?? new TurnPermissions()
        };
        (PromptsStepAnswer answer, AgentReply reply) =
            await Ask<PromptsStepAnswer>(task, question, onActivity, cancellationToken);

        if (task.CheckCommand.Length > 0)
        {
            onActivity($"Running {task.CheckCommand}");
        }
        CheckResult? check = await RunCommand(
            task.CheckCommand, task.WorktreePath, task.Variables, cancellationToken);
        CodingTask changedTask = UpdateStep(task, stepIndex, step => step with
        {
            Summary = answer.Summary,
            Explanations = answer.Explanations,
            // Notes about the old version may no longer be true.
            ReviewNotes = [],
            ReviewedBy = null,
            Problem = null,
            Status = StepStatus.Review,
            Check = check
        });
        return (Remember(changedTask, reply), reply.Limits);
    }

    /// <summary>
    /// Runs a command the user wrote, such as `go test ./...`.
    /// Returns null when there is no command.
    /// </summary>
    public static async Task<CheckResult?> RunCommand(
        string command, string folder, IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken = default)
    {
        if (command.Length == 0)
        {
            return null;
        }
        var stopwatch = Stopwatch.StartNew();
        CommandRequest request = CommandShell.RequestWithErrorsInOutput(command, folder, variables);
        CommandResult result = await CommandRunner.Run(request, cancellationToken: cancellationToken);
        return new CheckResult(
            command, result.ExitCode == 0, result.Output.Last(MaxCheckOutputCharacters),
            stopwatch.Elapsed.TotalSeconds);
    }

    // MARK: Explaining and reviewing

    /// <summary>Asks the agent about the hunks it did not explain.</summary>
    public async Task<(CodingTask Task, ValueList<UsageLimit> Limits)> ExplainMissing(
        CodingTask task, int stepIndex, IReadOnlyList<(string File, Hunk Hunk)> hunks, Action<string> onActivity,
        CancellationToken cancellationToken = default)
    {
        List<string> places = [];
        foreach ((string file, Hunk hunk) in hunks)
        {
            int lastLine = hunk.NewStart + Math.Max(hunk.NewCount, 1) - 1;
            places.Add($"- {file}, lines {hunk.NewStart} to {lastLine}");
        }
        var question = new Question(Prompts.Explain(task, stepIndex, places), Prompts.StepSchema);
        (PromptsStepAnswer answer, AgentReply reply) =
            await Ask<PromptsStepAnswer>(task, question, onActivity, cancellationToken);

        CodingTask explainedTask = UpdateStep(task, stepIndex, step => step with
        {
            Explanations = step.Explanations.AddingAll(answer.Explanations)
        });
        return (Remember(explainedTask, reply), reply.Limits);
    }

    /// <summary>Asks a different agent to look for mistakes in a step.</summary>
    public async Task<(CodingTask Task, ValueList<UsageLimit> Limits)> ReviewStep(
        CodingTask task, int stepIndex, AgentChoice reviewer, Action<string> onActivity,
        CancellationToken cancellationToken = default)
    {
        ValueList<FileDiff> files = await new Worktree(task.Workspace, storage).UncommittedDiff(cancellationToken);
        var question = new Question(Prompts.Review(task, stepIndex, PlainTextOf(files)), Prompts.ReviewSchema);

        // The reviewer starts fresh, so the writer's reasoning does not sway it.
        CodingTask reviewTask = task with { Agent = reviewer, SessionId = null };
        (PromptsReviewAnswer answer, AgentReply reply) =
            await Ask<PromptsReviewAnswer>(reviewTask, question, onActivity, cancellationToken);

        string reviewerName = reviewer.Harness.Name();
        ValueList<ReviewNote> notes = answer.Findings
            .Select(finding => new ReviewNote(finding.File, finding.Line, finding.Title, finding.Detail, reviewerName))
            .ToValueList();
        CodingTask reviewedTask = UpdateStep(task, stepIndex, step => step with
        {
            ReviewNotes = notes,
            ReviewedBy = reviewerName
        });
        return (reviewedTask, reply.Limits);
    }

    private static string PlainTextOf(ValueList<FileDiff> files)
    {
        List<string> lines = [];
        foreach (FileDiff file in files)
        {
            lines.Add($"File: {file.Path}");
            foreach (Hunk hunk in file.Hunks)
            {
                foreach (DiffLine line in hunk.Lines)
                {
                    lines.Add($"{MarkFor(line.Kind)} {line.Number} {line.Text}");
                }
                lines.Add("");
            }
        }
        return string.Join("\n", lines);
    }

    private static string MarkFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "-",
        _ => " "
    };

    // MARK: Accepting and rewinding

    /// <summary>Saves the step as a commit on the task's own branch.</summary>
    public async Task<CodingTask> AcceptStep(
        CodingTask task, int stepIndex, CancellationToken cancellationToken = default)
    {
        var worktree = new Worktree(task.Workspace, storage);
        Step step = task.Steps[stepIndex];
        string message = $"{step.Title}\n\n{step.Summary}\n\nStep-Id: {step.Id}";

        string beforeCommit = await worktree.Git.HeadCommit(cancellationToken);
        string afterCommit = await worktree.CommitAll(message, cancellationToken);
        return UpdateStep(task, stepIndex, step => step with
        {
            BeforeCommit = beforeCommit,
            AfterCommit = afterCommit,
            Status = StepStatus.Accepted
        });
    }

    /// <summary>Throws away the changes in a step that is not accepted yet.</summary>
    public async Task<CodingTask> DiscardStep(
        CodingTask task, int stepIndex, CancellationToken cancellationToken = default)
    {
        await new Worktree(task.Workspace, storage).Reset("HEAD", cancellationToken);
        CodingTask changedTask = UpdateStep(task, stepIndex, step => step.ResetToPlanned());
        // The agent remembers writing this step, which would confuse it. Start a new conversation.
        return changedTask with { SessionId = null, ContextUsage = null };
    }

    /// <summary>
    /// Goes back to before an accepted step. Later steps are undone too,
    /// because they were built on top of it.
    /// </summary>
    public async Task<CodingTask> RewindToBefore(
        CodingTask task, int stepIndex, CancellationToken cancellationToken = default)
    {
        string commit = task.Steps[stepIndex].BeforeCommit
            ?? throw new CrosscodeError("This step has no saved starting point, so it can't be undone.");
        await new Worktree(task.Workspace, storage).Reset(commit, cancellationToken);

        ValueList<Step> steps = task.Steps;
        for (int i = stepIndex; i < steps.Count; i++)
        {
            steps = steps.Updating(i, step => step.ResetToPlanned());
        }
        return task with { Steps = steps, SessionId = null, ContextUsage = null };
    }

    /// <summary>The changes to show for a step.</summary>
    public async Task<ValueList<FileDiff>> Diff(
        CodingTask task, int stepIndex, CancellationToken cancellationToken = default)
    {
        Step step = task.Steps[stepIndex];
        var worktree = new Worktree(task.Workspace, storage);
        if (step.BeforeCommit is { } before && step.AfterCommit is { } after)
        {
            return await worktree.Diff(before, after, cancellationToken);
        }
        if (stepIndex == task.CurrentStepIndex)
        {
            return await worktree.UncommittedDiff(cancellationToken);
        }
        return [];
    }

    private static CodingTask UpdateStep(CodingTask task, int stepIndex, Func<Step, Step> change)
    {
        return task with { Steps = task.Steps.Updating(stepIndex, change) };
    }

    // MARK: Talking to agents

    /// <summary>What to ask an agent, and the form of the answer.</summary>
    private sealed record Question(string Prompt, string Schema)
    {
        public bool CanEditFiles { get; init; }
        public IReadOnlyList<string> ImagePaths { get; init; } = [];
        public TurnPermissions Permissions { get; init; } = new();
    }

    /// <summary>Keeps what is needed to go on with the same conversation.</summary>
    private static CodingTask Remember(CodingTask task, AgentReply reply)
    {
        return task with { SessionId = reply.SessionId, ContextUsage = reply.ContextUsage };
    }

    private async Task<(TAnswer Answer, AgentReply Reply)> Ask<TAnswer>(
        CodingTask task, Question question, Action<string> onActivity, CancellationToken cancellationToken)
    {
        IAgent agent = makeAgent(task.Agent.Harness);
        var turn = new AgentTurn(
            question.Prompt, question.Schema, question.CanEditFiles, task.WorktreePath, task.Agent.ModelId,
            task.SessionId)
        {
            Effort = task.Agent.Effort,
            ExtraEnvironment = task.Variables,
            ImagePaths = question.ImagePaths.ToValueList(),
            Permissions = question.Permissions
        };
        AgentReply reply = await agent.Run(turn, onActivity, cancellationToken);
        return (AgentAnswer.Read<TAnswer>(reply, task.Agent.Harness), reply);
    }
}

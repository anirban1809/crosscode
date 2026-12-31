namespace Crosscode;

/// <summary>Plans a change and writes it one step at a time, in "Step by step".</summary>
public sealed partial class AppModel
{
    /// <summary>Has the agent write or change a step. It runs away from the window's thread.</summary>
    private delegate Task<(CodingTask Task, ValueList<UsageLimit> Limits)> StepWork(
        CodingTask plan, TurnPermissions permissions, Action<string> onActivity);

    // MARK: Step by step

    /// <summary>
    /// While a step waits for review, a message asks for a change to that step.
    /// Otherwise it asks for a new plan.
    /// </summary>
    private async Task AnswerInSteps(
        string message, ValueList<string> imagePaths, Guid sessionId, Workspace workspace,
        CancellationToken cancellationToken)
    {
        if (Session(sessionId) is not { } session)
        {
            return;
        }
        if (session.ActivePlan is { CurrentStepIndex: { } stepIndex } activePlan
            && activePlan.Steps[stepIndex].Status == StepStatus.Review)
        {
            await WorkOnStep(
                sessionId, stepIndex,
                (plan, permissions, onActivity) => engine.ChangeStep(
                    plan, stepIndex, message, onActivity, imagePaths, permissions, cancellationToken),
                cancellationToken);
            return;
        }

        var request = new CodingTask(
            session.Title, message, workspace.Folder, workspace.BranchName, session.Agent,
            EnvironmentFor(session)?.CheckCommand ?? "")
        {
            RecordFolder = workspace.RecordFolder,
            Variables = VariablesFor(session),
            SessionId = session.AgentSessionId
        };
        Activity[sessionId] = "Planning the steps";
        TurnPermissions planPermissions = PermissionsFor(session);
        (CodingTask newPlan, ValueList<UsageLimit> limits) = await Task.Run(
            () => engine.Plan(
                request, ActivityHandlerFor(sessionId), imagePaths, planPermissions, cancellationToken),
            CancellationToken.None);
        RecordUsage(limits, session.Agent.Harness);
        UpdateSession(sessionId, current => current with
        {
            Plans = current.Plans.Adding(newPlan),
            AgentSessionId = newPlan.SessionId,
            ContextUsage = newPlan.ContextUsage
        });
        Append(new ChatItemContent.Plan(newPlan.Id), sessionId);
    }

    public void WriteCurrentStep(Guid sessionId)
    {
        if (Session(sessionId)?.ActivePlan?.CurrentStepIndex is not { } stepIndex || IsFolderTaken(sessionId))
        {
            return;
        }
        Run(sessionId, "Starting", async cancellationToken =>
        {
            if (Session(sessionId)?.Workspace is { } workspace)
            {
                await RecordFilesBeforeChange(sessionId, workspace, cancellationToken);
            }
            await WriteStep(sessionId, stepIndex, cancellationToken);
        });
    }

    private Task WriteStep(Guid sessionId, int stepIndex, CancellationToken cancellationToken)
    {
        return WorkOnStep(
            sessionId, stepIndex,
            (plan, permissions, onActivity) => engine.WriteStep(
                plan, stepIndex, onActivity, permissions, cancellationToken),
            cancellationToken);
    }

    /// <summary>Has the agent write or change a step, then shows the result in the chat.</summary>
    private async Task WorkOnStep(
        Guid sessionId, int stepIndex, StepWork work, CancellationToken cancellationToken)
    {
        if (Session(sessionId) is not { } session || CurrentPlan(sessionId) is not { } plan)
        {
            return;
        }
        StepStatus statusBefore = plan.Steps[stepIndex].Status;
        SetStepStatus(StepStatus.Writing, stepIndex, sessionId);

        CodingTask newPlan;
        try
        {
            TurnPermissions permissions = PermissionsFor(session);
            Action<string> onActivity = ActivityHandlerFor(sessionId);
            (newPlan, ValueList<UsageLimit> limits) = await Task.Run(
                () => work(plan, permissions, onActivity), CancellationToken.None);
            RecordUsage(limits, plan.Agent.Harness);
        }
        catch
        {
            // After a failed change, the earlier version is still there to review.
            bool isRewrite = statusBefore == StepStatus.Review;
            SetStepStatus(isRewrite ? StepStatus.Review : StepStatus.Failed, stepIndex, sessionId);
            throw;
        }

        ReplacePlan(sessionId, newPlan);
        Step step = newPlan.Steps[stepIndex];
        ValueList<FileDiff> changedFiles = await Task.Run(
            () => engine.Diff(newPlan, stepIndex, cancellationToken), CancellationToken.None);
        Append(
            new ChatItemContent.Agent($"**Step {stepIndex + 1}: {step.Title}.** {step.Summary}"), sessionId);
        Append(ListChanges(changedFiles), sessionId);
        if (step.Check is not null)
        {
            Append(new ChatItemContent.Check(step.Check), sessionId);
        }
        ShowChangedFiles(changedFiles, sessionId);
    }

    /// <summary>Saves the step as a commit, then has the agent write the next one.</summary>
    public void AcceptStep(Guid sessionId)
    {
        if (Session(sessionId)?.ActivePlan?.CurrentStepIndex is not { } stepIndex)
        {
            return;
        }
        Run(sessionId, "Saving the step", async cancellationToken =>
        {
            if (CurrentPlan(sessionId) is not { } plan)
            {
                return;
            }
            CodingTask newPlan = await Task.Run(
                () => engine.AcceptStep(plan, stepIndex, cancellationToken), CancellationToken.None);
            ReplacePlan(sessionId, newPlan);
            UpdateSession(sessionId, session => session with { HasChanges = false });
            bool isInProjectFolder = plan.Workspace.IsProjectFolder;
            string result = isInProjectFolder ? "accepted" : "accepted and committed";
            Append(new ChatItemContent.Notice($"Step {stepIndex + 1} {result}."), sessionId);
            if (SelectedSession?.Id == sessionId)
            {
                Files = [];
            }
            if (newPlan.CurrentStepIndex is not { } nextIndex)
            {
                string place = isInProjectFolder ? "in your project folder" : $"on branch {newPlan.BranchName}";
                Append(new ChatItemContent.Notice($"All steps are done, {place}."), sessionId);
                return;
            }
            await WriteStep(sessionId, nextIndex, cancellationToken);
        });
    }

    /// <summary>Asks about the changes in this step that have no explanation.</summary>
    public void AskWhy(Guid sessionId)
    {
        if (Session(sessionId)?.ActivePlan is not { CurrentStepIndex: { } stepIndex } shownPlan)
        {
            return;
        }
        ValueMap<string, HunkNotes> notes = NoteMatcher.Match(shownPlan.Steps[stepIndex], Files);
        List<(string File, Hunk Hunk)> unexplained = [];
        foreach (FileDiff file in Files)
        {
            foreach (Hunk hunk in file.Hunks)
            {
                if (notes.GetValueOrDefault(hunk.Id) is { Explanations.IsEmpty: true })
                {
                    unexplained.Add((file.Path, hunk));
                }
            }
        }
        Run(sessionId, "Asking for the reason", async cancellationToken =>
        {
            if (CurrentPlan(sessionId) is not { } plan)
            {
                return;
            }
            (CodingTask newPlan, ValueList<UsageLimit> limits) = await Task.Run(
                () => engine.ExplainMissing(
                    plan, stepIndex, unexplained, ActivityHandlerFor(sessionId), cancellationToken),
                CancellationToken.None);
            RecordUsage(limits, plan.Agent.Harness);
            ReplacePlan(sessionId, newPlan);
        });
    }

    public void AskForSecondOpinion(Guid sessionId)
    {
        if (Session(sessionId) is not { } session || session.ActivePlan?.CurrentStepIndex is not { } stepIndex
            || ReviewerFor(session) is not { } reviewer)
        {
            return;
        }
        string reviewerName = reviewer.Kind.Name();
        var choice = new AgentChoice(reviewer.Kind, reviewer.DefaultModel?.Id);
        Run(sessionId, $"{reviewerName} is checking the step", async cancellationToken =>
        {
            if (CurrentPlan(sessionId) is not { } plan)
            {
                return;
            }
            (CodingTask newPlan, ValueList<UsageLimit> limits) = await Task.Run(
                () => engine.ReviewStep(plan, stepIndex, choice, ActivityHandlerFor(sessionId), cancellationToken),
                CancellationToken.None);
            RecordUsage(limits, reviewer.Kind);
            ReplacePlan(sessionId, newPlan);
            int problemCount = newPlan.Steps[stepIndex].ReviewNotes.Count;
            string notice = problemCount == 0
                ? $"{reviewerName} checked this step and found no problems."
                : $"{reviewerName} left {problemCount} notes next to the changes.";
            Append(new ChatItemContent.Notice(notice), sessionId);
        });
    }

    /// <summary>The plan in use, with the session's latest agent and conversation.</summary>
    private CodingTask? CurrentPlan(Guid sessionId)
    {
        if (Session(sessionId) is not { ActivePlan: { } plan } session)
        {
            return null;
        }
        return plan with { Agent = session.Agent, SessionId = session.AgentSessionId };
    }

    private void SetStepStatus(StepStatus status, int stepIndex, Guid sessionId)
    {
        UpdatePlan(sessionId, plan => plan with
        {
            Steps = plan.Steps.Updating(stepIndex, step => step with { Status = status })
        });
    }

    /// <summary>Changes the plan in use, which is always the last one.</summary>
    private void UpdatePlan(Guid sessionId, Func<CodingTask, CodingTask> change)
    {
        UpdateSession(sessionId, session =>
        {
            if (session.Plans.IsEmpty)
            {
                return session;
            }
            return session with { Plans = session.Plans.Updating(session.Plans.Count - 1, change) };
        });
    }

    private void ReplacePlan(Guid sessionId, CodingTask newPlan)
    {
        UpdatePlan(sessionId, _ => newPlan);
        UpdateSession(sessionId, session => session with
        {
            AgentSessionId = newPlan.SessionId,
            ContextUsage = newPlan.ContextUsage
        });
    }
}

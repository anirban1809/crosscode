using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>A plan in "Step by step": one change, split into steps.</summary>
/// <param name="WorktreePath">The folder where the agent works.</param>
public sealed record CodingTask(
    string Title, string Request, string WorktreePath, string BranchName, AgentChoice Agent, string CheckCommand)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Set when the agent works in the project folder. See Workspace.</summary>
    public string? RecordFolder { get; init; }

    /// <summary>Lets the agent remember earlier steps. Null until the first reply.</summary>
    public string? SessionId { get; init; }

    /// <summary>How full the agent's context was after its last answer.</summary>
    public ContextUsage? ContextUsage { get; init; }

    /// <summary>Settings for the agent and the check, from the session's environment.</summary>
    public ValueMap<string, string> Variables { get; init; } = ValueMap<string, string>.Empty;

    public ValueList<Step> Steps { get; init; } = [];

    public Workspace Workspace => new(WorktreePath, BranchName, RecordFolder);

    /// <summary>The first step that is not accepted yet, or null when all steps are done.</summary>
    public int? CurrentStepIndex => Steps.IndexWhere(step => step.Status != StepStatus.Accepted);

    public bool IsFinished => !Steps.IsEmpty && CurrentStepIndex is null;
}

public enum StepStatus
{
    Planned,
    Writing,
    Review,
    Accepted,
    Failed
}

public sealed record Step(string Title, string Goal)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public StepStatus Status { get; init; } = StepStatus.Planned;
    public string Summary { get; init; } = "";
    public ValueList<Explanation> Explanations { get; init; } = [];
    public ValueList<ReviewNote> ReviewNotes { get; init; } = [];

    /// <summary>The agent that gave a second opinion, even when it found nothing.</summary>
    public string? ReviewedBy { get; init; }

    public CheckResult? Check { get; init; }

    /// <summary>The commits just before and after this step. Both are set once it is accepted.</summary>
    public string? BeforeCommit { get; init; }
    public string? AfterCommit { get; init; }

    public string? Problem { get; init; }

    /// <summary>Clears everything the agent produced, so the step can be written again.</summary>
    public Step ResetToPlanned() => new(Title, Goal) { Id = Id };
}

/// <summary>
/// The agent's reason for one change. It comes straight from the agent's answer,
/// so an answer with a missing part is an error.
/// </summary>
public sealed record Explanation(
    [property: JsonRequired] string File,
    [property: JsonRequired] int Line,
    [property: JsonRequired] string Title,
    [property: JsonRequired] string Why,
    [property: JsonRequired] string NotChosen);

/// <summary>A problem that a second agent found in a step.</summary>
public sealed record ReviewNote(string File, int Line, string Title, string Detail, string Reviewer);

public sealed record CheckResult(string Command, bool Passed, string Output, double Seconds);

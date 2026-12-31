namespace Crosscode;

/// <summary>Text that is selected in a conversation right now.</summary>
/// <param name="ItemId">The message that the text is in.</param>
/// <param name="Ranges">Where the text is in the message, as it is shown.</param>
public sealed record SelectedText(Guid ItemId, ValueList<TextSpan> Ranges, QuotedText Quote);

/// <summary>Selected text that a new session will be about.</summary>
/// <param name="ParentId">The main session, which the new one will stand below.</param>
public sealed record Handoff(Guid ParentId, QuotedText Quote);

/// <summary>What the user chose for the next new session. Null means that the Settings page decides.</summary>
public sealed record NewSessionChoices
{
    public string Message { get; init; } = "";
    public ValueList<DraftImage> Images { get; init; } = [];
    public Guid? ProjectId { get; init; }
    public Guid? EnvironmentId { get; init; }
    public AgentChoice? Agent { get; init; }
    public PermissionMode? PermissionMode { get; init; }
    public WorkPlace? WorkPlace { get; init; }

    /// <summary>
    /// The branch to start from, for each project. A project that is not in here
    /// starts from the branch that its folder has open.
    /// </summary>
    public ValueMap<Guid, string> StartBranches { get; init; } = ValueMap<Guid, string>.Empty;

    public Guid? GroupId { get; init; }

    /// <summary>Null for a session that does not come from another one.</summary>
    public Handoff? Handoff { get; init; }
}

/// <summary>How far the installation of a program is.</summary>
public abstract record InstallationPhase
{
    public sealed record Asking : InstallationPhase;
    /// <summary>The install command cannot work without this program.</summary>
    public sealed record NeedsProgram(NeededProgram Program) : InstallationPhase;
    /// <param name="Line">What the installer said last.</param>
    public sealed record Running(string Line) : InstallationPhase;
    public sealed record Finished : InstallationPhase;
    public sealed record Failed(string Reason) : InstallationPhase;
}

/// <summary>The program that the user is asked about, or that is being installed.</summary>
public sealed record Installation(InstallRecipe Recipe)
{
    public InstallationPhase Phase { get; init; } = new InstallationPhase.Asking();
    /// <summary>The language server that the user may want after this. Null when there is none, or when it is here already.</summary>
    public LanguageServerKind? NextServer { get; init; }
    public string Id => Recipe.Target.Name;
}

namespace Crosscode;

/// <summary>The commands in the message box, and the skills of the agents.</summary>
public sealed partial class AppModel
{
    /// <summary>The skills of all agents that Crosscode found last. They are for work in skillsFolder.</summary>
    private ValueList<Skill> Skills { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>Null when the skills have to be looked for again.</summary>
    private string? skillsFolder;

    // MARK: Commands in the message box

    public void RunCommand(SlashCommand command)
    {
        switch (command)
        {
            case SlashCommand.Skills:
                OpenSkills();
                break;
            case SlashCommand.Plugins:
                OpenPlugins();
                break;
        }
    }

    public void OpenSkills()
    {
        // On the Skills page, no session is selected any more.
        ChatSession? session = SelectedSession;
        string folder = FolderForSkills(session);
        Project? project = session is null ? NewSessionProject : Project(session.ProjectId);
        Guid? environmentId = session is null ? NewSession.EnvironmentId : session.EnvironmentId;
        WorkEnvironment? environment = project?.Environments.FirstOrDefault(entry => entry.Id == environmentId);
        pageBeforeSkills = Page;
        Page = new AppPage.Skills();
        // The user can change skills on that page, so the ones that were found before may be wrong.
        skillsFolder = null;
        if (UsesSampleData)
        {
            SkillBrowser.ShowSamples(SampleSkills, InstalledAgents);
            return;
        }
        var surroundings = new SkillBrowserSurroundings
        {
            Folder = folder,
            HasProject = project is not null,
            Variables = environment?.VariableValues ?? ValueMap<string, string>.Empty
        };
        WindowThread.Start(() => SkillBrowser.Load(InstalledAgents, surroundings));
    }

    /// <summary>Goes back to the page where the skills were opened.</summary>
    public void CloseSkills() => Page = pageBeforeSkills;

    /// <summary>
    /// The agent that writes skills: the user's choice on that page, or the one from the Settings page.
    /// </summary>
    public AgentChoice? SkillWritingAgent => SkillBrowser.WritingAgent ?? DefaultAgent;

    public void WriteSkill(bool canChangeName)
    {
        if (SkillWritingAgent is { } agent)
        {
            SkillBrowser.StartWriting(agent, canChangeName, limits => RecordUsage(limits, agent.Harness));
        }
    }

    /// <summary>Goes back to the message box, and starts a message there that uses the skill.</summary>
    public void StartMessage(Skill skill)
    {
        CloseSkills();
        // The user may have started typing before.
        if (SelectedSession is { } session)
        {
            Drafts[session.Id] = $"{skill.TypedText} {Drafts[session.Id]}";
            return;
        }
        Page = new AppPage.NewSession();
        NewSession = NewSession with { Message = $"{skill.TypedText} {NewSession.Message}" };
    }

    /// <summary>Saves the file that is on screen.</summary>
    public void SaveOpenFile()
    {
        if (Page is AppPage.Skills)
        {
            SkillBrowser.Save();
        }
        else
        {
            Code.Save();
        }
    }

    // MARK: Finding skills

    /// <summary>The agents that have skills of their own. OpenRouter uses those of Claude Code.</summary>
    public ValueList<HarnessKind> InstalledAgents
    {
        get
        {
            List<HarnessKind> kinds = [];
            foreach (HarnessInfo harness in Harnesses)
            {
                bool hasOwnSkills = harness.Kind.ProgramOwner() == harness.Kind;
                if (hasOwnSkills && harness.Status is not HarnessInfoStatus.NotInstalled)
                {
                    kinds.Add(harness.Kind);
                }
            }
            return kinds.ToValueList();
        }
    }

    /// <summary>The skills that this agent can use, also those of other agents. Empty until they are found.</summary>
    public ValueList<Skill> UsableSkillsFor(HarnessKind harness)
    {
        return SkillUse.SkillsFor(harness.ProgramOwner(), Skills);
    }

    /// <summary>Asks all agents again, because the user can add skills outside Crosscode.</summary>
    public Task ReloadSkills(CancellationToken cancellationToken = default)
    {
        return LoadSkills(FolderForSkills(SelectedSession), cancellationToken);
    }

    private async Task LoadSkills(string folder, CancellationToken cancellationToken)
    {
        if (UsesSampleData)
        {
            Skills = SampleSkills;
            return;
        }
        IEnumerable<Task<ValueList<Skill>>> searches =
            InstalledAgents.Select(kind => FindSkills(kind, folder, cancellationToken));
        // The results are in the order of the agents, so the same skill wins every time.
        ValueList<Skill>[] foundSkills = await Task.WhenAll(searches);
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        Skills = foundSkills.SelectMany(skills => skills).ToValueList();
        skillsFolder = folder;
    }

    /// <summary>
    /// One agent with a problem must not hide the skills of the others, so this gives an empty list then.
    /// The "/skills" command shows the problem.
    /// </summary>
    private static async Task<ValueList<Skill>> FindSkills(
        HarnessKind kind, string folder, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => SkillFinder.Find(kind, folder, cancellationToken), CancellationToken.None);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException
            or OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>Where the agent works or would work. The project there can have skills of its own.</summary>
    private string FolderForSkills(ChatSession? session)
    {
        if (session?.Workspace is { } workspace && Directory.Exists(workspace.Folder))
        {
            return workspace.Folder;
        }
        Project? project = session is null ? NewSessionProject : Project(session.ProjectId);
        // Without a project, there are still the user's own skills.
        return project?.Folder ?? Path.GetTempPath();
    }

    /// <summary>Makes a message such as "/grill-me about this" work with every agent.</summary>
    private async Task<string> AddSkill(string message, Guid sessionId, CancellationToken cancellationToken)
    {
        if (!SkillUse.MayUseSkill(message) || Session(sessionId) is not { } session)
        {
            return message;
        }
        string folder = FolderForSkills(session);
        if (skillsFolder != folder)
        {
            await LoadSkills(folder, cancellationToken);
        }
        return SkillUse.Prepare(message, session.Agent.Harness.ProgramOwner(), Skills);
    }
}

namespace Crosscode;

public enum SessionStatus
{
    Working,
    NeedsReview,
    Stopped,
    Quiet
}

public static class SessionStatuses
{
    public static readonly SessionStatus[] All = Enum.GetValues<SessionStatus>();

    public static SessionStatus Of(ChatSession session, bool isWorking)
    {
        if (isWorking)
        {
            return SessionStatus.Working;
        }
        if (session.Items.LatestMessage()?.IsProblem == true)
        {
            return SessionStatus.Stopped;
        }
        // A plan that waits for its next step also needs the user.
        bool hasOpenPlan = session.Mode == SessionMode.Steps && session.ActivePlan is not null;
        return session.HasChanges || hasOpenPlan ? SessionStatus.NeedsReview : SessionStatus.Quiet;
    }

    public static string Label(this SessionStatus status) => status switch
    {
        SessionStatus.Working => "Working",
        SessionStatus.NeedsReview => "Needs your review",
        SessionStatus.Stopped => "Stopped with a problem",
        _ => "Done"
    };

    /// <summary>
    /// Says what is going on in this session, in a few words.
    /// The activity is what the agent is doing right now, or null when it is not working.
    /// </summary>
    public static string Summary(this ChatSession session, string? activity)
    {
        if (activity is not null)
        {
            return activity;
        }
        ChatItem? lastItem = session.Items.LatestMessage();
        if (lastItem?.IsProblem == true)
        {
            return "Stopped with a problem";
        }
        if (session.Mode == SessionMode.Steps && session.ActivePlan is { } plan && plan.CurrentStepIndex is { } stepIndex)
        {
            string step = $"Step {stepIndex + 1} of {plan.Steps.Count}";
            switch (plan.Steps[stepIndex].Status)
            {
                case StepStatus.Review:
                    return $"{step} is waiting for you";
                case StepStatus.Failed:
                    return $"{step} did not finish";
                default:
                    return stepIndex == 0 ? "The plan is ready" : $"{step} is next";
            }
        }
        if (session.HasChanges)
        {
            return "Changes to review";
        }
        return lastItem?.Content switch
        {
            // The other states have no full stop, so leave it out here too.
            ChatItemContent.Notice notice => notice.Text.EndsWith('.') ? notice.Text[..^1] : notice.Text,
            ChatItemContent.Agent => "Answered",
            null => "Not started",
            _ => "Done"
        };
    }
}

/// <summary>What a section in the sidebar stands for. Each kind has its own menu.</summary>
public abstract record SessionSectionKind
{
    public sealed record Project(Guid Id) : SessionSectionKind;
    public sealed record Group(Guid Id) : SessionSectionKind;
    public sealed record Other : SessionSectionKind;
}

public sealed record SessionSection(string Id, string Title, SessionSectionKind Kind, ValueList<ChatSession> Sessions);

/// <summary>The ways to arrange sessions in the sidebar of the chat view.</summary>
public enum SessionGrouping
{
    Project,
    Group,
    Status,
    Agent,
    Date
}

public static class SessionGroupings
{
    public static readonly SessionGrouping[] All = Enum.GetValues<SessionGrouping>();

    public static string Label(this SessionGrouping grouping) => grouping switch
    {
        SessionGrouping.Project => "By project",
        SessionGrouping.Group => "My groups",
        SessionGrouping.Status => "By status",
        SessionGrouping.Agent => "By agent",
        _ => "By date"
    };

    public static List<SessionSection> MakeSections(
        this SessionGrouping grouping, Library library, Func<Guid, bool> isWorking)
    {
        // Threads from the editor are only listed there, and plugins have a page of their own.
        HashSet<Guid> pluginSessions = [];
        foreach (PluginDraft draft in library.PluginDrafts ?? [])
        {
            pluginSessions.Add(draft.SessionId);
        }
        List<ChatSession> sessions = library.Sessions
            .Where(session => !session.IsCodeThread && !pluginSessions.Contains(session.Id))
            .OrderByDescending(session => session.UpdatedAt)
            .ToList();
        List<SessionSection> sections = [];

        void Add(string id, string title, SessionSectionKind kind, Func<ChatSession, bool> belongsHere)
        {
            sections.Add(new SessionSection(id, title, kind, sessions.Where(belongsHere).ToValueList()));
        }
        void AddUnlessEmpty(string title, Func<ChatSession, bool> belongsHere)
        {
            if (sessions.Any(belongsHere))
            {
                Add(title, title, new SessionSectionKind.Other(), belongsHere);
            }
        }

        switch (grouping)
        {
            case SessionGrouping.Project:
                foreach (Project project in library.Projects)
                {
                    Add(project.Id.ToString(), project.Name, new SessionSectionKind.Project(project.Id),
                        session => session.ProjectId == project.Id);
                }
                break;

            case SessionGrouping.Group:
                foreach (SessionGroup group in library.Groups)
                {
                    Add(group.Id.ToString(), group.Name, new SessionSectionKind.Group(group.Id),
                        session => session.GroupId == group.Id);
                }
                AddUnlessEmpty("No group", session => session.GroupId is null);
                break;

            case SessionGrouping.Status:
                foreach (SessionStatus status in SessionStatuses.All)
                {
                    AddUnlessEmpty(status.Label(), session => SessionStatuses.Of(session, isWorking(session.Id)) == status);
                }
                break;

            case SessionGrouping.Agent:
                foreach (HarnessKind kind in HarnessKinds.All)
                {
                    AddUnlessEmpty(kind.Name(), session => session.Agent.Harness == kind);
                }
                break;

            default:
                DateTime today = DateTime.Today;
                DateTime yesterday = today.AddDays(-1);
                DateTime DayOf(ChatSession session) => session.UpdatedAt.LocalDateTime.Date;
                AddUnlessEmpty("Today", session => DayOf(session) == today);
                AddUnlessEmpty("Yesterday", session => DayOf(session) == yesterday);
                AddUnlessEmpty("Earlier", session => DayOf(session) != today && DayOf(session) != yesterday);
                break;
        }
        return sections;
    }
}

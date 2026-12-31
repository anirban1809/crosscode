namespace Crosscode.Core;

/// <summary>A session in a list, and whether it stands below its main session.</summary>
public sealed record ListedSession(ChatSession Session, bool IsSubSession)
{
    public Guid Id => Session.Id;
}

public static class SessionFamily
{
    /// <summary>
    /// Puts each sub-session right below its main session. The order stays the same otherwise.
    /// A sub-session whose main session is not in this list stands on its own.
    /// </summary>
    public static ValueList<ListedSession> WithSubSessionsBelowMainSessions(this IReadOnlyList<ChatSession> sessions)
    {
        HashSet<Guid> listedIds = sessions.Select(session => session.Id).ToHashSet();
        var subSessions = new Dictionary<Guid, List<ChatSession>>();
        List<ChatSession> mainSessions = [];
        foreach (ChatSession session in sessions)
        {
            if (session.ParentId is not { } parentId || !listedIds.Contains(parentId))
            {
                mainSessions.Add(session);
                continue;
            }
            if (!subSessions.ContainsKey(parentId))
            {
                subSessions[parentId] = [];
            }
            subSessions[parentId].Add(session);
        }

        List<ListedSession> result = [];
        foreach (ChatSession mainSession in mainSessions)
        {
            result.Add(new ListedSession(mainSession, IsSubSession: false));
            foreach (ChatSession subSession in subSessions.GetValueOrDefault(mainSession.Id) ?? [])
            {
                result.Add(new ListedSession(subSession, IsSubSession: true));
            }
        }
        return result.ToValueList();
    }
}

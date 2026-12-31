using Xunit;

namespace Crosscode.Core.Tests;

public class SessionFamilyTests
{
    private static ChatSession MakeSession(string title, Guid? parentId = null)
    {
        var agent = new AgentChoice(HarnessKind.ClaudeCode);
        return new ChatSession(title, Guid.NewGuid(), EnvironmentId: null, agent, SessionMode.Edit)
        {
            ParentId = parentId
        };
    }

    [Fact]
    public void PutsSubSessionsBelowTheirMainSession()
    {
        ChatSession first = MakeSession("First");
        ChatSession second = MakeSession("Second");
        ChatSession newerSub = MakeSession("Newer sub", second.Id);
        ChatSession olderSub = MakeSession("Older sub", second.Id);

        ChatSession[] sessions = [newerSub, first, olderSub, second];
        ValueList<ListedSession> listed = sessions.WithSubSessionsBelowMainSessions();
        Assert.Equal(["First", "Second", "Newer sub", "Older sub"], listed.Select(entry => entry.Session.Title));
        Assert.Equal([false, false, true, true], listed.Select(entry => entry.IsSubSession));
    }

    [Fact]
    public void KeepsASubSessionWithoutItsMainSession()
    {
        ChatSession orphan = MakeSession("Orphan", parentId: Guid.NewGuid());
        ChatSession[] sessions = [orphan];
        Assert.Equal([new ListedSession(orphan, IsSubSession: false)], sessions.WithSubSessionsBelowMainSessions());
    }

    [Fact]
    public void ReadsSessionsWithoutAMainSession()
    {
        ChatSession session = MakeSession("Main");
        Assert.DoesNotContain("parentId", SavedCopy.TextOf(session));
        Assert.Null(SavedCopy.Of(session).ParentId);
    }
}

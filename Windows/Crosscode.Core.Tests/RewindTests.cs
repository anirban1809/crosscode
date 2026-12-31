using System.Text.Json;
using Xunit;

namespace Crosscode.Core.Tests;

public class RewindTests
{
    private static void Write(string text, string name, string folder)
    {
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string Read(string name, string folder) => File.ReadAllText(Path.Combine(folder, name));

    private static bool Exists(string name, string folder) => File.Exists(Path.Combine(folder, name));

    private static ChatItem User(string text) => new(new ChatItemContent.User(text));

    private static ChatItem Agent(string text) => new(new ChatItemContent.Agent(text));

    private static ChatItem Quote(string text) => new(new ChatItemContent.Quote(new QuotedText(text)));

    private static ChatSession MakeSession(ValueList<ChatItem> items)
    {
        return new ChatSession(
            "Hello", Guid.NewGuid(), EnvironmentId: null, new AgentChoice(HarnessKind.ClaudeCode), SessionMode.Edit)
        {
            Items = items,
            AgentSessionId = "session-1"
        };
    }

    [Fact]
    public void TakesTheMessageAndEverythingAfterItOutOfTheChat()
    {
        ChatItem first = User("First");
        ChatItem answer = Agent("Answer");
        ChatItem second = User("Second");
        ChatItem third = User("Third");
        var firstRecord = new FileRecord("a", "b");
        var secondRecord = new FileRecord("b", "c");
        var thirdRecord = new FileRecord("c");
        ValueMap<Guid, FileRecord> onlyFirstRecord = ValueMap<Guid, FileRecord>.Empty.Setting(first.Id, firstRecord);
        ChatSession session = MakeSession([
            first, answer, Quote("Answer"), second, Agent("Another answer"), Quote("Another"), third
        ]);
        session = session with
        {
            FileRecords = onlyFirstRecord.Setting(second.Id, secondRecord).Setting(third.Id, thirdRecord)
        };
        Assert.Equal([secondRecord, thirdRecord], session.FileRecordsStartingAt(second.Id));

        var result = session.RewindTo(second.Id);
        Assert.NotNull(result);
        (ChatSession shorterSession, RewoundMessage message) = result.Value;
        Assert.Equal("Second", message.Text);
        Assert.Equal(new QuotedText("Answer"), message.Quote);
        Assert.Equal(5, message.RemovedItems.Count);
        Assert.Equal([first, answer], shorterSession.Items);
        Assert.Equal(onlyFirstRecord, shorterSession.FileRecords);
        // The agent would otherwise still remember the removed messages.
        Assert.Null(shorterSession.AgentSessionId);
    }

    [Fact]
    public void RemovesThePlansOfRemovedMessages()
    {
        var agent = new AgentChoice(HarnessKind.ClaudeCode);
        var oldPlan = new CodingTask("Old", "", "", "", agent, "");
        var newPlan = new CodingTask("New", "", "", "", agent, "");
        ChatItem second = User("Second");
        ChatSession session = MakeSession([
            User("First"), new ChatItem(new ChatItemContent.Plan(oldPlan.Id)),
            second, new ChatItem(new ChatItemContent.Plan(newPlan.Id))
        ]);
        session = session with { Plans = [oldPlan, newPlan] };
        Assert.Equal([oldPlan], session.RewindTo(second.Id)?.Session.Plans);
    }

    [Fact]
    public void OnlyGoesBackToMessagesOfTheUser()
    {
        ChatItem answer = Agent("Answer");
        ChatSession session = MakeSession([User("First"), answer]);
        Assert.Null(session.RewindTo(answer.Id));
        Assert.Null(session.RewindTo(Guid.NewGuid()));
        Assert.Empty(session.FileRecordsStartingAt(answer.Id));
    }

    [Fact]
    public void SavesFileRecords()
    {
        ChatItem message = User("First");
        ChatSession session = MakeSession([message]) with
        {
            FileRecords = ValueMap<Guid, FileRecord>.Empty.Setting(message.Id, new FileRecord("a", "b"))
        };
        string saved = JsonSerializer.Serialize(session, Json.Options);
        Assert.Equal(session, JsonSerializer.Deserialize<ChatSession>(saved, Json.Options));
    }

    [Fact]
    public async Task RestoresOnlyWhatTheAgentChanged()
    {
        using TestProject test = await TestProject.Make();
        string folder = test.ProjectPath;
        var userGit = new Git(folder);
        Project project = await ProjectMaker.OpenExisting(folder, usesGit: true);
        Workspace workspace = await Workspace.UseFolder(project, test.Storage);
        var worktree = new Worktree(workspace, test.Storage);
        Write("old\n", "deleted.txt", folder);
        Write("mine\n", "mine.txt", folder);

        // The agent answers the first message. Names like "[id]" are patterns to git.
        string firstBefore = await worktree.RecordFiles("1-before");
        Write("first\n", "notes.txt", folder);
        Write("new\n", "[id].txt", folder);
        File.Delete(Path.Combine(folder, "deleted.txt"));
        var first = new FileRecord(firstBefore, await worktree.RecordFiles("1-after"));

        // The user changes their own files, and keeps everything.
        Write("mine, later\n", "mine.txt", folder);
        Write("i\n", "i.txt", folder);
        await worktree.CommitAll("Keep");

        // The agent answers the second message.
        string secondBefore = await worktree.RecordFiles("2-before");
        Write("second\n", "notes.txt", folder);
        var second = new FileRecord(secondBefore, await worktree.RecordFiles("2-after"));
        string statusBefore = await userGit.Run(["for-each-ref"]);

        Assert.Equal(["notes.txt"], await worktree.FilesToRestore([second]));
        await worktree.RestoreFiles([second]);
        Assert.Equal("first\n", Read("notes.txt", folder));
        Assert.True(Exists("[id].txt", folder));
        Assert.Empty(await worktree.UncommittedDiff());

        Assert.Equal(["[id].txt", "deleted.txt", "notes.txt"], await worktree.FilesToRestore([first]));
        await worktree.RestoreFiles([first, second]);
        Assert.Equal("one\ntwo\nthree\n", Read("notes.txt", folder));
        Assert.Equal("old\n", Read("deleted.txt", folder));
        Assert.False(Exists("[id].txt", folder));
        Assert.Equal("mine, later\n", Read("mine.txt", folder));
        Assert.Equal("i\n", Read("i.txt", folder));
        Assert.Empty(await worktree.FilesToRestore([first, second]));

        // The user's own repository has nothing new in it.
        Assert.Equal(statusBefore, await userGit.Run(["for-each-ref"]));
    }

    [Fact]
    public async Task RestoresAnAnswerThatNeverFinishedInASeparateCopy()
    {
        using TestProject test = await TestProject.Make();
        Workspace workspace = await Workspace.Create("Try", test.ProjectPath, test.Storage);
        var worktree = new Worktree(workspace, test.Storage);
        var record = new FileRecord(await worktree.RecordFiles("1-before"));
        Write("half done\n", "notes.txt", workspace.Folder);
        await worktree.RestoreFiles([record]);
        Assert.Equal("one\ntwo\nthree\n", Read("notes.txt", workspace.Folder));
        // The project itself does not get to see the records.
        Assert.DoesNotContain("refs/worktree", await new Git(test.ProjectPath).Run(["for-each-ref"]));
    }

    [Fact]
    public async Task PutsPicturesBackInTheBox()
    {
        using TestProject test = await TestProject.Make();
        var picture = new DraftImage("red.png", TestPicture.Make(4, 4));
        ValueList<AttachedImage> sent = test.Storage.SaveImages([picture]);
        Assert.Equal(picture.Data, Assert.Single(test.Storage.ReadImages(sent)).Data);
        test.Storage.RemoveImages([new ChatItem(new ChatItemContent.Images(sent))]);
        Assert.Empty(test.Storage.ReadImages(sent));
    }
}

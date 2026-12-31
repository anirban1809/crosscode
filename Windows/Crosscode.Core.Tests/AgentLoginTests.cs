using Crosscode.AcpTestHelper;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>
/// These use a small program in place of the real ones. They never sign in for real.
/// </summary>
public class AgentLoginTests
{
    private const string PageAddress = "https://claude.ai/oauth/authorize?state=1";
    private static readonly AgentLoginEvent Page = new AgentLoginEvent.Page(new Uri(PageAddress));
    private static readonly Dictionary<string, string> NoVariables = [];

    /// <summary>Prints what the real command prints, then does what the test needs.</summary>
    private static string MakeProgram(TestFolder folder, params LoginStep[] ending)
    {
        return HelperProgram.MakeLogin(folder, new LoginScenario("auth login", [
            new LoginStep(Print: "Opening browser to sign in..."),
            new LoginStep(Print: "If the browser didn't open, visit:"),
            new LoginStep(Print: PageAddress),
            new LoginStep(Ask: "Paste code here if prompted > "),
            .. ending
        ]));
    }

    [Fact]
    public async Task SignsInWithTheBrowserAndPassesVariables()
    {
        using var folder = new TestFolder();
        string program = MakeProgram(folder, new LoginStep(FailUnlessVariable: "ACCOUNT=work"));
        var variables = new Dictionary<string, string> { ["ACCOUNT"] = "work" };
        List<AgentLoginEvent> events = [];
        await new AgentLogin(HarnessKind.ClaudeCode).RunProgram(program, variables, events.Add);
        Assert.Equal([Page], events.Where(loginEvent => loginEvent is AgentLoginEvent.Page));
    }

    [Fact]
    public async Task SendsCodesUntilOneIsRight()
    {
        using var folder = new TestFolder();
        const string complaint = "That is not the full code.";
        string program = MakeProgram(
            folder, new LoginStep(ReadsLine: true), new LoginStep(PrintError: complaint),
            new LoginStep(ReadsLine: true), new LoginStep(FailUnlessLineIs: "right"));
        var login = new AgentLogin(HarnessKind.ClaudeCode);
        await login.RunProgram(program, NoVariables, loginEvent =>
        {
            if (loginEvent == Page)
            {
                login.Send("wrong");
            }
            else if (loginEvent == new AgentLoginEvent.Message(complaint))
            {
                login.Send("right");
            }
        });
    }

    /// <summary>
    /// These two put the page after an empty line, print more behind it, and ask for no code.
    /// </summary>
    [Theory]
    [InlineData(HarnessKind.Codex)]
    [InlineData(HarnessKind.Antigravity)]
    public async Task SignsInToTheOtherAgents(HarnessKind harness)
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(folder, new LoginScenario("login", [
            new LoginStep(PrintError: $"If your browser did not open, visit:\n\n  {PageAddress}\n\nWaiting...")
        ]));
        List<AgentLoginEvent> events = [];
        await new AgentLogin(harness).RunProgram(program, NoVariables, events.Add);
        Assert.Equal([
            new AgentLoginEvent.Message("If your browser did not open, visit:"), Page,
            new AgentLoginEvent.Message("Waiting...")
        ], events);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task AsksWhetherSomeoneIsSignedIn(int exitCode, bool isSignedOut)
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(
            folder, new LoginScenario("login --status", [new LoginStep(ExitCode: exitCode)]));
        Assert.Equal(isSignedOut, await AgentLogin.IsSignedOut(HarnessKind.Antigravity, program));
    }

    [Fact]
    public async Task AMissingProgramIsNotSignedOut()
    {
        string program = Path.Combine(Path.GetTempPath(), "no-such-program");
        Assert.False(await AgentLogin.IsSignedOut(HarnessKind.Antigravity, program));
    }

    [Fact]
    public async Task SaysWhyItFailed()
    {
        using var folder = new TestFolder();
        const string reason = "Couldn't log in: the code has expired.";
        string program = MakeProgram(folder, new LoginStep(PrintError: reason, ExitCode: 1));
        var login = new AgentLogin(HarnessKind.ClaudeCode);
        CrosscodeError error = await Assert.ThrowsAsync<CrosscodeError>(
            () => login.RunProgram(program, NoVariables, _ => { }));
        Assert.Equal(reason, error.Message);
    }

    [Fact]
    public async Task CancellingStopsTheCommand()
    {
        using var folder = new TestFolder();
        // The number is on the line behind the question for the code.
        string program = MakeProgram(folder, new LoginStep(PrintsProcessId: true), new LoginStep(ReadsLine: true));
        using var stop = new CancellationTokenSource();
        int? processId = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new AgentLogin(HarnessKind.ClaudeCode).RunProgram(program, NoVariables, loginEvent =>
            {
                if (loginEvent is not AgentLoginEvent.Message message)
                {
                    return;
                }
                if (HelperProgram.ReadProcessId(message.Text) is { } id)
                {
                    processId = id;
                    stop.Cancel();
                }
            }, stop.Token));
        Assert.NotNull(processId);
        Assert.True(await HelperProgram.HasEnded(processId.Value));
    }

    // Noticing that a sign-in is needed

    private static CrosscodeError ProblemAfter(params string[] lines)
    {
        var builder = new ReplyBuilder();
        foreach (string line in lines)
        {
            ClaudeCodeAgent.ReadChat(line, builder, _ => { });
        }
        return Assert.ThrowsAny<CrosscodeError>(
            () => builder.MakeChatReply("Claude Code", new CommandResult(1, "", "")));
    }

    [Fact]
    public void NoticesThatNobodyIsSignedIn()
    {
        CrosscodeError error = ProblemAfter(
            """
            {"type":"assistant","message":{"content":[{"type":"text","text":"Not logged in"}]},"error":"authentication_failed"}
            """,
            """{"type":"result","is_error":true,"result":"Not logged in"}""");
        Assert.Equal(HarnessKind.ClaudeCode, Assert.IsType<SignInNeededError>(error).Harness);
        Assert.Equal("Claude Code stopped: Not logged in", error.Message);
    }

    [Fact]
    public void NoticesAnExpiredSignIn()
    {
        const string text = "Failed to authenticate: this login reached its time limit and cannot be renewed. "
            + "Run `claude auth login` to sign in again";
        CrosscodeError error = ProblemAfter($$"""{"type":"result","is_error":true,"result":"{{text}}"}""");
        Assert.Equal(HarnessKind.ClaudeCode, Assert.IsType<SignInNeededError>(error).Harness);
        Assert.Equal($"Claude Code stopped: {text}", error.Message);
    }

    [Theory]
    [InlineData("unexpected status 401 Unauthorized: Missing bearer or basic authentication in header")]
    [InlineData("Your access token could not be refreshed. Please log out and sign in again.")]
    public void NoticesThatCodexNeedsASignIn(string text)
    {
        var builder = new ReplyBuilder();
        CodexAgent.Read($$$"""{"type":"turn.failed","error":{"message":"{{{text}}}"}}""", builder, _ => { });
        Assert.Equal(HarnessKind.Codex, builder.HarnessToSignIn);
    }

    [Fact]
    public void OtherCodexProblemsNeedNoSignIn()
    {
        var builder = new ReplyBuilder();
        CodexAgent.Read("""{"type":"turn.failed","error":{"message":"unexpected status 500"}}""", builder, _ => { });
        Assert.NotNull(builder.Problem);
        Assert.Null(builder.HarnessToSignIn);
    }

    [Fact]
    public void NoticesThatAntigravityNeedsASignIn()
    {
        var answerBuilder = new ReplyBuilder();
        AntigravityAgent.ReadAnswer(
            """
            {"event":"result","result":{"conversation_id":"","status":"ERROR","error":"authentication failed or timed out"}}
            """, answerBuilder);
        Assert.Equal(HarnessKind.Antigravity, answerBuilder.HarnessToSignIn);

        var chatBuilder = new ReplyBuilder();
        var turn = new ChatTurn("x", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: null);
        var conversation = new AcpConversation(
            turn, PermissionMode.Manual, new AntigravityRules(), chatBuilder, _ => { });
        conversation.MakeFirstLine();
        conversation.Read("""{"jsonrpc":"2.0","error":{"code":-32000,"message":"Authentication required"},"id":1}""");
        Assert.Equal("Authentication required", chatBuilder.Problem);
        Assert.Equal(HarnessKind.Antigravity, chatBuilder.HarnessToSignIn);
    }

    private static readonly SignInNeededError NotLoggedIn =
        new(HarnessKind.ClaudeCode, "Claude Code stopped: Not logged in");

    [Fact]
    public void ShowsTheSameTextOnlyOnce()
    {
        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.User("Hello")), new ChatItem(new ChatItemContent.Agent("Not logged in"))
        ];
        items = items.AddSignInNeeded(NotLoggedIn, out Guid newItemId);
        Assert.Equal<ChatItemContent>([
            new ChatItemContent.User("Hello"),
            new ChatItemContent.SignInNeeded(HarnessKind.ClaudeCode, "Claude Code stopped: Not logged in")
        ], items.Select(item => item.Content));
        Assert.Equal(newItemId, items[^1].Id);
    }

    [Fact]
    public void KeepsWhatTheAgentSaidBefore()
    {
        ValueList<ChatItem> items = [
            new ChatItem(new ChatItemContent.User("Hello")),
            new ChatItem(new ChatItemContent.Agent("I am looking at the files."))
        ];
        Assert.Equal(3, items.AddSignInNeeded(NotLoggedIn, out _).Count);
    }

    [Fact]
    public void OtherProblemsNeedNoSignIn()
    {
        CrosscodeError error = ProblemAfter("""{"type":"result","is_error":true,"result":"Overloaded"}""");
        Assert.IsType<CrosscodeError>(error);
        Assert.Equal("Claude Code stopped: Overloaded", error.Message);
    }
}

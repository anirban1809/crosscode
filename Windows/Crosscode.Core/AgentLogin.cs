using System.Web;

namespace Crosscode.Core;

/// <summary>
/// The agent could not work because nobody is signed in, or because the sign-in has expired.
/// </summary>
public sealed class SignInNeededError(HarnessKind harness, string message) : CrosscodeError(message)
{
    public HarnessKind Harness { get; } = harness;
}

/// <summary>How each agent's own program signs in.</summary>
public static class HarnessLogins
{
    /// <summary>Kiro says this when the user signs in for a second time.</summary>
    private const string AlreadySignedInText = "Already logged in";

    internal static IReadOnlyList<string> LoginArguments(this HarnessKind harness)
    {
        switch (harness)
        {
            case HarnessKind.ClaudeCode:
            case HarnessKind.OpenCode:
                return ["auth", "login"];
            case HarnessKind.OpenRouter:
                // Uses a key from Settings, so there is nothing to run.
                return [];
            default:
                return ["login"];
        }
    }

    /// <summary>The program fails with these when nobody is signed in.</summary>
    internal static IReadOnlyList<string> LoginStatusArguments(this HarnessKind harness)
    {
        switch (harness)
        {
            case HarnessKind.ClaudeCode: return ["auth", "status"];
            case HarnessKind.Codex: return ["login", "status"];
            case HarnessKind.Antigravity: return ["login", "--status"];
            case HarnessKind.MuseCode: return ["usage"];
            case HarnessKind.Kiro: return ["whoami"];
            // Grok also succeeds when nobody is signed in, and OpenCode works without an account.
            default: return [];
        }
    }

    /// <summary>False when the login asks questions that only a terminal can show.</summary>
    public static bool CanSignInHere(this HarnessKind harness) => harness != HarnessKind.OpenCode;

    /// <summary>The command as the user would type it, such as "claude auth login".</summary>
    public static string LoginCommand(this HarnessKind harness)
    {
        return string.Join(" ", [harness.CommandName(), .. harness.LoginArguments()]);
    }

    /// <summary>
    /// Whether the login waits for a code that the user copied from the page.
    /// The others only wait for the browser.
    /// </summary>
    public static bool AcceptsLoginCode(this HarnessKind harness) => harness == HarnessKind.ClaudeCode;

    /// <summary>False when the login never says which page it opens.</summary>
    public static bool SaysLoginPage(this HarnessKind harness) => harness != HarnessKind.Kiro;

    /// <summary>Turns what the login said last into a message that tells the user what to do.</summary>
    internal static string ExplainLoginFailure(this HarnessKind harness, string reason)
    {
        if (harness == HarnessKind.Kiro && reason.Contains(AlreadySignedInText, StringComparison.Ordinal))
        {
            return "Someone is already signed in to Kiro on this computer. To use another account, "
                + "run \"kiro-cli logout\" in Terminal, then sign in here again.";
        }
        return reason;
    }

    /// <summary>
    /// The code that the page shows and asks the user to compare. Null for agents without one.
    /// </summary>
    public static string? CodeToCompare(this HarnessKind harness, Uri page)
    {
        switch (harness)
        {
            case HarnessKind.GrokBuild: return HttpUtility.ParseQueryString(page.Query)["user_code"];
            case HarnessKind.MuseCode: return HttpUtility.ParseQueryString(page.Query)["code"];
            default: return null;
        }
    }
}

public abstract record AgentLoginEvent
{
    /// <summary>The page to sign in on, for when the browser did not open by itself.</summary>
    public sealed record Page(Uri Address) : AgentLoginEvent;

    /// <summary>Anything else that the command said, such as what is wrong with a code.</summary>
    public sealed record Message(string Text) : AgentLoginEvent;
}

/// <summary>
/// Signs in to an agent by running its own login command, such as "claude auth login".
/// The command opens a page in the browser and waits until the user has signed in there.
/// The agent keeps the sign-in itself, so Crosscode never sees it.
/// </summary>
public sealed class AgentLogin(HarnessKind harness)
{
    /// <summary>
    /// Claude Code prints this without a new line, so the next message ends up behind it.
    /// </summary>
    private const string CodeQuestion = "Paste code here if prompted >";

    private readonly LiveInput input = new();

    /// <summary>
    /// Returns once the user is signed in. Cancelling stops the command.
    /// The variables are those of the session's environment, which can point to another account.
    /// </summary>
    public async Task Run(
        IReadOnlyDictionary<string, string> variables, Action<AgentLoginEvent> onEvent,
        CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(harness.CommandName());
        if (program is null)
        {
            throw new CrosscodeError($"{harness.Name()} is not installed. Install it, then try again.");
        }
        await RunProgram(program, variables, onEvent, cancellationToken);
    }

    internal async Task RunProgram(
        string program, IReadOnlyDictionary<string, string> variables, Action<AgentLoginEvent> onEvent,
        CancellationToken cancellationToken = default)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var request = new CommandRequest(program, harness.LoginArguments(), home) { ExtraEnvironment = variables };
        CommandResult result = await CommandRunner.Run(MergedOutput.Of(request), input, keepsOutput: true, line =>
        {
            if (ReadLine(line) is { } loginEvent)
            {
                onEvent(loginEvent);
            }
        }, cancellationToken);
        if (result.ExitCode != 0)
        {
            if (LastMessage(result.Output) is { } reason)
            {
                throw new CrosscodeError(harness.ExplainLoginFailure(reason));
            }
            throw new CrosscodeError($"{harness.Name()} stopped before you were signed in, and did not say why.");
        }
    }

    /// <summary>
    /// Asks the program whether someone is signed in. Does not use up the user's plan.
    /// </summary>
    internal static async Task<bool> IsSignedOut(
        HarnessKind harness, string program, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> arguments = harness.LoginStatusArguments();
        if (arguments.Count == 0)
        {
            // Without arguments, the program would start a conversation and never end.
            return false;
        }
        try
        {
            var request = new CommandRequest(program, arguments, Path.GetTempPath());
            CommandResult result = await CommandRunner.Run(request, cancellationToken: cancellationToken);
            return result.ExitCode != 0;
        }
        catch (CrosscodeError)
        {
            // The program did not start, so signing in would not work either.
            return false;
        }
    }

    /// <summary>
    /// Only for agents that accept a code. Some browsers can't hand the sign-in back.
    /// The page then shows a code for the user to paste.
    /// </summary>
    public void Send(string code)
    {
        input.Send(code + "\n");
    }

    /// <summary>Null for a line that says nothing.</summary>
    internal static AgentLoginEvent? ReadLine(string line)
    {
        string text = ProgramInstaller.RemoveColorCodes(line).Replace(CodeQuestion, "").Trim();
        if (text.Length == 0)
        {
            return null;
        }
        bool isPage = text.StartsWith("https://", StringComparison.Ordinal);
        if (isPage && Uri.TryCreate(text, UriKind.Absolute, out Uri? page))
        {
            return new AgentLoginEvent.Page(page);
        }
        return new AgentLoginEvent.Message(text);
    }

    /// <summary>
    /// The command explains at the very end why it failed. Null when it said nothing.
    /// </summary>
    private static string? LastMessage(string output)
    {
        string[] lines = output.Lines();
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (ReadLine(lines[i]) is AgentLoginEvent.Message message)
            {
                return message.Text;
            }
        }
        return null;
    }
}

namespace Crosscode;

public abstract record AgentSignInPhase
{
    /// <summary>The command has not said yet which page it opens.</summary>
    public sealed record Starting : AgentSignInPhase;
    public sealed record WaitingForBrowser(Uri Page) : AgentSignInPhase;
    public sealed record Finished : AgentSignInPhase;
    public sealed record Failed(string Message) : AgentSignInPhase;
}

/// <summary>Runs the login command of an agent, and keeps what its dialog shows.</summary>
public sealed class AgentSignIn : Observable
{
    private AgentLogin? login;
    private CancellationTokenSource? work;
    private bool hasSentCode;
    /// <summary>Kept for "Try again".</summary>
    private IReadOnlyDictionary<string, string> variables = new Dictionary<string, string>();
    private Action onSuccess = () => { };

    /// <summary>The agent that the user signs in to.</summary>
    public HarnessKind Harness
    {
        get => Get(field);
        private set => Set(ref field, value);
    } = HarnessKind.ClaudeCode;

    /// <summary>Null while the dialog is closed.</summary>
    public AgentSignInPhase? Phase
    {
        get => Get(field);
        private set => Set(ref field, value);
    }

    /// <summary>What the agent said about the code that the user pasted. Empty when it said nothing.</summary>
    public string AnswerToCode
    {
        get => Get(field);
        private set => Set(ref field, value);
    } = "";

    public void Start(HarnessKind harness, IReadOnlyDictionary<string, string> variables, Action onSuccess)
    {
        Harness = harness;
        this.variables = variables;
        this.onSuccess = onSuccess;
        Restart();
    }

    public void Restart()
    {
        Close();
        var newLogin = new AgentLogin(Harness);
        var newWork = new CancellationTokenSource();
        login = newLogin;
        work = newWork;
        Phase = new AgentSignInPhase.Starting();
        WindowThread.Start(() => Run(newLogin, newWork.Token));
    }

    private async Task Run(AgentLogin newLogin, CancellationToken cancellationToken)
    {
        try
        {
            await newLogin.Run(
                variables, loginEvent => WindowThread.Post(() => Show(loginEvent, newLogin)), cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Finish(newLogin, new AgentSignInPhase.Failed(error.Message));
            return;
        }
        // The user may have closed the dialog at the last moment.
        if (newLogin == login)
        {
            Finish(newLogin, new AgentSignInPhase.Finished());
            onSuccess();
        }
    }

    public void Send(string code)
    {
        AnswerToCode = "";
        hasSentCode = true;
        login?.Send(code);
    }

    /// <summary>Closes the dialog. Stops the command if it is still waiting.</summary>
    public void Close()
    {
        work?.Cancel();
        work = null;
        login = null;
        Phase = null;
        hasSentCode = false;
        AnswerToCode = "";
    }

    private void Show(AgentLoginEvent loginEvent, AgentLogin sender)
    {
        // Late events must not change a newer dialog, or replace the final result.
        if (sender != login)
        {
            return;
        }
        if (loginEvent is AgentLoginEvent.Page page)
        {
            Phase = new AgentSignInPhase.WaitingForBrowser(page.Address);
        }
        // Other messages only say to wait for the browser, which the dialog already does.
        if (loginEvent is AgentLoginEvent.Message message && hasSentCode)
        {
            AnswerToCode = message.Text;
        }
    }

    private void Finish(AgentLogin finishedLogin, AgentSignInPhase result)
    {
        if (finishedLogin == login)
        {
            login = null;
            Phase = result;
        }
    }

#if DEBUG
    /// <summary>Shows the dialog in screenshots, without running the command.</summary>
    public void ShowSample(HarnessKind harness, Uri page)
    {
        Harness = harness;
        Phase = new AgentSignInPhase.WaitingForBrowser(page);
    }
#endif
}

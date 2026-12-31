namespace Crosscode;

/// <summary>An agent that writes or changes one skill in the form. The user checks the result and saves it.</summary>
public sealed class SkillAssistant : Observable
{
    private CancellationTokenSource? work;

    /// <summary>What the user wants, in their own words.</summary>
    public string Request { get => Get(field); set => Set(ref field, value); } = "";

    /// <summary>What the agent is doing right now. Null when it is not working.</summary>
    public string? Activity { get => Get(field); private set => Set(ref field, value); }

    public string? Problem { get => Get(field); private set => Set(ref field, value); }

    /// <summary>The text before the agent changed it, so that the user can go back.</summary>
    public SkillText? TextBefore { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Goes up with each result.</summary>
    public int ResultCount { get => Get(field); private set => Set(ref field, value); }

    public bool IsWorking => Activity is not null;

    public bool CanStart => !IsWorking && !string.IsNullOrWhiteSpace(Request);

    /// <summary>
    /// `write` asks the agent. It gets the request, and something to call with each new activity.
    /// `onFinish` gets the new text.
    /// </summary>
    public void Start(
        SkillText current, Func<string, Action<string>, CancellationToken, Task<SkillText>> write,
        Action<SkillText> onFinish)
    {
        if (!CanStart)
        {
            return;
        }
        Activity = "Thinking";
        Problem = null;
        TextBefore = null;
        WindowThread.Start(() => Work(current, write, onFinish));
    }

    private async Task Work(
        SkillText current, Func<string, Action<string>, CancellationToken, Task<SkillText>> write,
        Action<SkillText> onFinish)
    {
        using var cancellation = new CancellationTokenSource();
        work = cancellation;
        try
        {
            SkillText newText = await write(
                Request, line => WindowThread.Post(() => ShowActivity(line)), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            TextBefore = current;
            ResultCount += 1;
            // The next request is about the new text.
            Request = "";
            onFinish(newText);
        }
        catch (Exception error)
        {
            // The user knows that they stopped it.
            if (!cancellation.IsCancellationRequested)
            {
                Problem = error.Message;
            }
        }
        work = null;
        Activity = null;
    }

    private void ShowActivity(string line)
    {
        // Late lines must not make it look busy again.
        if (IsWorking)
        {
            Activity = line;
        }
    }

    public void Stop() => work?.Cancel();

    /// <summary>Returns the text from before the last change.</summary>
    public SkillText? Undo()
    {
        SkillText? text = TextBefore;
        TextBefore = null;
        ResultCount += 1;
        return text;
    }
}

using System.Runtime.InteropServices;

namespace Crosscode;

/// <summary>What the preview does with text that an installed plugin would put somewhere else.</summary>
public sealed record PluginRunPreviewedText(string Explanation, string Text);

/// <summary>Does what the plugin asks of the app.</summary>
/// <param name="OpenFile">Gets the path in the project, and the line. The line is null when it does not matter.</param>
public sealed record PluginRunAppActions(
    Action<string> DraftMessage, Action<string> StartSession, Action<string, int?> OpenFile);

/// <summary>One open plugin: what it shows, and the process that runs its script.</summary>
public sealed class PluginRun : Observable
{
    private sealed record AccessRequest(PluginAccess Access, TaskCompletionSource<bool> Waiting);

    /// <summary>The calls that change something on screen. PluginServices does all others.</summary>
    private static readonly string[] AppCalls = ["chat.draft", "chat.start", "files.open", "copy"];

    /// <summary>Null in a preview, which only shows what would happen.</summary>
    private readonly PluginRunAppActions? actions;
    /// <summary>What the user typed after its name. Empty when there was nothing.</summary>
    private readonly string request;
    private readonly HashSet<PluginAccess> acceptedAccess;
    private readonly List<AccessRequest> accessRequests = [];
    /// <summary>
    /// Values that the script has not heard of yet. Without these, letters would disappear while typing.
    /// </summary>
    private readonly ObservableMap<string, PluginValue> newValues = new();
    /// <summary>The last change of each value, by the id of the message to the script.</summary>
    private readonly Dictionary<string, int> newestChanges = [];
    /// <summary>The calls of the script that have no answer yet.</summary>
    private readonly Dictionary<int, CancellationTokenSource> calls = [];

    private PluginProcess? process;
    private PluginServices? services;

    public PluginRun(
        PluginPackage package, Guid? projectId, PluginRunAppActions? actions,
        IReadOnlySet<PluginAccess>? acceptedAccess = null, string request = "")
    {
        Package = package;
        ProjectId = projectId;
        this.actions = actions;
        this.request = request;
        this.acceptedAccess = [.. acceptedAccess ?? new HashSet<PluginAccess>()];
    }

    public PluginPackage Package { get; }

    /// <summary>The project that it works with.</summary>
    public Guid? ProjectId { get; }

    /// <summary>Null until the script has shown something.</summary>
    public PluginBlock? View { get => Get(field); private set => Set(ref field, value); }

    public PluginProblem? Problem { get => Get(field); private set => Set(ref field, value); }

    public bool HasEnded { get => Get(field); private set => Set(ref field, value); }

    public PluginRunPreviewedText? PreviewedText { get => Get(field); private set => Set(ref field, value); }

    /// <summary>What the user allowed in this preview.</summary>
    public IReadOnlySet<PluginAccess> AcceptedAccess => acceptedAccess;

    /// <summary>The first thing that waits for the user's permission.</summary>
    public PluginAccess? RequestedAccess { get => Get(field); private set => Set(ref field, value); }

    public bool IsPreview => actions is null;

    private ValueList<string> BusyActions { get => Get(field); set => Set(ref field, value); } = [];

    /// <summary>Call this on the window's thread. What the script does then also arrives on that thread.</summary>
    public void Start(PluginServices newServices)
    {
        services = newServices;
        process = new PluginProcess(Handle);
        process.Start(Package.Script, request);
    }

    public void Stop()
    {
        process?.Stop();
        process = null;
        foreach (CancellationTokenSource call in calls.Values)
        {
            call.Cancel();
        }
        calls.Clear();
        List<AccessRequest> openRequests = [.. accessRequests];
        accessRequests.Clear();
        RequestedAccess = null;
        foreach (AccessRequest request in openRequests)
        {
            request.Waiting.TrySetResult(false);
        }
    }

    // MARK: What the user does

    public void Act(PluginBlockAction action)
    {
        Problem = null;
        PreviewedText = null;
        process?.Act(action.Name, action.Argument);
    }

    public bool IsBusy(PluginBlockAction action) => BusyActions.Contains(action.Name);

    public PluginValue ValueOf(PluginBlockInput input) => newValues[input.Name] ?? input.Value;

    public void Change(PluginBlockInput input, PluginValue value)
    {
        if (process is null || value == ValueOf(input))
        {
            return;
        }
        newValues[input.Name] = value;
        newestChanges[input.Name] = process.Change(input.Name, value, input.ChangeAction);
    }

    // MARK: Permission in a preview

    /// <summary>
    /// The user has not installed the plugin yet, so they did not agree to anything so far.
    /// This can be called on any thread.
    /// </summary>
    public async Task<bool> AskUser(PluginAccess access)
    {
        Task<bool> answer = await Application.Current.Dispatcher.InvokeAsync(() => AddRequest(access));
        return await answer;
    }

    private Task<bool> AddRequest(PluginAccess access)
    {
        if (acceptedAccess.Contains(access))
        {
            return Task.FromResult(true);
        }
        if (process is null)
        {
            return Task.FromResult(false);
        }
        // The code that waits must not run in the middle of the click that gives the answer.
        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        accessRequests.Add(new AccessRequest(access, waiting));
        RequestedAccess = accessRequests[0].Access;
        return waiting.Task;
    }

    public void Answer(PluginAccess access, bool isAllowed)
    {
        if (isAllowed)
        {
            acceptedAccess.Add(access);
        }
        List<AccessRequest> answered = accessRequests.Where(request => request.Access == access).ToList();
        accessRequests.RemoveAll(request => request.Access == access);
        RequestedAccess = accessRequests.FirstOrDefault()?.Access;
        foreach (AccessRequest request in answered)
        {
            request.Waiting.TrySetResult(isAllowed);
        }
    }

    // MARK: What the script does

    private void Handle(PluginProcessEvent processEvent)
    {
        switch (processEvent)
        {
            case PluginProcessEvent.Show show:
                View = show.View;
                BusyActions = show.BusyActions;
                break;
            case PluginProcessEvent.Problem problem:
                Problem = problem.Details;
                break;
            case PluginProcessEvent.Handled handled:
                ForgetHandledValues(handled.Id);
                break;
            case PluginProcessEvent.Call call:
                WindowThread.Start(() => AnswerCall(call));
                break;
            case PluginProcessEvent.Ended ended:
                Stop();
                BusyActions = [];
                HasEnded = true;
                Problem = new PluginProblem(ended.Reason);
                break;
        }
    }

    /// <summary>The script knows these values now, so what it shows is right again.</summary>
    private void ForgetHandledValues(int messageId)
    {
        foreach ((string name, int newestChange) in newestChanges.ToList())
        {
            if (newestChange == messageId)
            {
                newestChanges.Remove(name);
                newValues[name] = null;
            }
        }
    }

    private async Task AnswerCall(PluginProcessEvent.Call call)
    {
        var cancellation = new CancellationTokenSource();
        calls[call.Id] = cancellation;
        try
        {
            PluginValue value = await FindAnswer(call, cancellation.Token);
            process?.Answer(call.Id, value);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The plugin was closed, so nobody waits for the answer.
        }
        catch (Exception error)
        {
            // Whatever went wrong, the script has to hear of it. Otherwise it would wait forever.
            process?.Answer(call.Id, problem: error.Message);
        }
        calls.Remove(call.Id);
    }

    private async Task<PluginValue> FindAnswer(PluginProcessEvent.Call call, CancellationToken cancellationToken)
    {
        if (AppCalls.Contains(call.Name))
        {
            UseApp(call.Name, call.Arguments);
            return new PluginValue.Nothing();
        }
        // Reading files must not hold up the window.
        return await Task.Run(() => services!.Answer(call.Name, call.Arguments, cancellationToken), cancellationToken);
    }

    /// <summary>Does the calls that change something on screen.</summary>
    private void UseApp(string name, ValueList<PluginValue> arguments)
    {
        string? text = arguments.IsEmpty ? null : arguments[0].AsText;
        if (text is null)
        {
            throw new CrosscodeError($"crosscode.{name} needs text.");
        }
        switch (name)
        {
            case "chat.draft":
                if (actions is null)
                {
                    PreviewedText = new PluginRunPreviewedText("Once installed, this goes to your message box:", text);
                    return;
                }
                actions.DraftMessage(text);
                break;
            case "chat.start":
                if (actions is null)
                {
                    PreviewedText = new PluginRunPreviewedText(
                        "Once installed, this starts a new session with this message:", text);
                    return;
                }
                actions.StartSession(text);
                break;
            case "files.open":
                // Other forms of a path can lead to a file outside the project.
                if (!PluginFilePath.IsPlain(text))
                {
                    throw new CrosscodeError($"{text} is not a file of this project.");
                }
                OpenFile(text, arguments.Count > 1 ? arguments[1] : null);
                break;
            default:
                Copy(text);
                break;
        }
    }

    private static void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            throw new CrosscodeError("Another app is using the clipboard right now. Try again.");
        }
    }

    private void OpenFile(string path, PluginValue? line)
    {
        int? lineNumber = null;
        if (line is PluginValue.Number { Value: >= 1 and < int.MaxValue } number)
        {
            lineNumber = (int)number.Value;
        }
        if (actions is null)
        {
            PreviewedText = new PluginRunPreviewedText("Once installed, this opens the file:", path);
            return;
        }
        actions.OpenFile(path, lineNumber);
    }
}

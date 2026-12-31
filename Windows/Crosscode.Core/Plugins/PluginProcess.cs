using System.Threading.Channels;

namespace Crosscode.Core;

public abstract record PluginProcessEvent
{
    public sealed record Show(PluginBlock View, ValueList<string> BusyActions) : PluginProcessEvent;
    public sealed record Call(int Id, string Name, ValueList<PluginValue> Arguments) : PluginProcessEvent;
    public sealed record Problem(PluginProblem Details) : PluginProcessEvent;
    /// <summary>The plugin has handled the message with this id.</summary>
    public sealed record Handled(int Id) : PluginProcessEvent;
    /// <summary>The process has ended, and it was not the app that stopped it.</summary>
    public sealed record Ended(string Reason) : PluginProcessEvent;
}

/// <summary>
/// Runs a plugin's script in a separate process, and stops it when it no longer answers.
/// The app keeps working whatever the script does.
///
/// Events come one at a time and in order. When Start is called on the thread of a window, they come
/// on that thread, and none comes after Stop. Without a window they come on any thread.
/// </summary>
public sealed class PluginProcess
{
    /// <summary>
    /// A script that keeps asking for memory would slow down the whole computer. .NET reads this
    /// number in the form that programmers use for memory, and it means 512 MB.
    /// </summary>
    private const string MaxMemory = "0x20000000";

    private readonly string program;
    private readonly IReadOnlyList<string> arguments;
    private readonly TimeSpan timeToAnswer;
    private readonly Action<PluginProcessEvent> onEvent;
    private readonly LiveInput input = new();

    private readonly Lock changeLock = new();
    /// <summary>Stops the process. Null when it is not running.</summary>
    private CancellationTokenSource? work;
    private int nextId = 1;
    /// <summary>The messages that the plugin has not handled yet.</summary>
    private readonly HashSet<int> openRequests = [];

    /// <summary>
    /// "program" is the app itself, which then only runs the script. It has to call PluginHelper.Run
    /// when it gets these arguments. Without them, it gets PluginHelper.Argument.
    /// </summary>
    public PluginProcess(
        Action<PluginProcessEvent> onEvent, string? program = null, IReadOnlyList<string>? arguments = null,
        double secondsToAnswer = 8)
    {
        this.onEvent = onEvent;
        this.program = program ?? Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0];
        this.arguments = arguments ?? [PluginHelper.Argument];
        timeToAnswer = TimeSpan.FromSeconds(secondsToAnswer);
    }

    /// <param name="script">The plugin's main.js.</param>
    /// <param name="userRequest">What the user typed after the name of the plugin.</param>
    public void Start(string script, string userRequest = "")
    {
        var newWork = new CancellationTokenSource();
        int id;
        lock (changeLock)
        {
            work = newWork;
            id = MakeId();
        }
        string firstLine = PluginLine.Write(new PluginRequest(id, new PluginRequestContent.Start(script, userRequest)));
        var request = new CommandRequest(program, arguments, Path.GetTempPath())
        {
            Input = firstLine,
            ExtraEnvironment = new Dictionary<string, string> { ["DOTNET_GCHeapHardLimit"] = MaxMemory }
        };
        _ = Run(request, newWork.Token);
        _ = Watch(id, newWork.Token);
    }

    private async Task Run(CommandRequest request, CancellationToken stopped)
    {
        // Keeps the messages in the order in which they came.
        Channel<string> lines = Channel.CreateUnbounded<string>();
        Task reading = Read(lines.Reader);
        string reason = "The plugin stopped unexpectedly.";
        try
        {
            await CommandRunner.Run(request, input, keepsOutput: false, line => lines.Writer.TryWrite(line), stopped);
        }
        catch (OperationCanceledException)
        {
            // Stop was called.
        }
        catch (CrosscodeError error)
        {
            reason = error.Message;
        }
        lines.Writer.Complete();
        await reading;
        if (!stopped.IsCancellationRequested)
        {
            End(reason);
        }
    }

    private async Task Read(ChannelReader<string> lines)
    {
        await foreach (string line in lines.ReadAllAsync())
        {
            Receive(line);
        }
    }

    public int Act(string name, PluginValue argument) => Send(new PluginRequestContent.Act(name, argument));

    public int Change(string name, PluginValue value, string? action)
    {
        return Send(new PluginRequestContent.Change(name, value, action));
    }

    public void Answer(int call, PluginValue value) => Send(new PluginRequestContent.Answer(call, value));

    public void Answer(int call, string problem)
    {
        Send(new PluginRequestContent.Answer(call, new PluginValue.Nothing(), problem));
    }

    public void Stop() => StopIfRunning();

    /// <summary>False when it was not running any more.</summary>
    private bool StopIfRunning()
    {
        CancellationTokenSource? runningWork;
        lock (changeLock)
        {
            runningWork = work;
            work = null;
            openRequests.Clear();
        }
        if (runningWork is null)
        {
            return false;
        }
        // Closing the input could wait for a script that is stuck, so first stop the process.
        runningWork.Cancel();
        input.Close();
        return true;
    }

    private int Send(PluginRequestContent content)
    {
        int id;
        CancellationToken stopped;
        lock (changeLock)
        {
            id = MakeId();
            if (work is null)
            {
                return id;
            }
            stopped = work.Token;
            // Inside the lock, so that messages arrive in the order of their ids.
            input.Send(PluginLine.Write(new PluginRequest(id, content)));
        }
        _ = Watch(id, stopped);
        return id;
    }

    /// <summary>Only call this while holding the lock.</summary>
    private int MakeId()
    {
        int id = nextId;
        nextId += 1;
        openRequests.Add(id);
        return id;
    }

    /// <summary>A script that never finishes, such as one with an endless loop, would use the processor forever.</summary>
    private async Task Watch(int id, CancellationToken stopped)
    {
        try
        {
            await Task.Delay(timeToAnswer, stopped);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        bool isStillOpen;
        lock (changeLock)
        {
            isStillOpen = openRequests.Contains(id);
        }
        if (isStillOpen)
        {
            End("The plugin stopped answering, so Crosscode closed it.");
        }
    }

    private void End(string reason)
    {
        if (StopIfRunning())
        {
            onEvent(new PluginProcessEvent.Ended(reason));
        }
    }

    private bool IsRunning
    {
        get
        {
            lock (changeLock)
            {
                return work is not null;
            }
        }
    }

    private void Receive(string line)
    {
        // Messages can still be on their way after the plugin was stopped.
        if (!IsRunning || PluginLine.Read<PluginReply>(line) is not { } reply)
        {
            return;
        }
        switch (reply)
        {
            case PluginReply.Show show:
                if (ReadView(show.View) is { } view)
                {
                    onEvent(new PluginProcessEvent.Show(view, show.BusyActions));
                }
                break;
            case PluginReply.Call call:
                onEvent(new PluginProcessEvent.Call(call.Id, call.Name, call.Arguments));
                break;
            case PluginReply.Problem problem:
                onEvent(new PluginProcessEvent.Problem(problem.Details));
                break;
            case PluginReply.Handled handled:
                lock (changeLock)
                {
                    openRequests.Remove(handled.Id);
                }
                onEvent(new PluginProcessEvent.Handled(handled.Id));
                break;
        }
    }

    /// <summary>Null when it has a value that can't be shown. The helper has already told the user about it.</summary>
    private static PluginBlock? ReadView(string json)
    {
        try
        {
            return PluginBlock.Read(json);
        }
        catch (Exception error) when (error is PluginJsonError or CrosscodeError)
        {
            return null;
        }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Crosscode.Core;

public sealed record CommandRequest(string Program, IReadOnlyList<string> Arguments, string Folder)
{
    public string Input { get; init; } = "";

    /// <summary>Settings passed to the program, on top of the usual ones.</summary>
    public IReadOnlyDictionary<string, string> ExtraEnvironment { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Passed on exactly as it is, instead of the arguments. Only cmd.exe needs this.
    /// Null for all other programs.
    /// </summary>
    internal string? WindowsCommandLine { get; init; }
}

public sealed record CommandResult(int ExitCode, string Output, string ErrorOutput);

/// <summary>
/// Sends more text to a program while it runs. Everyone who sends uses the same lock,
/// so that two answers never get mixed up.
/// </summary>
internal sealed class LiveInput
{
    private readonly Lock changeLock = new();
    private Stream? stream;
    /// <summary>Text that someone sent before the program had started.</summary>
    private string earlyText = "";
    private bool isClosed;

    internal void Open(Stream newStream, string firstText)
    {
        lock (changeLock)
        {
            if (isClosed)
            {
                CommandRunner.CloseQuietly(newStream);
                return;
            }
            stream = newStream;
            CommandRunner.WriteQuietly(newStream, firstText + earlyText);
            earlyText = "";
        }
    }

    public void Send(string text)
    {
        lock (changeLock)
        {
            if (stream is null)
            {
                if (!isClosed)
                {
                    earlyText += text;
                }
                return;
            }
            CommandRunner.WriteQuietly(stream, text);
        }
    }

    /// <summary>Tells the program that nothing more will come.</summary>
    public void Close()
    {
        lock (changeLock)
        {
            if (stream is not null)
            {
                CommandRunner.CloseQuietly(stream);
            }
            stream = null;
            isClosed = true;
        }
    }
}

/// <summary>Collects text from a program and hands it over one full line at a time.</summary>
internal sealed class LineCollector(bool keepsText, Action<string> onLine)
{
    private readonly Lock changeLock = new();
    private readonly MemoryStream everything = new();
    private readonly MemoryStream unfinishedLine = new();

    public void Add(ReadOnlySpan<byte> data)
    {
        List<string> finishedLines = [];
        lock (changeLock)
        {
            if (keepsText)
            {
                everything.Write(data);
            }
            int position = data.IndexOf((byte)'\n');
            while (position >= 0)
            {
                unfinishedLine.Write(data[..position]);
                finishedLines.Add(TakeLine());
                data = data[(position + 1)..];
                position = data.IndexOf((byte)'\n');
            }
            unfinishedLine.Write(data);
        }
        foreach (string line in finishedLines)
        {
            onLine(line);
        }
    }

    public void Finish()
    {
        string lastLine;
        lock (changeLock)
        {
            lastLine = TakeLine();
        }
        if (lastLine.Length > 0)
        {
            onLine(lastLine);
        }
    }

    public string Text
    {
        get
        {
            lock (changeLock)
            {
                return ReadText(everything);
            }
        }
    }

    private string TakeLine()
    {
        // Many programs on Windows end a line with two characters.
        string line = ReadText(unfinishedLine).TrimEnd('\r');
        unfinishedLine.SetLength(0);
        return line;
    }

    private static string ReadText(MemoryStream stream) => Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
}

/// <summary>Runs other programs, such as git and the coding agents.</summary>
public static class CommandRunner
{
    /// <summary>
    /// Some programs leave helpers running that keep the output open.
    /// After the program itself ends, wait only this long for more output.
    /// </summary>
    private static readonly TimeSpan TimeToWaitForLastOutput = TimeSpan.FromSeconds(2);

    private const int ReadSizeBytes = 16_384;

    public static Task<CommandResult> Run(
        CommandRequest request, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        return Run(request, liveInput: null, keepsOutput: true, onLine ?? (_ => { }), cancellationToken);
    }

    /// <summary>
    /// With liveInput, the program's input stays open until someone closes it.
    /// Without keepsOutput, the result has no output. A program that stays open for hours would
    /// otherwise use more and more memory.
    /// </summary>
    internal static async Task<CommandResult> Run(
        CommandRequest request, LiveInput? liveInput, bool keepsOutput, Action<string> onLine,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process process = await Task.Run(() => Start(request), cancellationToken);

        var output = new LineCollector(keepsOutput, onLine);
        var errorOutput = new LineCollector(keepsOutput, _ => { });
        Task reading = Task.WhenAll(
            Read(process.StandardOutput.BaseStream, output), Read(process.StandardError.BaseStream, errorOutput));

        using (cancellationToken.Register(() => Stop(process)))
        {
            Stream input = process.StandardInput.BaseStream;
            // Not awaited: a program can start to print before it has read all of its input.
            _ = Task.Run(() =>
            {
                if (liveInput is not null)
                {
                    liveInput.Open(input, request.Input);
                    return;
                }
                WriteQuietly(input, request.Input);
                CloseQuietly(input);
            }, CancellationToken.None);

            await WaitForEnd(process);
        }
        liveInput?.Close();
        await Task.WhenAny(reading, Task.Delay(TimeToWaitForLastOutput, CancellationToken.None));
        cancellationToken.ThrowIfCancellationRequested();
        return new CommandResult(process.ExitCode, output.Text, errorOutput.Text);
    }

    /// <summary>
    /// Talks to a program that stays open: sends messages, and reads replies
    /// until isLastLine returns true or time runs out.
    /// </summary>
    public static async Task Converse(
        CommandRequest request, IReadOnlyList<string> messages, TimeSpan timeout, Func<string, bool> isLastLine,
        CancellationToken cancellationToken = default)
    {
        using Process process = await Task.Run(() => Start(request), cancellationToken);
        using var stopTimer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stopTimer.CancelAfter(timeout);
        using CancellationTokenRegistration stopping = stopTimer.Token.Register(() => Stop(process));

        var output = new LineCollector(keepsText: false, line =>
        {
            if (isLastLine(line))
            {
                Stop(process);
            }
        });
        Task reading = Task.WhenAll(
            Read(process.StandardOutput.BaseStream, output),
            Read(process.StandardError.BaseStream, new LineCollector(keepsText: false, _ => { })));

        foreach (string message in messages)
        {
            WriteQuietly(process.StandardInput.BaseStream, message + "\n");
        }
        await WaitForEnd(process);
        await Task.WhenAny(reading, Task.Delay(TimeToWaitForLastOutput, CancellationToken.None));
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Starts a program without a window of its own. The caller reads and writes its streams.</summary>
    internal static Process Start(CommandRequest request)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = request.Folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (request.WindowsCommandLine is not null)
        {
            start.FileName = request.Program;
            start.Arguments = request.WindowsCommandLine;
        }
        else
        {
            ProgramStart.Fill(start, request.Program, request.Arguments);
        }

        start.Environment.Clear();
        foreach ((string name, string value) in ToolFinder.Shared.Environment)
        {
            start.Environment[name] = value;
        }
        foreach ((string name, string value) in request.ExtraEnvironment)
        {
            start.Environment[name] = value;
        }

        try
        {
            Process process = Process.Start(start)!;
            ChildPrograms.StopWithThisApp(process);
            return process;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            throw new CrosscodeError($"Could not start {request.Program}: {error.Message}");
        }
    }

    /// <summary>Stops a program and everything it started. Does nothing when it has already ended.</summary>
    internal static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It ended by itself in the meantime.
        }
    }

    private static Task WaitForEnd(Process process)
    {
        // WaitForExitAsync could also wait for helpers that keep the output open.
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => ended.TrySetResult();
        if (process.HasExited)
        {
            ended.TrySetResult();
        }
        return ended.Task;
    }

    private static async Task Read(Stream stream, LineCollector collector)
    {
        byte[] buffer = new byte[ReadSizeBytes];
        try
        {
            while (true)
            {
                int count = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }
                collector.Add(buffer.AsSpan(0, count));
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The program is gone. What it printed before that still counts.
        }
        collector.Finish();
    }

    /// <summary>
    /// Writing fails when the program has already ended. The exit code tells that story better,
    /// so the write error is not reported.
    /// </summary>
    internal static void WriteQuietly(Stream stream, string text)
    {
        try
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
        }
    }

    internal static void CloseQuietly(Stream stream)
    {
        try
        {
            stream.Close();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
        }
    }
}

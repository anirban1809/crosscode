using System.Collections.Concurrent;

namespace Crosscode.Core;

public sealed record ShellConnectionSize(int Columns, int Rows);

/// <summary>A shell that can run in the terminal.</summary>
/// <param name="Path">The full path of the program.</param>
/// <param name="Arguments">What to start it with.</param>
/// <param name="Name">What the user calls it, such as "PowerShell 7".</param>
public sealed record ShellProgram(string Path, ValueList<string> Arguments, string Name)
{
    /// <summary>
    /// Whether the program only starts the real shell, which then runs as a second program.
    /// Git Bash does that.
    /// </summary>
    public bool StartsRealShell { get; init; }
}

/// <summary>
/// A running shell and the connection to it.
///
/// Programs in a terminal expect to talk to a real terminal device. Windows and other systems
/// can make a pretend one. It has two ends: the shell reads and writes one end, and Crosscode
/// reads and writes the other.
/// </summary>
public sealed class ShellConnection
{
    private readonly ShellProgram shell;
    private readonly IShellTerminal terminal;
    private readonly Action<byte[]> onOutput;
    private readonly Action<int> onEnd;

    /// <summary>
    /// Writing has its own thread. A program that is busy printing may not read what
    /// we send, and waiting for it while reading would block both sides forever.
    /// </summary>
    private readonly BlockingCollection<byte[]> waitingInput = [];
    private readonly Thread readThread;

    private readonly Lock changeLock = new();
    private bool hasEnded;
    private bool isStopping;
    private volatile bool isOutputOver;

    private const int ReadSize = 65_536;
    private static readonly TimeSpan TimeBeforeForcedStop = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestWaitForLastOutput = TimeSpan.FromSeconds(10);

    /// <summary>Starts the user's own shell.</summary>
    public ShellConnection(
        string folder, IReadOnlyDictionary<string, string> environment, ShellConnectionSize size,
        Action<byte[]> onOutput, Action<int> onEnd)
        : this(UserShell(), folder, environment, size, onOutput, onEnd)
    {
    }

    /// <summary>
    /// Starts a shell. Both handlers are called on a background thread. onEnd gets the shell's
    /// exit code and comes after all of the output.
    /// </summary>
    public ShellConnection(
        ShellProgram shell, string folder, IReadOnlyDictionary<string, string> environment, ShellConnectionSize size,
        Action<byte[]> onOutput, Action<int> onEnd)
    {
        if (!Directory.Exists(folder))
        {
            throw new CrosscodeError($"Could not start a shell, because the folder {folder} does not exist.");
        }
        this.shell = shell;
        this.onOutput = onOutput;
        this.onEnd = onEnd;
        terminal = OperatingSystem.IsWindows()
            ? new WindowsShellTerminal(shell, folder, environment, size)
            : new UnixShellTerminal(shell, folder, environment, size);

        // The threads keep this object alive until the shell has ended.
        readThread = StartThread("Terminal output", ReadOutput);
        StartThread("Terminal input", WriteInput);
        StartThread("Terminal end", WaitForEnd);
    }

    private static Thread StartThread(string name, ThreadStart work)
    {
        var thread = new Thread(work) { Name = name, IsBackground = true };
        thread.Start();
        return thread;
    }

    // MARK: Using the shell

    public void Send(byte[] data)
    {
        if (data.Length == 0)
        {
            return;
        }
        lock (changeLock)
        {
            if (!hasEnded)
            {
                waitingInput.Add(data);
            }
        }
    }

    public void Resize(ShellConnectionSize size) => terminal.Resize(size);

    /// <summary>Whether the shell is running a program right now, rather than waiting at its prompt.</summary>
    public bool IsRunningProgram
    {
        get
        {
            lock (changeLock)
            {
                return !hasEnded && terminal.IsRunningProgram;
            }
        }
    }

    /// <summary>
    /// Asks the shell to clear its screen and show its prompt at the top. Does nothing while a
    /// program runs. The task ends when the shell has had time to do it.
    /// </summary>
    public async Task ClearScreen()
    {
        const byte controlL = 12;
        const byte escape = 27;
        TimeSpan timeToReadKey = TimeSpan.FromMilliseconds(50);
        TimeSpan timeToClear = TimeSpan.FromMilliseconds(250);
        if (IsRunningProgram)
        {
            return;
        }
        bool isCommandPrompt = Path.GetFileName(shell.Path).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase);
        if (isCommandPrompt)
        {
            // It has no key for this. Escape first removes what the user has typed so far. Together
            // with the next letter it would mean something else, so that one has to wait.
            Send([escape]);
            await Task.Delay(timeToReadKey);
            Send("cls\r"u8.ToArray());
        }
        else
        {
            Send([controlL]);
        }
        await Task.Delay(timeToClear);
    }

    /// <summary>Ends the shell and whatever it is running.</summary>
    public void Stop()
    {
        lock (changeLock)
        {
            if (hasEnded || isStopping)
            {
                return;
            }
            isStopping = true;
        }
        _ = Task.Run(StopNow);
    }

    private async Task StopNow()
    {
        // Asking can take as long as the programs need to end, so nothing waits for it.
        StartThread("Terminal stop", terminal.AskToStop);
        await Task.Delay(TimeBeforeForcedStop);
        terminal.ForceStop();
    }

    // MARK: Reading and writing

    private void ReadOutput()
    {
        byte[] buffer = new byte[ReadSize];
        while (true)
        {
            int count = terminal.Read(buffer);
            if (count == 0 || isOutputOver)
            {
                return;
            }
            onOutput(buffer.AsSpan(0, count).ToArray());
        }
    }

    private void WriteInput()
    {
        foreach (byte[] data in waitingInput.GetConsumingEnumerable())
        {
            terminal.Write(data);
        }
    }

    private void WaitForEnd()
    {
        int exitCode = terminal.WaitForShell();
        lock (changeLock)
        {
            hasEnded = true;
            waitingInput.CompleteAdding();
        }
        // A program in the background can keep the terminal open, so this does not wait forever.
        terminal.FinishOutput();
        readThread.Join(LongestWaitForLastOutput);
        isOutputOver = true;
        terminal.Close();
        onEnd(exitCode);
    }

    // MARK: Finding a shell

    /// <summary>
    /// The best shell on this computer: the newest PowerShell, or the shell from the user's
    /// account settings on other systems.
    /// </summary>
    public static ShellProgram UserShell() => AvailableShells()[0];

    /// <summary>All shells that Crosscode knows and that are on this computer, best one first. Never empty.</summary>
    public static ValueList<ShellProgram> AvailableShells()
    {
        if (!OperatingSystem.IsWindows())
        {
            string? chosenShell = Environment.GetEnvironmentVariable("SHELL");
            string path = File.Exists(chosenShell) ? chosenShell : "/bin/sh";
            return [new ShellProgram(path, [], Path.GetFileName(path))];
        }

        List<ShellProgram> shells = [];
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string? newPowerShell = ToolFinder.FindProgram(Path.Combine(programs, "PowerShell", "7"), "pwsh")
            ?? ToolFinder.Shared.PathOf("pwsh");
        if (newPowerShell is not null)
        {
            shells.Add(new ShellProgram(newPowerShell, ["-NoLogo"], "PowerShell 7"));
        }
        string oldPowerShell = Path.Combine(
            Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(oldPowerShell))
        {
            shells.Add(new ShellProgram(oldPowerShell, ["-NoLogo"], "Windows PowerShell"));
        }
        shells.Add(new ShellProgram(CommandShell.WindowsShell, [], "Command Prompt"));
        if (FindGitBash() is { } gitBash)
        {
            shells.Add(new ShellProgram(gitBash, ["-l", "-i"], "Git Bash") { StartsRealShell = true });
        }
        return shells.ToValueList();
    }

    /// <summary>
    /// Null when Git for Windows is not installed. The search path is no help here: the bash.exe
    /// that it finds usually belongs to Linux on Windows.
    /// </summary>
    private static string? FindGitBash()
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        List<string> gitFolders = [Path.Combine(programs, "Git"), Path.Combine(local, "Programs", "Git")];
        if (ToolFinder.Shared.PathOf("git") is { } git)
        {
            // git.exe is in the folder "cmd" or "bin" of Git's own folder.
            string? gitFolder = Path.GetDirectoryName(Path.GetDirectoryName(git));
            if (gitFolder is not null)
            {
                gitFolders.Add(gitFolder);
            }
        }
        foreach (string gitFolder in gitFolders)
        {
            string bash = Path.Combine(gitFolder, "bin", "bash.exe");
            if (File.Exists(bash))
            {
                return bash;
            }
        }
        return null;
    }
}

/// <summary>The pretend terminal that a shell runs in. Each system has its own way to make one.</summary>
internal interface IShellTerminal
{
    /// <summary>Waits for output. Returns how much there is, and zero when no more will come.</summary>
    int Read(byte[] buffer);

    /// <summary>Waits until there is room. Does nothing when the shell is gone.</summary>
    void Write(byte[] data);

    void Resize(ShellConnectionSize size);

    bool IsRunningProgram { get; }

    /// <summary>Waits until the shell has ended, and returns its exit code.</summary>
    int WaitForShell();

    /// <summary>Tells the shell and its programs that their window was closed. This can take a while.</summary>
    void AskToStop();

    /// <summary>Stops whatever is left after asking.</summary>
    void ForceStop();

    /// <summary>Called after the shell has ended. Reading then ends as soon as everything was read.</summary>
    void FinishOutput();

    /// <summary>Called last, when nothing reads any more.</summary>
    void Close();
}

using System.Runtime.InteropServices;

namespace Crosscode.Core;

/// <summary>
/// Runs a shell on a Mac or Linux computer. The Windows app never uses this. It is here so that
/// the terminal can be tested on the computer where the app is written. One thing is missing:
/// on a Mac, some shells can't be interrupted with Control-C before they have run a first program.
/// </summary>
internal sealed unsafe class UnixShellTerminal : IShellTerminal
{
    private readonly int terminal;
    private readonly int shellId;

    private readonly Lock changeLock = new();
    private bool hasEnded;
    private bool isClosed;
    private volatile bool isFinishingOutput;

    /// <summary>The system sometimes fails to make a terminal when two threads ask for one at the same time.</summary>
    private static readonly Lock OneAtATime = new();

    // These numbers are different on each system.
    private static readonly bool IsMac = OperatingSystem.IsMacOS();
    private static readonly int DoesNotOwnTerminal = IsMac ? 0x20000 : 0x100;
    private static readonly int ReturnsRightAway = IsMac ? 0x4 : 0x800;
    private static readonly short StartsNewSession = (short)(IsMac ? 0x400 : 0x80);
    private static readonly nuint SetWindowSize = IsMac ? 0x80087467 : 0x5414;
    private static readonly int TryAgain = IsMac ? 35 : 11;

    private const int ReadsAndWrites = 2;
    private const int Interrupted = 4;
    private const int HangUpSignal = 1;
    private const int KillSignal = 9;
    private const int WaitMilliseconds = 100;
    private const short HasInput = 1;
    private const short HasRoom = 4;

    public UnixShellTerminal(
        ShellProgram program, string folder, IReadOnlyDictionary<string, string> environment, ShellConnectionSize size)
    {
        lock (OneAtATime)
        {
            terminal = posix_openpt(ReadsAndWrites | DoesNotOwnTerminal);
            if (terminal < 0 || grantpt(terminal) != 0 || unlockpt(terminal) != 0)
            {
                throw new CrosscodeError($"Could not make a terminal for {program.Name}.");
            }
            string shellEnd = Marshal.PtrToStringUTF8(ptsname(terminal))!;
            // The size only stays when the shell's end is open.
            int openShellEnd = open(shellEnd, ReadsAndWrites | DoesNotOwnTerminal);
            SetSize(size);
            int problem = Start(program, folder, environment, shellEnd, out shellId);
            close(openShellEnd);
            if (problem != 0)
            {
                close(terminal);
                throw new CrosscodeError($"Could not start {program.Path}: {Marshal.GetPInvokeErrorMessage(problem)}");
            }
        }
        const int setFlags = 4;
        CallWithExtraValue(fcntl, terminal, setFlags, ReturnsRightAway);
    }

    private static int Start(
        ShellProgram program, string folder, IReadOnlyDictionary<string, string> environment, string shellEnd,
        out int id)
    {
        const short resetsSignals = 0x4 | 0x8;
        const short closesOtherFiles = 0x4000;
        // More than any system needs for these.
        const int roomForSettings = 1024;
        byte* attributes = stackalloc byte[roomForSettings];
        byte* files = stackalloc byte[roomForSettings];
        byte* signals = stackalloc byte[roomForSettings];

        posix_spawnattr_init(attributes);
        posix_spawnattr_setflags(
            attributes, (short)(StartsNewSession | resetsSignals | (IsMac ? closesOtherFiles : 0)));
        sigfillset(signals);
        posix_spawnattr_setsigdefault(attributes, signals);
        sigemptyset(signals);
        posix_spawnattr_setsigmask(attributes, signals);

        // Input, output and errors.
        posix_spawn_file_actions_init(files);
        posix_spawn_file_actions_addchdir_np(files, folder);
        posix_spawn_file_actions_addopen(files, 0, shellEnd, ReadsAndWrites, 0);
        posix_spawn_file_actions_adddup2(files, 0, 1);
        posix_spawn_file_actions_adddup2(files, 0, 2);

        // A dash before the name tells a shell to read the user's login settings.
        string shellName = Path.GetFileName(program.Path);
        string?[] arguments = program.Arguments.IsEmpty
            ? ["-" + shellName, null]
            : [shellName, .. program.Arguments, null];
        List<string?> variables = [];
        foreach ((string name, string value) in environment)
        {
            variables.Add(name + "=" + value);
        }
        variables.Add(null);

        int problem = posix_spawn(out id, program.Path, files, attributes, arguments, variables.ToArray());
        posix_spawn_file_actions_destroy(files);
        posix_spawnattr_destroy(attributes);
        return problem;
    }

    // MARK: Using

    public int Read(byte[] buffer)
    {
        while (true)
        {
            bool isReady = WaitUntilReady(HasInput);
            if (!isReady)
            {
                if (isFinishingOutput)
                {
                    return 0;
                }
                continue;
            }
            fixed (byte* memory = buffer)
            {
                nint count = read(terminal, memory, (nuint)buffer.Length);
                if (count >= 0)
                {
                    return (int)count;
                }
            }
            int problem = Marshal.GetLastPInvokeError();
            if (problem != TryAgain && problem != Interrupted)
            {
                // Nothing has the shell's end open any more.
                return 0;
            }
        }
    }

    public void Write(byte[] data)
    {
        int position = 0;
        while (position < data.Length)
        {
            lock (changeLock)
            {
                if (isClosed || hasEnded)
                {
                    return;
                }
                fixed (byte* memory = data)
                {
                    nint count = write(terminal, memory + position, (nuint)(data.Length - position));
                    if (count > 0)
                    {
                        position += (int)count;
                        continue;
                    }
                }
                int problem = Marshal.GetLastPInvokeError();
                if (problem != TryAgain && problem != Interrupted)
                {
                    // The shell is gone. onEnd tells the rest of the app about that.
                    return;
                }
            }
            // The program has not read what was sent before.
            WaitUntilReady(HasRoom);
        }
    }

    private bool WaitUntilReady(short what)
    {
        var question = new ReadyQuestion { File = terminal, Wanted = what };
        return poll(&question, 1, WaitMilliseconds) > 0;
    }

    public void Resize(ShellConnectionSize size)
    {
        lock (changeLock)
        {
            if (!isClosed)
            {
                SetSize(size);
            }
        }
    }

    private void SetSize(ShellConnectionSize size)
    {
        var windowSize = new WindowSize { Rows = (ushort)size.Rows, Columns = (ushort)size.Columns };
        CallWithExtraValue(ioctl, terminal, SetWindowSize, (nint)(&windowSize));
    }

    public bool IsRunningProgram
    {
        get
        {
            lock (changeLock)
            {
                if (isClosed)
                {
                    return false;
                }
                int groupInFront = tcgetpgrp(terminal);
                return groupInFront > 0 && groupInFront != shellId;
            }
        }
    }

    // MARK: Ending

    public int WaitForShell()
    {
        int status = 0;
        while (waitpid(shellId, &status, 0) < 0 && Marshal.GetLastPInvokeError() == Interrupted)
        {
        }
        lock (changeLock)
        {
            hasEnded = true;
        }
        // The low seven bits hold the signal that ended the program, if any. The next
        // eight bits hold its exit code. Shells report a signal as 128 plus its number.
        const int signalBits = 0x7F;
        const int codeBits = 0xFF;
        const int bitsBeforeCode = 8;
        const int codeForSignals = 128;
        int signalNumber = status & signalBits;
        return signalNumber != 0 ? codeForSignals + signalNumber : (status >> bitsBeforeCode) & codeBits;
    }

    public void AskToStop()
    {
        lock (changeLock)
        {
            if (hasEnded)
            {
                return;
            }
            // The same signal a program gets when its terminal window is closed.
            int groupInFront = tcgetpgrp(terminal);
            if (groupInFront > 0)
            {
                killpg(groupInFront, HangUpSignal);
            }
            killpg(shellId, HangUpSignal);
        }
    }

    public void ForceStop()
    {
        lock (changeLock)
        {
            if (!hasEnded)
            {
                killpg(shellId, KillSignal);
            }
        }
    }

    public void FinishOutput() => isFinishingOutput = true;

    public void Close()
    {
        lock (changeLock)
        {
            isClosed = true;
            close(terminal);
        }
    }

    // MARK: Functions of the system

    /// <summary>
    /// These two functions take any number of values. Macs with Apple's own processor pass the extra
    /// ones in memory, after eight places that are kept for the normal ones. .NET does not know
    /// that, so this fills those places first.
    /// </summary>
    private static void CallWithExtraValue(ExtraValueFunction function, int file, nuint request, nint value)
    {
        bool passesInMemory = IsMac && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        function(file, request, passesInMemory ? 0 : value, 0, 0, 0, 0, 0, value);
    }

    private delegate int ExtraValueFunction(
        int file, nuint request, nint first, nint second, nint third, nint fourth, nint fifth, nint sixth,
        nint inMemory);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSize
    {
        public ushort Rows;
        public ushort Columns;
        public ushort Width;
        public ushort Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReadyQuestion
    {
        public int File;
        public short Wanted;
        public short Answer;
    }

    [DllImport("libc")]
    private static extern int ioctl(
        int file, nuint request, nint first, nint second, nint third, nint fourth, nint fifth, nint sixth,
        nint inMemory);

    [DllImport("libc")]
    private static extern int fcntl(
        int file, nuint request, nint first, nint second, nint third, nint fourth, nint fifth, nint sixth,
        nint inMemory);

    [DllImport("libc")]
    private static extern int posix_openpt(int flags);

    [DllImport("libc")]
    private static extern int grantpt(int file);

    [DllImport("libc")]
    private static extern int unlockpt(int file);

    [DllImport("libc")]
    private static extern IntPtr ptsname(int file);

    [DllImport("libc")]
    private static extern int open(string path, int flags);

    [DllImport("libc")]
    private static extern int close(int file);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int file, byte* buffer, nuint size);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int file, byte* data, nuint size);

    [DllImport("libc")]
    private static extern int poll(ReadyQuestion* questions, nuint count, int milliseconds);

    [DllImport("libc")]
    private static extern int tcgetpgrp(int file);

    [DllImport("libc")]
    private static extern int killpg(int group, int signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int id, int* status, int options);

    [DllImport("libc")]
    private static extern int sigfillset(byte* signals);

    [DllImport("libc")]
    private static extern int sigemptyset(byte* signals);

    [DllImport("libc")]
    private static extern int posix_spawnattr_init(byte* attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_destroy(byte* attributes);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setflags(byte* attributes, short flags);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setsigdefault(byte* attributes, byte* signals);

    [DllImport("libc")]
    private static extern int posix_spawnattr_setsigmask(byte* attributes, byte* signals);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_init(byte* files);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_destroy(byte* files);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addchdir_np(byte* files, string folder);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addopen(
        byte* files, int file, string path, int flags, ushort mode);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_adddup2(byte* files, int file, int copy);

    [DllImport("libc")]
    private static extern int posix_spawn(
        out int id, string path, byte* files, byte* attributes, string?[] arguments, string?[] variables);
}

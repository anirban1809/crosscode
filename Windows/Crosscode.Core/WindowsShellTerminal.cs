using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Crosscode.Core;

/// <summary>
/// Runs a shell in a console without a window, which Windows calls a pseudo console. Windows
/// starts a helper program for it. That program keeps the screen and turns it into the codes
/// that terminals understand.
/// </summary>
internal sealed unsafe class WindowsShellTerminal : IShellTerminal
{
    private readonly IntPtr console;
    private readonly IntPtr shell;
    private readonly uint shellId;
    private readonly bool startsRealShell;
    private readonly FileStream input;
    private readonly FileStream output;

    private readonly Lock changeLock = new();
    private bool isConsoleClosed;
    private bool wasAskedToStop;
    /// <summary>Holds the shell and everything it runs. Zero after it was closed.</summary>
    private IntPtr job;

    public WindowsShellTerminal(
        ShellProgram program, string folder, IReadOnlyDictionary<string, string> environment, ShellConnectionSize size)
    {
        startsRealShell = program.StartsRealShell;

        // Two pipes: one for what the user types, and one for what the shell prints.
        MakePipe(out SafeFileHandle inputForConsole, out SafeFileHandle inputFromApp);
        MakePipe(out SafeFileHandle outputForApp, out SafeFileHandle outputFromConsole);
        int problem = CreatePseudoConsole(ConsoleSizeOf(size), inputForConsole, outputFromConsole, 0, out console);

        // The console has its own copies of these. Ours have to go, or reading would never end.
        inputForConsole.Dispose();
        outputFromConsole.Dispose();
        const int noBuffer = 0;
        input = new FileStream(inputFromApp, FileAccess.Write, noBuffer);
        output = new FileStream(outputForApp, FileAccess.Read, noBuffer);
        if (problem != 0)
        {
            input.Dispose();
            output.Dispose();
            string reason = Marshal.GetExceptionForHR(problem)?.Message ?? "";
            throw new CrosscodeError($"Could not make a terminal for {program.Name}: {reason}");
        }

        try
        {
            ProcessDetails details = StartInConsole(program, folder, environment);
            shell = details.Process;
            shellId = details.ProcessId;
            // The shell waits until it is in the job, so that nothing it starts can be missed.
            job = ChildPrograms.MakeShellJob(shell);
            ResumeThread(details.Thread);
            CloseHandle(details.Thread);
        }
        catch
        {
            // Nobody reads the output yet, and closing the console could wait for that.
            output.Dispose();
            ClosePseudoConsole(console);
            input.Dispose();
            throw;
        }
    }

    // MARK: Starting

    private static void MakePipe(out SafeFileHandle readEnd, out SafeFileHandle writeEnd)
    {
        // Without security settings, no program that Crosscode starts gets a copy of these.
        const uint standardSize = 0;
        if (!CreatePipe(out readEnd, out writeEnd, IntPtr.Zero, standardSize))
        {
            throw new CrosscodeError($"Could not make a terminal: {LastProblem()}");
        }
    }

    private ProcessDetails StartInConsole(
        ShellProgram program, string folder, IReadOnlyDictionary<string, string> environment)
    {
        const uint startsPaused = 0x4;
        const uint hasUnicodeEnvironment = 0x400;
        const uint hasExtendedDetails = 0x80000;
        const int usesGivenStreams = 0x100;
        const nuint consoleAttribute = 0x20016;

        // The first call only tells how much room the list needs.
        nuint listSize = 0;
        InitializeProcThreadAttributeList(null, 1, 0, ref listSize);
        byte[] list = new byte[listSize];
        // Windows changes this text while it reads it, so it needs a copy of its own.
        char[] commandLine = (CommandLine(program) + "\0").ToCharArray();

        fixed (byte* attributes = list)
        fixed (char* commandLineText = commandLine)
        fixed (char* environmentText = EnvironmentBlock(environment))
        {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref listSize)
                || !UpdateProcThreadAttribute(
                    attributes, 0, consoleAttribute, console, (nuint)sizeof(IntPtr), IntPtr.Zero, IntPtr.Zero))
            {
                throw new CrosscodeError($"Could not start {program.Path}: {LastProblem()}");
            }
            var start = new StartDetails
            {
                Size = sizeof(StartDetails),
                // The three streams stay empty. Without this, the shell would print to the
                // console or file that Crosscode itself prints to.
                Flags = usesGivenStreams,
                Attributes = attributes
            };
            bool hasStarted = CreateProcessW(
                program.Path, commandLineText, IntPtr.Zero, IntPtr.Zero, inheritsHandles: false,
                startsPaused | hasUnicodeEnvironment | hasExtendedDetails, environmentText, folder,
                &start, out ProcessDetails details);
            string problem = hasStarted ? "" : LastProblem();
            DeleteProcThreadAttributeList(attributes);
            if (!hasStarted)
            {
                throw new CrosscodeError($"Could not start {program.Path}: {problem}");
            }
            return details;
        }
    }

    /// <summary>Must come right after the call that failed.</summary>
    private static string LastProblem() => new Win32Exception(Marshal.GetLastPInvokeError()).Message;

    internal static string CommandLine(ShellProgram program)
    {
        var line = new StringBuilder(ProgramStart.Quote(program.Path));
        foreach (string argument in program.Arguments)
        {
            // cmd.exe does not understand its own options when they have quotes.
            bool needsQuotes = argument.Length == 0 || argument.Contains(' ') || argument.Contains('"');
            line.Append(' ').Append(needsQuotes ? ProgramStart.Quote(argument) : argument);
        }
        return line.ToString();
    }

    /// <summary>
    /// The variables in the form that Windows wants: sorted by name, each one ended by a zero
    /// character, and one more zero at the end.
    /// </summary>
    internal static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        // Windows does not care about upper and lower case, so PATH and Path are the same variable.
        var sortedVariables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in environment)
        {
            sortedVariables[name] = value;
        }
        var block = new StringBuilder();
        foreach ((string name, string value) in sortedVariables)
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }
        if (block.Length == 0)
        {
            // An empty list still needs two zeros.
            block.Append('\0');
        }
        return block.Append('\0').ToString();
    }

    private static ConsoleSize ConsoleSizeOf(ShellConnectionSize size)
    {
        return new ConsoleSize
        {
            Columns = (short)Math.Clamp(size.Columns, 1, short.MaxValue),
            Rows = (short)Math.Clamp(size.Rows, 1, short.MaxValue)
        };
    }

    // MARK: Using

    public int Read(byte[] buffer)
    {
        try
        {
            return output.Read(buffer);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The console is gone, so nothing more will come.
            return 0;
        }
    }

    public void Write(byte[] data)
    {
        try
        {
            input.Write(data);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The shell is gone. onEnd tells the rest of the app about that.
        }
    }

    public void Resize(ShellConnectionSize size)
    {
        lock (changeLock)
        {
            if (!isConsoleClosed)
            {
                ResizePseudoConsole(console, ConsoleSizeOf(size));
            }
        }
    }

    public bool IsRunningProgram
    {
        get
        {
            HashSet<uint> programsInJob;
            lock (changeLock)
            {
                if (job == IntPtr.Zero)
                {
                    return false;
                }
                programsInJob = ChildPrograms.ProgramsInJob(job);
            }
            List<RunningProgram> programs = [];
            foreach (RunningProgram program in RunningPrograms())
            {
                bool isConsoleHelper = program.Name.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)
                    || program.Name.Equals("OpenConsole.exe", StringComparison.OrdinalIgnoreCase);
                if (programsInJob.Contains(program.Id) && program.Id != shellId && !isConsoleHelper)
                {
                    programs.Add(program);
                }
            }
            if (startsRealShell)
            {
                // The real shell is one of these. It starts programs through a helper that ends
                // right away, so it is not possible to see which ones it started itself.
                return programs.Count > 1;
            }
            // Programs that were started by other programs can stay behind in the background.
            return programs.Any(program => program.ParentId == shellId);
        }
    }

    private readonly record struct RunningProgram(uint Id, uint ParentId, string Name);

    private static List<RunningProgram> RunningPrograms()
    {
        const uint processes = 2;
        List<RunningProgram> programs = [];
        IntPtr list = CreateToolhelp32Snapshot(processes, 0);
        if (list == new IntPtr(-1))
        {
            // This happens when the computer is very busy. The next time will tell.
            return programs;
        }
        var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
        bool hasEntry = Process32FirstW(list, &entry);
        while (hasEntry)
        {
            programs.Add(new RunningProgram(entry.ProcessId, entry.ParentProcessId, new string(entry.FileName)));
            hasEntry = Process32NextW(list, &entry);
        }
        CloseHandle(list);
        return programs;
    }

    // MARK: Ending

    public int WaitForShell()
    {
        const uint forever = 0xFFFFFFFF;
        WaitForSingleObject(shell, forever);
        GetExitCodeProcess(shell, out uint exitCode);
        return unchecked((int)exitCode);
    }

    public void AskToStop()
    {
        lock (changeLock)
        {
            wasAskedToStop = true;
        }
        // Every program in the console gets the same message as when its window is closed.
        CloseConsole();
    }

    public void ForceStop()
    {
        lock (changeLock)
        {
            if (job != IntPtr.Zero)
            {
                ChildPrograms.StopShellJob(job);
                job = IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// Closing the console sends out what it has not sent yet, and then ends the output. On many
    /// versions of Windows it waits until all of that was read, so another thread has to be reading.
    /// </summary>
    public void FinishOutput() => CloseConsole();

    private void CloseConsole()
    {
        lock (changeLock)
        {
            if (isConsoleClosed)
            {
                return;
            }
            isConsoleClosed = true;
        }
        ClosePseudoConsole(console);
    }

    public void Close()
    {
        input.Dispose();
        output.Dispose();
        lock (changeLock)
        {
            CloseHandle(shell);
            // After a request to stop, other programs may still be busy with that.
            // ForceStop closes the job then.
            if (!wasAskedToStop && job != IntPtr.Zero)
            {
                ChildPrograms.CloseShellJob(job);
                job = IntPtr.Zero;
            }
        }
    }

    // MARK: Functions of Windows

    [StructLayout(LayoutKind.Sequential)]
    private struct ConsoleSize
    {
        public short Columns;
        public short Rows;
    }

    /// <summary>STARTUPINFOEXW</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StartDetails
    {
        public int Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int WidthInCharacters;
        public int HeightInCharacters;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short ReservedSize;
        public byte* ReservedBytes;
        public IntPtr Input;
        public IntPtr Output;
        public IntPtr Error;
        public byte* Attributes;
    }

    /// <summary>PROCESS_INFORMATION</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessDetails
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    /// <summary>PROCESSENTRY32W</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint UseCount;
        public uint ProcessId;
        public nuint HeapId;
        public uint ModuleId;
        public uint ThreadCount;
        public uint ParentProcessId;
        public int Priority;
        public uint Flags;
        public fixed char FileName[260];
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(
        out SafeFileHandle readEnd, out SafeFileHandle writeEnd, IntPtr securitySettings, uint size);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(
        ConsoleSize size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr console, ConsoleSize size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(byte* list, int count, int flags, ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(
        byte* list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previousValue, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(byte* list);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string program, char* commandLine, IntPtr processSecurity, IntPtr threadSecurity, bool inheritsHandles,
        uint flags, char* environment, string folder, StartDetails* start, out ProcessDetails details);

    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern IntPtr CreateToolhelp32Snapshot(uint kind, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool Process32FirstW(IntPtr list, ProcessEntry* entry);

    [DllImport("kernel32.dll")]
    private static extern bool Process32NextW(IntPtr list, ProcessEntry* entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

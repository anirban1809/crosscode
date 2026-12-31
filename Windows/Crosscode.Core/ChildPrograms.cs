using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Crosscode.Core;

/// <summary>
/// Makes sure that agents and other programs end together with Crosscode, also when it crashes.
/// Windows does this for programs that are in the same "job".
/// </summary>
internal static class ChildPrograms
{
    private const int ExtendedLimitInformation = 9;
    private const uint StopProgramsWhenJobCloses = 0x2000;
    private const uint ProgramsMayLeaveJob = 0x800;

    /// <summary>Windows closes this by itself when the app ends. Zero on other systems.</summary>
    private static readonly IntPtr Job = OperatingSystem.IsWindows() ? MakeJob() : IntPtr.Zero;

    public static void StopWithThisApp(Process process)
    {
        if (Job == IntPtr.Zero)
        {
            return;
        }
        try
        {
            // This fails for a program that has already ended, and then there is nothing to stop.
            AssignProcessToJobObject(Job, process.Handle);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static IntPtr MakeJob()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        SetLimits(job, StopProgramsWhenJobCloses);
        return job;
    }

    private static void SetLimits(IntPtr job, uint flags)
    {
        var limits = new ExtendedLimits();
        limits.Basic.LimitFlags = flags;
        SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>());
    }

    // A shell in the terminal has a job of its own, so that it can be stopped together with
    // everything it runs.

    /// <summary>
    /// Makes a job for one shell. Its programs stop when the job is closed, and so also when
    /// the app ends. Programs that ask to be on their own, such as some editors, may leave it.
    /// </summary>
    public static IntPtr MakeShellJob(IntPtr shell)
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        SetLimits(job, StopProgramsWhenJobCloses | ProgramsMayLeaveJob);
        AssignProcessToJobObject(job, shell);
        return job;
    }

    /// <summary>Closes the job of a shell that ended by itself. A window it opened may stay open.</summary>
    public static void CloseShellJob(IntPtr job)
    {
        SetLimits(job, 0);
        CloseHandle(job);
    }

    /// <summary>Stops everything in the job, and closes it.</summary>
    public static void StopShellJob(IntPtr job)
    {
        const uint exitCode = 1;
        TerminateJobObject(job, exitCode);
        CloseHandle(job);
    }

    /// <summary>The numbers of the programs that run in a job.</summary>
    public static unsafe HashSet<uint> ProgramsInJob(IntPtr job)
    {
        // Windows fills in two counts of four bytes, and then the list.
        const int basicProcessIdList = 3;
        const int mostPrograms = 1000;
        nuint[] answer = new nuint[mostPrograms + 1];
        HashSet<uint> programs = [];
        fixed (nuint* memory = answer)
        {
            // This also returns false when there are more programs than fit. The first ones are there then.
            QueryInformationJobObject(job, basicProcessIdList, memory, (uint)(answer.Length * sizeof(nuint)), null);
            uint count = ((uint*)memory)[1];
            for (int i = 1; i <= count && i < answer.Length; i++)
            {
                programs.Add((uint)answer[i]);
            }
        }
        return programs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputOutputCounters
    {
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public InputOutputCounters Counters;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern unsafe bool QueryInformationJobObject(
        IntPtr job, int kind, void* answer, uint size, uint* usedSize);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

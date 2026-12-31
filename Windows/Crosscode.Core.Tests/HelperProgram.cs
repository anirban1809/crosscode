using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Crosscode.AcpTestHelper;

namespace Crosscode.Core.Tests;

/// <summary>Starts Crosscode.AcpTestHelper, which stands in for the programs of the agents.</summary>
internal static class HelperProgram
{
    private static readonly string Helper = typeof(AcpScenario).Assembly.Location;

    /// <summary>The program that runs .NET code, from the same installation that runs these tests.</summary>
    public static readonly string DotNet = FindDotNet();

    private static string FindDotNet()
    {
        // The code of .NET is in "shared/Microsoft.NETCore.App/10.0.1", next to the program.
        var runtimeFolder = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        string installation = runtimeFolder.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(installation, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    }

    public static string[] AcpArguments(string scenarioFile) => [Helper, "acp", scenarioFile];

    public static string WriteScenario(TestFolder folder, object scenario)
    {
        string file = Path.Combine(folder.Path, Guid.NewGuid() + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(scenario));
        return file;
    }

    /// <summary>
    /// Makes a small program that can be started like the one of an agent. On Windows this is
    /// a .cmd file, as npm makes them.
    /// </summary>
    public static string MakeLogin(TestFolder folder, LoginScenario scenario)
    {
        string start = $"\"{DotNet}\" \"{Helper}\" login \"{WriteScenario(folder, scenario)}\"";
        string program = Path.Combine(folder.Path, "login-" + Guid.NewGuid());
        if (OperatingSystem.IsWindows())
        {
            program += ".cmd";
            File.WriteAllText(program, $"@{start} %*\r\n");
            return program;
        }
        File.WriteAllText(program, $"#!/bin/sh\nexec {start} \"$@\"\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return program;
    }

    /// <summary>The number in a line such as "Process 1234". Null for all other lines.</summary>
    public static int? ReadProcessId(string line)
    {
        const string start = "Process ";
        return line.StartsWith(start, StringComparison.Ordinal) ? int.Parse(line[start.Length..]) : null;
    }

    /// <summary>Waits a moment for the program to end. False when it keeps running.</summary>
    public static async Task<bool> HasEnded(int processId)
    {
        for (int i = 0; i < 50; i++)
        {
            if (!IsRunning(processId))
            {
                return true;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
        return false;
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

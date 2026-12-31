using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>Collects what a shell prints, and waits for it.</summary>
internal sealed class ShellRecorder
{
    private readonly Lock changeLock = new();
    private readonly MemoryStream output = new();
    private int? exitCode;
    private bool gotOutputAfterEnd;

    public void Add(byte[] data)
    {
        lock (changeLock)
        {
            output.Write(data);
            gotOutputAfterEnd |= exitCode is not null;
        }
    }

    public void End(int code)
    {
        lock (changeLock)
        {
            exitCode = code;
        }
    }

    public string Text
    {
        get
        {
            lock (changeLock)
            {
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }
    }

    /// <summary>
    /// The output without the codes for titles, colors and places, and a few others.
    /// The console of Windows adds many of them.
    /// </summary>
    public string PlainText
    {
        get
        {
            string text = Regex.Replace(Text, @"\x1b\][^\a\x1b]*(\a|\x1b\\)", "");
            text = Regex.Replace(text, @"\x1b\[[0-9;?>=]*[ -/]*[@-~]", "");
            return Regex.Replace(text, @"\x1b[=>()][0B]?", "");
        }
    }

    /// <summary>Null while the shell runs.</summary>
    public int? ExitCode
    {
        get
        {
            lock (changeLock)
            {
                return exitCode;
            }
        }
    }

    public bool GotOutputAfterEnd
    {
        get
        {
            lock (changeLock)
            {
                return gotOutputAfterEnd;
            }
        }
    }
}

/// <summary>
/// These tests wait for real programs. On a busy computer that can take too long, so they run by themselves.
/// </summary>
[CollectionDefinition("Shells", DisableParallelization = true)]
public sealed class ShellTestGroup;

/// <summary>
/// These run a real shell, without settings of the user's own, so the results are the same on
/// every computer. On Windows that is the Command Prompt, and on other systems it is sh.
/// </summary>
[Collection("Shells")]
public sealed class ShellConnectionTests
{
    private const string OnlyOnWindows = "This tests the console of Windows, so it only runs there.";
    private const string OnlyOnMac = "Windows has no sh and stty. The tests with Windows in their name cover this there.";

    private static readonly ShellConnectionSize TestSize = new(Columns: 91, Rows: 23);

    /// <summary>Checks again and again until something is true, or gives up after twenty seconds.</summary>
    private static async Task<bool> WaitUntil(Func<bool> isDone)
    {
        var time = Stopwatch.StartNew();
        while (time.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (isDone())
            {
                return true;
            }
            await Task.Delay(20);
        }
        return isDone();
    }

    private static string LastPart(string text)
    {
        const int length = 300;
        return text.Length > length ? text[^length..] : text;
    }

    private static string TestFolder() => Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

    private static ShellConnection StartShell(ShellRecorder recorder, string? folder = null)
    {
        if (OperatingSystem.IsWindows())
        {
            string commandPrompt = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            // /d leaves out commands that the user may have set up to run first.
            return StartWindowsShell(recorder, new ShellProgram(commandPrompt, ["/d"], "Command Prompt"), folder);
        }
        var variables = new Dictionary<string, string>
        {
            ["PATH"] = "/usr/bin:/bin", ["TERM"] = "xterm-256color", ["HOME"] = "/var/empty"
        };
        return new ShellConnection(
            new ShellProgram("/bin/sh", [], "sh"), folder ?? TestFolder(), variables, TestSize, recorder.Add, recorder.End);
    }

    private static ShellConnection StartWindowsShell(ShellRecorder recorder, ShellProgram program, string? folder = null)
    {
        return new ShellConnection(
            program, folder ?? TestFolder(), ToolFinder.Shared.Environment, TestSize, recorder.Add, recorder.End);
    }

    private static ShellProgram WindowsPowerShell()
    {
        string path = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return new ShellProgram(path, ["-NoLogo", "-NoProfile"], "Windows PowerShell");
    }

    private static void Type(ShellConnection shell, string line)
    {
        shell.Send(Encoding.UTF8.GetBytes(line + (OperatingSystem.IsWindows() ? "\r" : "\n")));
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // MARK: Every system

    [Fact]
    public async Task ReportsTheExitCodeAfterAllOutput()
    {
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        // The command itself shows up in the output too, so only the sum proves that it ran.
        Type(shell, OperatingSystem.IsWindows() ? "set /a 40+2" : "echo $((40 + 2))");
        Type(shell, "exit 7");

        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.Equal(7, recorder.ExitCode);
        Assert.Contains("42", recorder.PlainText);
        await Task.Delay(200);
        Assert.False(recorder.GotOutputAfterEnd);

        // The shell is gone, and none of these may cause trouble.
        shell.Send([1]);
        shell.Resize(new ShellConnectionSize(10, 10));
        shell.Stop();
        Assert.False(shell.IsRunningProgram);
    }

    /// <summary>Starting a shell while the app was busy with other things used to hang now and then.</summary>
    [Fact]
    public async Task ManyShellsCanStartAtOnce()
    {
        // Each one has a console of its own on Windows, which takes more time and memory.
        int numberOfShells = OperatingSystem.IsWindows() ? 20 : 60;
        List<Task<string>> outputs = [];
        for (int i = 0; i < numberOfShells; i++)
        {
            outputs.Add(Task.Run(async () =>
            {
                var recorder = new ShellRecorder();
                ShellConnection shell = StartShell(recorder);
                Type(shell, OperatingSystem.IsWindows() ? "set /a 40+2" : "echo $((40 + 2))");
                Type(shell, "exit");
                await WaitUntil(() => recorder.ExitCode is not null);
                return recorder.PlainText;
            }));
        }
        foreach (string output in await Task.WhenAll(outputs))
        {
            Assert.Contains("42", output);
        }
    }

    /// <summary>Control-C only works when the shell really owns its terminal.</summary>
    [Fact]
    public async Task ControlCStopsAProgram()
    {
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        Type(shell, OperatingSystem.IsWindows() ? "set /a 40+2" : "echo $((40 + 2))");
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains("42")));
        Assert.True(await WaitUntil(() => !shell.IsRunningProgram));

        Type(shell, OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60");
        Assert.True(await WaitUntil(() => shell.IsRunningProgram));
        if (OperatingSystem.IsWindows())
        {
            // A program that has only begun to start does not get the message yet.
            Assert.True(await WaitUntil(() => recorder.PlainText.Contains("TTL=")), recorder.PlainText);
        }
        const byte controlC = 3;
        shell.Send([controlC]);
        Assert.True(await WaitUntil(() => !shell.IsRunningProgram), recorder.PlainText);
        Assert.Null(recorder.ExitCode);

        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
    }

    [Fact]
    public async Task KeepsAllOutputAndLargeInput()
    {
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        if (OperatingSystem.IsWindows())
        {
            Type(shell, "for /l %i in (1,1,3000) do @echo %i");
            Type(shell, "echo fini^shed");
            Type(shell, "exit");
        }
        else
        {
            Type(shell, "seq 1 50000; echo finished; exit");
        }
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null), $"Last output: {LastPart(recorder.PlainText)}");
        string output = recorder.PlainText;
        Assert.Contains("finished", output);
        if (OperatingSystem.IsWindows())
        {
            // The console may move to a line instead of printing a line end. The last number is in the command too.
            Assert.Matches(@"\b1\b", output);
            Assert.Matches(@"\b1234\b", output);
            Assert.Matches(@"\b2999\b", output);
            return;
        }
        Assert.Contains("\r\n50000\r\nfinished", output);
    }

    [Fact]
    public async Task PrintsTextInOtherLanguages()
    {
        string folder = Path.Combine(TestFolder(), "crosscode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "text.txt"), "Grüße 你好\n");
            var recorder = new ShellRecorder();
            ShellConnection shell = StartShell(recorder, folder);
            if (OperatingSystem.IsWindows())
            {
                // The Command Prompt reads files in an old encoding until it is told not to.
                Type(shell, "chcp 65001");
            }
            Type(shell, OperatingSystem.IsWindows() ? "type text.txt" : "cat text.txt");
            Type(shell, "exit");
            Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
            Assert.Contains("Grüße", recorder.PlainText);
            Assert.Contains("你好", recorder.PlainText);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ExplainsAMissingFolder()
    {
        string folder = Path.Combine(TestFolder(), "no", "such", "folder");
        var error = Assert.Throws<CrosscodeError>(() => StartShell(new ShellRecorder(), folder));
        Assert.Contains(folder, error.Message);
    }

    [Fact]
    public void ExplainsAMissingShell()
    {
        var program = new ShellProgram(Path.Combine(TestFolder(), "no-such-shell.exe"), [], "Nothing");
        var error = Assert.Throws<CrosscodeError>(() => new ShellConnection(
            program, TestFolder(), ToolFinder.Shared.Environment, TestSize, _ => { }, _ => { }));
        Assert.Contains("no-such-shell.exe", error.Message);
    }

    [Fact]
    public void FindsShells()
    {
        ValueList<ShellProgram> shells = ShellConnection.AvailableShells();
        Assert.Equal(shells[0], ShellConnection.UserShell());
        foreach (ShellProgram shell in shells)
        {
            Assert.True(File.Exists(shell.Path), shell.Path);
            Assert.NotEqual("", shell.Name);
        }
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(shells, shell => shell.Name == "Command Prompt");
        }
    }

    // MARK: What Windows gets

    [Fact]
    public void SortsVariablesForWindows()
    {
        var variables = new Dictionary<string, string>
        {
            ["beta"] = "2", ["Path"] = "old", ["ALPHA"] = "1", ["PATH"] = "new", ["empty"] = ""
        };
        string block = WindowsShellTerminal.EnvironmentBlock(variables);
        Assert.Equal("ALPHA=1\0beta=2\0empty=\0Path=new\0\0", block);
        Assert.Equal("\0\0", WindowsShellTerminal.EnvironmentBlock(new Dictionary<string, string>()));
    }

    [Fact]
    public void PutsQuotesOnlyWhereTheyAreNeeded()
    {
        var program = new ShellProgram(@"C:\Program Files\Git\bin\bash.exe", ["-l", "two words"], "Git Bash");
        Assert.Equal(
            "\"C:\\Program Files\\Git\\bin\\bash.exe\" -l \"two words\"", WindowsShellTerminal.CommandLine(program));
    }

    // MARK: Only Windows

    [Fact]
    public async Task RunsCommandsInTheFolderOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        string folder = Path.Combine(TestFolder(), "crosscode-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            var recorder = new ShellRecorder();
            ShellConnection shell = StartWindowsShell(recorder, WindowsPowerShell(), folder);
            Type(shell, "\"folder=$(Split-Path -Leaf (Get-Location))\"; exit 7");
            Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
            Assert.Equal(7, recorder.ExitCode);
            Assert.Contains("folder=" + Path.GetFileName(folder), recorder.PlainText);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Control-C has to work before the shell has run anything. On a Mac, only the Swift app can
    /// start a shell that way, so this runs on Windows.
    /// </summary>
    [Fact]
    public async Task ControlCWorksAtTheFirstPrompt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains('>')));
        shell.Send("unfinished"u8.ToArray());
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains("unfinished")));

        const byte controlC = 3;
        shell.Send([controlC]);
        // A second prompt appears, and the unfinished text is not part of the next command.
        Assert.True(await WaitUntil(() => recorder.PlainText.Split('>').Length >= 3));
        Type(shell, "set /a 40+2");
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains("42")));
        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
    }

    [Fact]
    public async Task TellsTheShellAboutANewSizeOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        const string printSize = "\"size=$([Console]::WindowHeight) $([Console]::WindowWidth).\"";
        var recorder = new ShellRecorder();
        ShellConnection shell = StartWindowsShell(recorder, WindowsPowerShell());
        Type(shell, printSize);
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains("size=23 91.")));

        shell.Resize(new ShellConnectionSize(Columns: 70, Rows: 10));
        Type(shell, printSize + "; exit");
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.Contains("size=10 70.", recorder.PlainText);
    }

    [Fact]
    public async Task StoppingEndsTheProgramThatIsRunningOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        // A shell inside the shell, with a program that would run for another minute.
        Type(shell, "powershell -NoProfile -Command \"'id=' + $PID + '.'; Start-Sleep 61\"");
        Assert.True(await WaitUntil(() => Regex.IsMatch(recorder.PlainText, @"id=\d+\.") && shell.IsRunningProgram));
        int programId = int.Parse(Regex.Match(recorder.PlainText, @"id=(\d+)\.").Groups[1].Value);
        Assert.True(IsRunning(programId));

        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.True(await WaitUntil(() => !IsRunning(programId)));
    }

    /// <summary>Some programs do not end when their window is closed.</summary>
    [Fact]
    public async Task StoppingEndsHiddenProgramsTooOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartWindowsShell(recorder, WindowsPowerShell());
        Type(shell, "$p = Start-Process ping '-n 61 127.0.0.1' -WindowStyle Hidden -PassThru; \"id=$($p.Id).\"");
        Assert.True(await WaitUntil(() => Regex.IsMatch(recorder.PlainText, @"id=\d+\.")));
        int programId = int.Parse(Regex.Match(recorder.PlainText, @"id=(\d+)\.").Groups[1].Value);
        Assert.True(IsRunning(programId));

        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.True(await WaitUntil(() => !IsRunning(programId)));
    }

    [Fact]
    public async Task ClearsTheScreenOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        Assert.SkipUnless(GhosttyLibrary.IsAvailable, "There is no Ghostty library for this computer in the folder Native.");
        foreach (ShellProgram program in ShellConnection.AvailableShells())
        {
            var engine = new TerminalEngine(new TerminalGeometry(TestSize.Columns, TestSize.Rows, 10, 20));
            var shell = new ShellConnection(
                program, TestFolder(), ToolFinder.Shared.Environment, TestSize, engine.Receive, _ => { });
            engine.OnReply = shell.Send;

            Type(shell, "echo marker");
            Assert.True(await WaitUntil(() => ScreenText(engine).Contains("marker")), program.Name);
            await Task.Delay(500);
            await shell.ClearScreen();
            engine.ClearScrolledLines();
            Assert.True(await WaitUntil(() => !ScreenText(engine).Contains("marker")), program.Name);
            shell.Stop();
        }
    }

    private static string ScreenText(TerminalEngine engine)
    {
        var text = new StringBuilder();
        foreach (TerminalRow row in engine.Screen().Rows)
        {
            text.AppendJoin("", row.Cells.Select(cell => cell.Text)).Append('\n');
        }
        return text.ToString();
    }

    [Fact]
    public async Task KnowsWhetherGitBashRunsAProgramOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        ShellProgram? gitBash = ShellConnection.AvailableShells().FirstOrDefault(shell => shell.Name == "Git Bash");
        Assert.SkipWhen(gitBash is null, "Git for Windows is not installed.");
        var recorder = new ShellRecorder();
        ShellConnection shell = StartWindowsShell(recorder, gitBash);
        Type(shell, "echo $((40 + 2))");
        Assert.True(await WaitUntil(() => recorder.PlainText.Contains("42")));
        Assert.True(await WaitUntil(() => !shell.IsRunningProgram));
        Type(shell, "sleep 60");
        Assert.True(await WaitUntil(() => shell.IsRunningProgram));
        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
    }

    // MARK: Only Mac and Linux

    [Fact]
    public async Task RunsCommandsInTheFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyOnMac);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder, "/private/tmp");
        Type(shell, "echo folder=$(pwd); echo size=$(stty size); exit 7");

        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.Equal(7, recorder.ExitCode);
        Assert.Contains("folder=/private/tmp", recorder.Text);
        Assert.Contains("size=23 91", recorder.Text);
    }

    [Fact]
    public async Task TellsTheShellAboutANewSize()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyOnMac);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        shell.Resize(new ShellConnectionSize(Columns: 40, Rows: 10));
        Type(shell, "echo size=$(stty size); exit");

        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.Contains("size=10 40", recorder.Text);
    }

    [Fact]
    public async Task StoppingEndsTheProgramThatIsRunning()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyOnMac);
        var recorder = new ShellRecorder();
        ShellConnection shell = StartShell(recorder);
        Type(shell, "sh -c 'echo id=$$.; exec sleep 61'");
        Assert.True(await WaitUntil(() => Regex.IsMatch(recorder.Text, @"id=\d+\.") && shell.IsRunningProgram));
        int programId = int.Parse(Regex.Match(recorder.Text, @"id=(\d+)\.").Groups[1].Value);

        shell.Stop();
        Assert.True(await WaitUntil(() => recorder.ExitCode is not null));
        Assert.True(await WaitUntil(() => !IsRunning(programId)));
    }
}

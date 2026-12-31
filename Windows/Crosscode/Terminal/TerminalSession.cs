using System.Text;

namespace Crosscode;

/// <summary>
/// One terminal: a shell, and what it has printed. It lives longer than the view that
/// shows it, so programs keep running while the user looks at something else.
/// </summary>
public sealed class TerminalSession : Observable
{
    private readonly IReadOnlyDictionary<string, string> variables;
    /// <summary>Text to show instead of a real shell, for screenshots.</summary>
    private readonly string? sampleOutput;
    private ShellConnection? shell;
    private TerminalGeometry? geometry;
    private TerminalColors? colors;

    public TerminalSession(string folder, IReadOnlyDictionary<string, string> variables, string? sampleOutput = null)
    {
        Folder = folder;
        this.variables = variables;
        this.sampleOutput = sampleOutput;
    }

    public string Folder { get; }

    /// <summary>The title that the running program chose. Empty when it chose none.</summary>
    public string ProgramTitle { get => Get(field); private set => Set(ref field, value); } = "";

    public bool HasEnded { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Why the shell could not start.</summary>
    public string? Problem { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Changes when the shell starts again, so that the view connects to the new screen.</summary>
    public int StartCount { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Null until the terminal is on screen for the first time.</summary>
    public TerminalEngine? Engine { get; private set; }

    /// <summary>The view on screen, which draws again when this is called.</summary>
    public Action? OnChange { get; set; }

    // MARK: Starting and stopping

    /// <summary>
    /// The view calls this whenever its size changes. The shell starts the first time,
    /// because only then is it known how many letters fit on a line.
    /// </summary>
    public void Show(TerminalGeometry newGeometry, TerminalColors newColors)
    {
        colors = newColors;
        if (Engine is null)
        {
            geometry = newGeometry;
            // After a problem, only the user's button tries again.
            if (Problem is null)
            {
                Start();
            }
            return;
        }
        Engine.SetColors(newColors);
        if (newGeometry != geometry)
        {
            geometry = newGeometry;
            Engine.Resize(newGeometry);
            shell?.Resize(new ShellConnectionSize(newGeometry.Columns, newGeometry.Rows));
        }
    }

    public void Restart()
    {
        Stop();
        Engine = null;
        Start();
    }

    public void Stop()
    {
        shell?.Stop();
        shell = null;
    }

    private void Start()
    {
        if (geometry is null || colors is null)
        {
            return;
        }
        Problem = null;
        HasEnded = false;
        ProgramTitle = "";
        StartCount += 1;
        try
        {
            var newEngine = new TerminalEngine(geometry);
            newEngine.SetColors(colors);
            Engine = newEngine;
            if (sampleOutput is not null)
            {
                newEngine.Receive(Encoding.UTF8.GetBytes(sampleOutput));
            }
            else
            {
                shell = StartShell(newEngine, geometry);
            }
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            Problem = error.Message;
            HasEnded = true;
        }
    }

    private ShellConnection StartShell(TerminalEngine engine, TerminalGeometry size)
    {
        int number = StartCount;
        ShellProgram program = ChosenShell();
        // A busy program can print thousands of times per second. One request to draw is
        // enough until the window's thread gets to it.
        var drawRequest = new DrawRequest(() => OnChange?.Invoke());
        engine.OnChange = drawRequest.Make;
        engine.OnTitleChange = title => WindowThread.Post(() => SetTitle(ReadableTitle(title, program), number));

        var newShell = new ShellConnection(
            program, Folder, MakeEnvironment(program), new ShellConnectionSize(size.Columns, size.Rows),
            onOutput: engine.Receive,
            onEnd: _ => WindowThread.Post(() => ShellDidEnd(number)));
        engine.OnReply = newShell.Send;
        return newShell;
    }

    /// <summary>The shell from the settings, or the best one when there is no choice or it is gone.</summary>
    private static ShellProgram ChosenShell()
    {
        string chosenPath = AppSettings.TerminalShell;
        ValueList<ShellProgram> programs = ShellConnection.AvailableShells();
        foreach (ShellProgram program in programs)
        {
            if (program.Path.Equals(chosenPath, StringComparison.OrdinalIgnoreCase))
            {
                return program;
            }
        }
        return programs[0];
    }

    /// <summary>The numbers tell apart a shell that ended late from the one that replaced it.</summary>
    private void ShellDidEnd(int number)
    {
        if (number == StartCount)
        {
            shell = null;
            HasEnded = true;
            OnChange?.Invoke();
        }
    }

    private void SetTitle(string title, int number)
    {
        if (number == StartCount)
        {
            ProgramTitle = title;
        }
    }

    /// <summary>
    /// Windows uses the path of the shell as the title until a program chooses one, and adds the
    /// running command to it, as in "C:\Windows\System32\cmd.exe - npm test". The path means nothing to the user.
    /// </summary>
    private static string ReadableTitle(string title, ShellProgram program)
    {
        int pathStart = title.IndexOf(program.Path, StringComparison.OrdinalIgnoreCase);
        if (pathStart < 0)
        {
            return title;
        }
        string rest = title[(pathStart + program.Path.Length)..];
        return rest.TrimStart(' ', '-');
    }

    private Dictionary<string, string> MakeEnvironment(ShellProgram program)
    {
        var environment = new Dictionary<string, string>(
            ToolFinder.Shared.Environment, StringComparer.OrdinalIgnoreCase);
        // Agents get this so that git never waits for a password. Here the user can type it.
        environment.Remove("GIT_TERMINAL_PROMPT");
        // Programs look at these to find out which colors and keys they can use.
        environment["COLORTERM"] = "truecolor";
        environment["TERM_PROGRAM"] = "Crosscode";
        if (program.StartsRealShell)
        {
            // Only Git Bash and its programs know this one. Others on Windows can get confused by it.
            environment["TERM"] = "xterm-256color";
        }
        foreach ((string name, string value) in variables)
        {
            environment[name] = value;
        }
        return environment;
    }

    // MARK: Input

    public bool IsRunningProgram => shell?.IsRunningProgram == true;

    /// <summary>Sends what the user typed. The terminal goes back to the newest line, like all terminals do.</summary>
    public void Type(byte[] data)
    {
        if (data.Length == 0)
        {
            return;
        }
        Engine?.ClearSelection();
        Engine?.ScrollToBottom();
        shell?.Send(data);
    }

    /// <summary>Sends something the user did not type, such as a mouse movement.</summary>
    public void Send(byte[] data) => shell?.Send(data);

    public TerminalEnginePasteResult Paste(string text, bool isAllowedToRunCommands)
    {
        if (Engine is null || HasEnded)
        {
            return TerminalEnginePasteResult.Failed;
        }
        TerminalEnginePasteResult result = Engine.Paste(text, isAllowedToRunCommands);
        if (result == TerminalEnginePasteResult.Pasted)
        {
            Engine.ScrollToBottom();
        }
        return result;
    }

    /// <summary>Empties the screen, and forgets the lines that scrolled away.</summary>
    public async Task Clear()
    {
        TerminalEngine? clearedEngine = Engine;
        if (shell is null)
        {
            clearedEngine?.Clear();
            return;
        }
        // Windows keeps its own copy of the screen, so the shell has to do the clearing.
        await shell.ClearScreen();
        clearedEngine?.ClearScrolledLines();
    }
}

/// <summary>Asks for one drawing at a time, however often it is told that something changed.</summary>
internal sealed class DrawRequest(Action draw)
{
    private readonly Lock changeLock = new();
    private bool isWaiting;

    /// <summary>Can be called from any thread.</summary>
    public void Make()
    {
        lock (changeLock)
        {
            if (isWaiting)
            {
                return;
            }
            isWaiting = true;
        }
        WindowThread.Post(() =>
        {
            lock (changeLock)
            {
                isWaiting = false;
            }
            draw();
        });
    }
}

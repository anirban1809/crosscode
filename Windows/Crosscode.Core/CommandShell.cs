namespace Crosscode.Core;

/// <summary>Runs a command line that the user wrote or agreed to, such as "npm test".</summary>
public static class CommandShell
{
    internal static string WindowsShell => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    public static CommandRequest Request(
        string command, string folder, IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CommandRequest("/bin/sh", ["-c", command], folder) { ExtraEnvironment = extraEnvironment ?? NoVariables };
        }
        // cmd.exe has its own rules for quotes: with /s, it removes the first and the last one
        // and leaves everything in between as the user wrote it.
        return new CommandRequest(WindowsShell, [], folder)
        {
            WindowsCommandLine = $"/d /s /c \"{command}\"",
            ExtraEnvironment = extraEnvironment ?? NoVariables
        };
    }

    /// <summary>
    /// The same, but errors and normal output come together, in the order they were printed.
    /// This counts for the whole line, such as "npm run build &amp;&amp; npm test".
    /// </summary>
    public static CommandRequest RequestWithErrorsInOutput(
        string command, string folder, IReadOnlyDictionary<string, string> extraEnvironment)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Request($"{{ {command}\n}} 2>&1", folder, extraEnvironment);
        }
        // One cmd.exe joins the output, and a second one inside it runs the command. The command goes
        // through a variable, because signs such as a bracket in it could end the line of the first one.
        // "/v:on" makes !name! mean the variable, and cmd.exe does not look for signs in its value.
        const string variableName = "CROSSCODE_COMMAND";
        Dictionary<string, string> variables = new(extraEnvironment) { [variableName] = JoinLines(command) };
        return new CommandRequest(WindowsShell, [], folder)
        {
            WindowsCommandLine = $"/v:on /d /s /c \"\"{WindowsShell}\" /v:off /d /s /c \"!{variableName}!\" 2>&1\"",
            ExtraEnvironment = variables
        };
    }

    /// <summary>
    /// The shell of Windows only runs the first line of a command. With "&amp;" in between, it runs all of them.
    /// </summary>
    internal static string JoinLines(string command)
    {
        IEnumerable<string> lines = command.Lines().Where(line => !string.IsNullOrWhiteSpace(line));
        return string.Join(" & ", lines.Select(line => line.Trim()));
    }

    /// <summary>For the install commands of the agents, which their makers write for PowerShell.</summary>
    public static CommandRequest PowerShellRequest(
        string script, string folder, IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        string program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        string encodedScript = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        string[] arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encodedScript];
        return new CommandRequest(program, arguments, folder) { ExtraEnvironment = extraEnvironment ?? NoVariables };
    }

    private static readonly Dictionary<string, string> NoVariables = [];
}

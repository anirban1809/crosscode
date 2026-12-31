namespace Crosscode.Core.Tests;

/// <summary>
/// Check commands that work in cmd.exe on Windows, and in the shell of other systems.
/// </summary>
internal static class TestCommands
{
    public const string Succeed = "exit 0";
    public const string Fail = "exit 1";

    /// <summary>Succeeds when the file is in the folder where the command runs.</summary>
    public static string HasFile(string name)
    {
        return OperatingSystem.IsWindows() ? $"if not exist \"{name}\" exit 1" : $"test -f \"{name}\"";
    }

    /// <summary>Prints the value of a variable, and then ends with this exit code.</summary>
    public static string PrintVariable(string name, int exitCode)
    {
        return OperatingSystem.IsWindows() ? $"echo %{name}%& exit {exitCode}" : $"echo ${name}; exit {exitCode}";
    }

    /// <summary>Prints the first text as normal output, and the second one as an error.</summary>
    public static string PrintWithError(string text, string error)
    {
        return OperatingSystem.IsWindows() ? $"echo {text}& echo {error}>&2" : $"echo {text}; echo {error} >&2";
    }
}

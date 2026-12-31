namespace Crosscode.Core;

/// <summary>
/// Puts the errors of a program and its normal output together, in the order in which it wrote them.
/// Both can then be shown while the program runs.
/// </summary>
internal static class MergedOutput
{
    public static CommandRequest Of(CommandRequest request)
    {
        if (!OperatingSystem.IsWindows())
        {
            // "exec" replaces the shell with the program, so that stopping it leaves nothing running.
            return request with
            {
                Program = "/bin/sh",
                Arguments = ["-c", "exec \"$0\" \"$@\" 2>&1", request.Program, .. request.Arguments]
            };
        }
        // cmd.exe stays open next to the program. CommandRunner stops both.
        List<string> parts = [ProgramStart.Quote(request.Program)];
        foreach (string argument in request.Arguments)
        {
            parts.Add(ProgramStart.Quote(argument));
        }
        string command = string.Join(" ", parts) + " 2>&1";
        return CommandShell.Request(command, request.Folder, request.ExtraEnvironment) with { Input = request.Input };
    }
}

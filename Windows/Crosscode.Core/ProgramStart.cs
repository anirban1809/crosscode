using System.Diagnostics;
using System.Text;

namespace Crosscode.Core;

/// <summary>
/// Works out how to start a program with its arguments.
///
/// On Windows, programs installed with npm are .cmd files. Those run in cmd.exe, which reads
/// characters such as &amp; and % in an argument as commands. A message from the user could
/// then run something. So this starts Node.js with the real script where it can, and
/// otherwise protects each special character.
/// </summary>
internal static class ProgramStart
{
    private const string SpecialCharacters = "()[]%!^\"`<>&|;, *?";

    public static void Fill(ProcessStartInfo start, string program, IReadOnlyList<string> arguments)
    {
        string ending = Path.GetExtension(program).ToLowerInvariant();
        bool isBatchFile = OperatingSystem.IsWindows() && ending is ".cmd" or ".bat";
        if (!isBatchFile)
        {
            start.FileName = program;
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
            return;
        }

        string? target = FindNpmTarget(program);
        if (target is not null && Path.GetExtension(target).ToLowerInvariant() == ".exe")
        {
            Fill(start, target, arguments);
            return;
        }
        string? node = ToolFinder.FindProgram(Path.GetDirectoryName(program)!, "node") ?? ToolFinder.Shared.PathOf("node");
        if (target is not null && node is not null)
        {
            Fill(start, node, [target, .. arguments]);
            return;
        }

        start.FileName = CommandShell.WindowsShell;
        var line = new StringBuilder(EscapeForShell("\"" + program + "\""));
        foreach (string argument in arguments)
        {
            if (IsPlain(argument))
            {
                line.Append(' ').Append(argument);
                continue;
            }
            // The .cmd file hands its arguments on, so cmd.exe reads them twice.
            line.Append(' ').Append(EscapeForShell(EscapeForShell(Quote(argument))));
        }
        start.Arguments = $"/d /s /c \"{line}\"";
    }

    /// <summary>
    /// The script or program that an npm .cmd file starts. Null for other .cmd files.
    /// Example of the line it looks for: "%_prog%"  "%dp0%\node_modules\@openai\codex\bin\codex.js" %*
    /// </summary>
    internal static string? FindNpmTarget(string commandFile)
    {
        const string folderMark = "\"%dp0%\\";
        const string argumentsMark = "\" ";
        string folder = Path.GetDirectoryName(commandFile)!;
        foreach (string line in File.ReadAllText(commandFile).Lines())
        {
            int start = line.LastIndexOf(folderMark, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || !line.TrimEnd().EndsWith("%*"))
            {
                continue;
            }
            int pathStart = start + folderMark.Length;
            int end = line.IndexOf(argumentsMark, pathStart, StringComparison.Ordinal);
            if (end < 0)
            {
                continue;
            }
            string relativePath = line[pathStart..end].Replace('\\', Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(Path.Combine(folder, relativePath));
            bool canStart = Path.GetExtension(target).ToLowerInvariant() is ".js" or ".cjs" or ".mjs" or ".exe" or "";
            if (canStart && File.Exists(target))
            {
                return target;
            }
        }
        return null;
    }

    /// <summary>Puts quotes around an argument, in the form that Windows programs read.</summary>
    internal static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes += 1;
                continue;
            }
            // Backslashes only have a special meaning right before a quote.
            quoted.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            quoted.Append(character);
        }
        quoted.Append('\\', backslashes * 2);
        return quoted.Append('"').ToString();
    }

    /// <summary>
    /// True for an argument that cmd.exe can only read in one way, such as "install" or "--verbose".
    /// It stays as it is, because a .cmd file that compares its arguments would see the added signs.
    /// </summary>
    private static bool IsPlain(string argument)
    {
        const string plainSigns = "-_./\\:@+";
        return argument.Length > 0
            && argument.All(character => char.IsAsciiLetterOrDigit(character) || plainSigns.Contains(character));
    }

    /// <summary>cmd.exe reads a character after ^ as normal text.</summary>
    private static string EscapeForShell(string text)
    {
        var escaped = new StringBuilder();
        foreach (char character in text)
        {
            if (character is '\r' or '\n')
            {
                // A new line would end the command, and nothing can protect it.
                escaped.Append(' ');
                continue;
            }
            if (SpecialCharacters.Contains(character))
            {
                escaped.Append('^');
            }
            escaped.Append(character);
        }
        return escaped.ToString();
    }
}

using System.Diagnostics;
using System.Text;

namespace Crosscode.Core;

/// <summary>
/// A command from plugin.json, as a list of words. The first word is the program.
///
/// The user agrees to the exact command before the plugin can run it. A script can only fill in
/// the blanks, such as "{version}" in ["git", "log", "{version}..HEAD"].
/// </summary>
internal static class PluginCommand
{
    /// <summary>
    /// These run their words as code, or start the program that their words name. A blank could then
    /// become any other command. Without the numbers at the end, such as in "python3".
    /// </summary>
    private static readonly HashSet<string> ProgramsThatRunCode = [
        "sh", "bash", "zsh", "dash", "ksh", "fish", "env", "xargs", "eval", "sudo", "ssh", "awk", "sed",
        "python", "node", "deno", "bun", "ruby", "perl", "php", "osascript", "swift",
        // Shells and script programs of Windows
        "cmd", "command", "powershell", "powershell_ise", "pwsh", "wscript", "cscript", "mshta", "wmic", "msbuild",
        "py", "pyw", "pythonw", "rubyw", "wperl", "gawk", "busybox", "nu", "git-bash", "git-cmd",
        // Linux inside Windows. Each installed system also has a program of its own.
        "wsl", "wslg", "ubuntu", "debian", "kali", "opensuse", "fedora", "archlinux",
        // Programs of Windows that start other programs, or load code from a file
        "start", "call", "conhost", "openconsole", "wt", "windowsterminal", "forfiles", "explorer", "rundll", "regsvr",
        "regasm", "regsvcs", "installutil", "msiexec", "schtasks", "at", "sc", "runas", "pcalua", "cmstp", "odbcconf",
        "mavinject", "scriptrunner", "msdt", "hh", "control", "mmc", "bitsadmin", "certutil", "winrs", "psexec",
        "reg", "netsh", "ftp"
    ];

    private static readonly string[] ProgramEndings = [
        ".exe", ".com", ".cmd", ".bat", ".ps1", ".vbs", ".js", ".msc", ".cpl"
    ];

    /// <summary>Null when the command can be used.</summary>
    public static string? FindProblem(ValueList<string> words)
    {
        if (words.IsEmpty || words[0] == "")
        {
            return "is empty.";
        }
        string program = words[0];
        // Windows reads "C:tool" and "folder\tool" as paths too.
        if (program.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            return "has to start with the name of a program, not with a path.";
        }
        if (Blanks(program).Count > 0)
        {
            return "can't have a blank as its program.";
        }
        if (!IsPlainName(program))
        {
            return "has a program with unusual characters in its name.";
        }
        bool hasBlanks = words.Any(word => Blanks(word).Count > 0);
        if (hasBlanks && RunsCode(program))
        {
            return $"can't have blanks, because {program} would run their text as code.";
        }
        return null;
    }

    /// <summary>
    /// Windows has other names for some programs, and those would get around the list above:
    /// "POWERS~1" is a short name for a longer one, and a dot or space at the end does not count.
    /// </summary>
    private static bool IsPlainName(string program)
    {
        bool hasPlainCharacters = program.All(
            character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '+');
        return hasPlainCharacters && !program.StartsWith('.') && !program.EndsWith('.');
    }

    /// <summary>Examples: "CMD.exe", "python3.12" and "wsl" run code. "git" does not.</summary>
    internal static bool RunsCode(string program)
    {
        string name = program.ToLowerInvariant();
        foreach (string ending in ProgramEndings)
        {
            if (name.EndsWith(ending, StringComparison.Ordinal))
            {
                name = name[..^ending.Length];
                break;
            }
        }
        string nameWithoutVersion = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.', '-');
        return ProgramsThatRunCode.Contains(name) || ProgramsThatRunCode.Contains(nameWithoutVersion);
    }

    /// <summary>The names between braces. Example: "{start}..{end}" gives "start" and "end".</summary>
    public static List<string> Blanks(string word)
    {
        List<string> names = [];
        foreach (string part in word.Split('{').Skip(1))
        {
            int end = part.IndexOf('}');
            if (end <= 0)
            {
                continue;
            }
            string name = part[..end];
            if (name.All(char.IsLetterOrDigit))
            {
                names.Add(name);
            }
        }
        return names;
    }

    /// <summary>Puts the values in the blanks. Each word stays one word, whatever is in the value.</summary>
    public static ValueList<string> Fill(ValueList<string> words, IReadOnlyDictionary<string, string> values)
    {
        return words.Select(word => FillWord(word, values)).ToValueList();
    }

    private static string FillWord(string word, IReadOnlyDictionary<string, string> values)
    {
        var filledWord = new StringBuilder();
        string rest = word;
        foreach (string name in Blanks(word))
        {
            string blank = "{" + name + "}";
            int position = rest.IndexOf(blank, StringComparison.Ordinal);
            if (position < 0 || !values.TryGetValue(name, out string? value))
            {
                throw new CrosscodeError($"The command needs a value for \"{name}\".");
            }
            if (value.Contains('\0'))
            {
                // The system would read this as the end of all words.
                throw new CrosscodeError($"The value for \"{name}\" has a character that a command can't have.");
            }
            filledWord.Append(rest[..position]).Append(value);
            rest = rest[(position + blank.Length)..];
        }
        filledWord.Append(rest);

        string result = filledWord.ToString();
        // A value such as "--output=file" would otherwise change what the command does.
        if (StartsWithDash(result) && !StartsWithDash(word))
        {
            throw new CrosscodeError($"The value for \"{word}\" can't start with a dash.");
        }
        return result;
    }

    /// <summary>
    /// Older programs on Windows can't read every character. Windows then gives them the nearest one
    /// that they know, and turns all kinds of dashes into the normal one.
    /// </summary>
    private static bool StartsWithDash(string word)
    {
        const string dashes = "-\u2010\u2011\u2012\u2013\u2014\u2015\u2212\uFE58\uFE63\uFF0D";
        return word.Length > 0 && dashes.Contains(word[0]);
    }

    /// <summary>The command as the user would type it.</summary>
    public static string Describe(ValueList<string> words)
    {
        return string.Join(" ", words.Select(word => word.Contains(' ') ? $"\"{word}\"" : word));
    }

    // MARK: Windows

    /// <summary>
    /// Refuses values that mean something else to a program on Windows than on a Mac.
    /// "words" is the command from plugin.json, and "filledWords" the same command with its values.
    /// </summary>
    public static void CheckForWindows(ValueList<string> words, ValueList<string> filledWords, string programPath)
    {
        string systemFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        CheckForWindows(
            words, filledWords, isPartOfWindows: PathTools.IsInside(programPath, systemFolder),
            usesShell: UsesShell(programPath));
    }

    internal static void CheckForWindows(
        ValueList<string> words, ValueList<string> filledWords, bool isPartOfWindows, bool usesShell)
    {
        // The wide quote is here because Windows gives older programs a normal quote instead.
        const string quotes = "\"\uFF02";
        const string charactersOfTheShell = "%!&|<>^()\r\n";

        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i];
            string filledWord = filledWords[i];
            if (word == filledWord)
            {
                continue;
            }
            // The programs of Windows have options such as "/delete".
            if (isPartOfWindows && filledWord.StartsWith('/') && !word.StartsWith('/'))
            {
                throw new CrosscodeError($"The value for \"{word}\" can't start with a slash.");
            }
            if (filledWord.Contains('\uFF02'))
            {
                throw new CrosscodeError($"The value for \"{word}\" can't have the character \uFF02 in it.");
            }
            // A .cmd file can hand its words to the shell again, and nothing protects them the second time.
            if (usesShell && filledWord.IndexOfAny((quotes + charactersOfTheShell).ToCharArray()) >= 0)
            {
                throw new CrosscodeError(
                    $"The value for \"{word}\" can't have quotes, line breaks or any of these in it: "
                    + "% ! & | < > ^ ( )");
            }
        }
    }

    /// <summary>True for a .cmd or .bat file that only the shell of Windows can run.</summary>
    private static bool UsesShell(string programPath)
    {
        var start = new ProcessStartInfo();
        ProgramStart.Fill(start, programPath, []);
        return start.FileName == CommandShell.WindowsShell;
    }
}

using System.Collections;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Crosscode.Core;

/// <summary>
/// Finds command line programs.
///
/// Windows gives an app the search path that was set when the app started. An installer that
/// runs later adds its folder to the user's settings, so this reads them again when asked.
/// </summary>
public sealed class ToolFinder
{
    public static readonly ToolFinder Shared = new();

    private const string UserSettingsKey = @"HKEY_CURRENT_USER\Environment";
    private const string ComputerSettingsKey =
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    /// <summary>
    /// The endings of programs that Crosscode can start, best one first. Programs installed
    /// with npm only have a small .cmd file, which starts Node.js.
    /// </summary>
    private static readonly string[] ProgramEndings = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat"] : [""];

    private readonly Lock changeLock = new();
    private List<string> folders = [];
    private IReadOnlyDictionary<string, string> environment = new Dictionary<string, string>();

    private ToolFinder()
    {
        Refresh();
    }

    /// <summary>The variables that every program gets.</summary>
    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            lock (changeLock)
            {
                return environment;
            }
        }
    }

    /// <summary>Reads the search path again. Call this after something was installed.</summary>
    public void Refresh()
    {
        List<string> newFolders = FindFolders();

        // Windows does not care about upper and lower case in the names of variables.
        StringComparer nameComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var variables = new Dictionary<string, string>(nameComparer);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = (string?)entry.Value ?? "";
        }
        AddNewVariables(variables);
        variables["PATH"] = string.Join(Path.PathSeparator, newFolders);
        // Never let git wait for a password that nobody can type.
        variables["GIT_TERMINAL_PROMPT"] = "0";
        // These tell Claude Code it is running inside another Claude Code session.
        variables.Remove("CLAUDECODE");
        variables.Remove("CLAUDE_CODE_ENTRYPOINT");

        lock (changeLock)
        {
            folders = newFolders;
            environment = variables;
        }
    }

    /// <summary>Adds what installers have set since the app started, such as JAVA_HOME.</summary>
    private static void AddNewVariables(Dictionary<string, string> variables)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        // The settings of the user come before those of the computer.
        foreach (EnvironmentVariableTarget owner in (EnvironmentVariableTarget[])
            [EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine])
        {
            foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables(owner))
            {
                variables.TryAdd((string)entry.Key, (string?)entry.Value ?? "");
            }
        }
    }

    /// <summary>The full path of a program such as "git". Null when it is not on this computer.</summary>
    public string? PathOf(string program)
    {
        List<string> foldersToSearch;
        lock (changeLock)
        {
            foldersToSearch = folders;
        }
        foreach (string folder in foldersToSearch)
        {
            if (FindProgram(folder, program) is { } path)
            {
                return path;
            }
        }
        return null;
    }

    /// <summary>The program with this name in one folder. Null when it is not there.</summary>
    public static string? FindProgram(string folder, string program)
    {
        foreach (string ending in ProgramEndings)
        {
            string candidate = Path.Combine(folder, program + ending);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static List<string> FindFolders()
    {
        List<string> candidates = [];
        candidates.AddRange(SplitPath(System.Environment.GetEnvironmentVariable("PATH")));
        if (OperatingSystem.IsWindows())
        {
            candidates.AddRange(SplitPath(Registry.GetValue(UserSettingsKey, "Path", "") as string));
            candidates.AddRange(SplitPath(Registry.GetValue(ComputerSettingsKey, "Path", "") as string));
        }
        candidates.AddRange(CommonFolders());

        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var knownFolders = new HashSet<string>(pathComparer);
        List<string> result = [];
        foreach (string folder in candidates)
        {
            // A relative folder would find programs inside the project that is open.
            if (Path.IsPathFullyQualified(folder) && knownFolders.Add(folder))
            {
                result.Add(folder);
            }
        }
        return MoveStoreFolderToEnd(result);
    }

    /// <summary>
    /// Windows has a "python" in this folder that only opens the Microsoft Store. It must not hide a real one.
    /// </summary>
    internal static List<string> MoveStoreFolderToEnd(List<string> folders)
    {
        bool IsStoreFolder(string folder) => folder.TrimEnd('\\')
            .EndsWith(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase);
        return [.. folders.Where(folder => !IsStoreFolder(folder)), .. folders.Where(IsStoreFolder)];
    }

    private static List<string> SplitPath(string? path)
    {
        List<string> parts = [];
        foreach (string part in (path ?? "").Split(Path.PathSeparator))
        {
            // The settings can hold variables, such as %USERPROFILE%\bin, and quotes.
            string folder = System.Environment.ExpandEnvironmentVariables(part.Trim().Trim('"'));
            if (folder.Length > 1)
            {
                parts.Add(folder);
            }
        }
        return parts;
    }

    /// <summary>Where installers put programs. They are searched even when the search path misses them.</summary>
    private static List<string> CommonFolders()
    {
        string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        List<string> common = [
            Path.Combine(home, ".local", "bin"), Path.Combine(home, ".opencode", "bin"),
            Path.Combine(home, ".cargo", "bin"), Path.Combine(home, "go", "bin")
        ];
        if (!OperatingSystem.IsWindows())
        {
            common.AddRange(["/opt/homebrew/bin", "/usr/local/bin", "/usr/local/go/bin", "/usr/bin", "/bin"]);
            return common;
        }
        string roaming = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
        string local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        string programs = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
        common.AddRange([
            Path.Combine(roaming, "npm"), Path.Combine(local, "Microsoft", "WinGet", "Links"),
            Path.Combine(programs, "nodejs"), Path.Combine(programs, "Git", "cmd"),
            Path.Combine(local, "Programs", "Git", "cmd"), Path.Combine(programs, "Go", "bin"),
            Path.Combine(programs, "LLVM", "bin"), Path.Combine(programs, "Kiro-Cli")
        ]);
        return common;
    }
}

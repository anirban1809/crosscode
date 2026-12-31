namespace Crosscode.Core;

/// <summary>
/// Tells full paths and paths inside a project apart. Agents and language servers on Windows
/// write full paths as C:\work\app or as C:/work/app.
/// </summary>
public static class FilePaths
{
    /// <summary>
    /// True for a path from the top of a disk or a network, such as C:\work\app or /etc/hosts.
    /// The code view uses such a path for a file outside the project.
    /// </summary>
    public static bool IsFullPath(string path)
    {
        return path.StartsWith('/') || path.StartsWith('\\') || StartsWithDrive(path);
    }

    /// <summary>True for C:\work and C:/work. "C:work" means something else to Windows.</summary>
    public static bool StartsWithDrive(string path)
    {
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
    }

    /// <summary>True for \\server\folder. Looking at such a path can connect to another computer.</summary>
    internal static bool IsNetworkPath(string path)
    {
        return path.Length >= 2 && path[0] is '/' or '\\' && path[1] is '/' or '\\';
    }

    /// <summary>One way to write a full path of Windows: C:\work\app, also for c:/work/app.</summary>
    internal static string WithWindowsSeparators(string path)
    {
        string windowsPath = path.Replace('/', '\\');
        return StartsWithDrive(windowsPath) ? char.ToUpperInvariant(windowsPath[0]) + windowsPath[1..] : windowsPath;
    }

    /// <summary>The full path of a file that is inside a folder. Paths inside a project always use "/".</summary>
    internal static string InFolder(string folder, string path)
    {
        return Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
    }
}

namespace Crosscode.Core;

/// <summary>Small helpers for the paths of files and folders.</summary>
internal static class PathTools
{
    /// <summary>Windows does not care about upper and lower case in a path.</summary>
    public static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Links can lead to each other in a circle. Nobody needs more of them than this.</summary>
    private const int MaxLinksInPath = 40;

    /// <summary>
    /// The name of a file or folder. Agents on Windows write paths with "\" or "/", so both count.
    /// </summary>
    public static string LastPart(string path)
    {
        string trimmedPath = path.TrimEnd('/', '\\');
        int lastSeparator = trimmedPath.LastIndexOfAny(['/', '\\']);
        return trimmedPath[(lastSeparator + 1)..];
    }

    /// <summary>
    /// True when the path is somewhere below the folder. A path that goes back out with ".."
    /// is not, and neither is a folder whose name only starts the same.
    /// </summary>
    public static bool IsInside(string path, string parentFolder)
    {
        // Without a separator at the end, the folder itself does not count as something below it.
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentFolder));
        // Windows leaves some unusual paths, such as \\?\C:\a\..\b, exactly as they are.
        bool canStillGoBack = fullPath.Split('/', '\\').Contains("..");
        // Only the top of a disk already ends with a separator.
        bool isWholeDisk = Path.EndsInDirectorySeparator(fullParent);
        string start = isWholeDisk ? fullParent : fullParent + Path.DirectorySeparatorChar;
        return !canStillGoBack && fullPath.StartsWith(start, Comparison);
    }

    public static bool IsSameOrInside(string path, string parentFolder)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentFolder));
        return string.Equals(fullPath, fullParent, Comparison) || IsInside(path, parentFolder);
    }

    /// <summary>
    /// The place that a path really leads to, when it or a folder above it is a link.
    /// Also works for a file that does not exist yet.
    /// </summary>
    public static string ResolveLinks(string path) => ResolveLinks(path, MaxLinksInPath);

    private static string ResolveLinks(string path, int linksLeft)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? parent = Path.GetDirectoryName(fullPath);
        if (parent is null)
        {
            // This is the top of the disk.
            return fullPath;
        }
        string resolvedPath = Path.Combine(ResolveLinks(parent, linksLeft), Path.GetFileName(fullPath));
        FileSystemInfo? target;
        try
        {
            target = Directory.ResolveLinkTarget(resolvedPath, returnFinalTarget: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // It does not exist, or can't be read. Then the path itself is all there is to go by.
            return resolvedPath;
        }
        if (target is null || linksLeft == 0)
        {
            return resolvedPath;
        }
        // The place that a link leads to can be below another link.
        return ResolveLinks(target.FullName, linksLeft - 1);
    }

    /// <summary>
    /// Deletes a folder with everything in it. Does nothing when it is not there.
    /// Git marks its own files as read-only, and Windows refuses to delete those.
    /// </summary>
    public static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }
        // Only the link itself goes away then. The files behind it belong to someone else.
        bool isLink = File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);
        if (OperatingSystem.IsWindows() && !isLink)
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                // Never follow a link out of the folder.
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (string file in Directory.EnumerateFiles(folder, "*", options))
            {
                FileAttributes attributes = File.GetAttributes(file);
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }
        }
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// Writes a file so that it is either the old one or the complete new one, even when
    /// the computer stops halfway.
    /// </summary>
    public static void WriteWholeFile(string file, byte[] data)
    {
        string temporaryFile = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryFile, data);
            File.Move(temporaryFile, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryFile);
            throw;
        }
    }
}

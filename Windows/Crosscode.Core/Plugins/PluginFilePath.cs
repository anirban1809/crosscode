namespace Crosscode.Core;

/// <summary>
/// Checks the paths that a plugin asks for. Windows has many ways to write the path of a file, and
/// some of them lead out of the project. So only the plain form is allowed: names with "/" in between.
/// </summary>
public static class PluginFilePath
{
    /// <summary>
    /// "\" separates folders, just like "/". ":" is part of a disk ("C:file"), or of a hidden second text
    /// in a file ("notes.txt:more"). Windows does not allow the others in a name.
    /// </summary>
    private const string RefusedCharacters = "\\:*?\"<>|";

    /// <summary>
    /// True for a path such as "src/app.ts". False for a full path, one with "..", and the special
    /// forms of Windows. This only looks at the text, not at the disk.
    /// </summary>
    public static bool IsPlain(string path)
    {
        // A path that starts with "/" has an empty first name.
        return path.Split('/').All(IsPlainName);
    }

    private static bool IsPlainName(string name)
    {
        if (name == "" || name.Any(character => char.IsControl(character) || RefusedCharacters.Contains(character)))
        {
            return false;
        }
        // Windows leaves these out at the end of a name. This also refuses "." and "..".
        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return false;
        }
        // "nul.txt" is the same device as "nul".
        string nameWithoutEnding = name.Split('.')[0].TrimEnd(' ');
        return !PluginManifest.IsDeviceName(nameWithoutEnding);
    }

    /// <summary>
    /// Throws when the file is not in the project: when it is not there, or when a link leads
    /// to a place outside.
    /// </summary>
    internal static void CheckIsInProject(string folder, string path)
    {
        if (!IsPlain(path))
        {
            throw new CrosscodeError($"{path} is not a file of this project.");
        }
        string file = FilePaths.InFolder(folder, path);
        if (!Path.Exists(file))
        {
            throw new CrosscodeError($"{path} is not there any more.");
        }
        if (!IsBelow(FolderLinks.RealPathOf(folder), FolderLinks.RealPathOf(file)))
        {
            throw new CrosscodeError($"{path} is a link to a file outside the project.");
        }
    }

    /// <summary>
    /// Both paths come from the system, which always writes them in the same way. So upper and lower case
    /// count: Windows can have folders in which "Shop" and "shop" are different.
    /// </summary>
    private static bool IsBelow(string realFolder, string realFile)
    {
        // A project can be a whole disk, and only then the path already ends with a separator.
        string start = realFolder.TrimEnd(Path.DirectorySeparatorChar);
        return realFile.StartsWith(start + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

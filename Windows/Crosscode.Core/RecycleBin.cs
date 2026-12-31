using System.Runtime.InteropServices;

namespace Crosscode.Core;

/// <summary>Deletes files in a way that the user can undo.</summary>
internal static class RecycleBin
{
    /// <summary>
    /// Returns the new place of the file or folder.
    /// Null on Windows, which does not tell the place. The user can put it back from the Recycle Bin.
    /// </summary>
    internal static string? Move(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            MoveOnWindows(path);
            return null;
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return MoveIntoFolder(path, Path.Combine(home, ".Trash"));
    }

    internal static string MoveIntoFolder(string path, string bin)
    {
        Directory.CreateDirectory(bin);
        string place = Path.Combine(bin, Path.GetFileName(path));
        if (FolderLinks.IsTaken(place))
        {
            place += " " + Guid.NewGuid();
        }
        if (Directory.Exists(path))
        {
            Directory.Move(path, place);
        }
        else
        {
            File.Move(path, place);
        }
        return place;
    }

    private static void MoveOnWindows(string path)
    {
        var operation = new FileOperation
        {
            Kind = DeleteFiles,
            // The list of paths ends with an empty one.
            Paths = Path.GetFullPath(path) + "\0\0",
            Flags = CanUndo | DoesNotAsk | ShowsNoProgress | ShowsNoErrors | AsksBeforeDeletingForever
        };
        int errorCode = SHFileOperation(ref operation);
        if (errorCode != 0 || operation.WasStopped)
        {
            throw new CrosscodeError(
                $"Windows could not move {path} to the Recycle Bin. Close other apps that use it, then try again.");
        }
    }

    // The names of these numbers in the documentation of Windows are in the comments.
    private const uint DeleteFiles = 3; // FO_DELETE
    private const ushort CanUndo = 0x0040; // FOF_ALLOWUNDO
    private const ushort DoesNotAsk = 0x0010; // FOF_NOCONFIRMATION
    private const ushort ShowsNoProgress = 0x0004; // FOF_SILENT
    private const ushort ShowsNoErrors = 0x0400; // FOF_NOERRORUI
    /// <summary>Some drives, such as those of a network, have no Recycle Bin.</summary>
    private const ushort AsksBeforeDeletingForever = 0x4000; // FOF_WANTNUKEWARNING

    /// <summary>SHFILEOPSTRUCTW in the documentation of Windows.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Kind;
        public string Paths;
        public string? Destination;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool WasStopped;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOperation operation);
}

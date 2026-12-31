using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Crosscode.Core;

/// <summary>
/// Links to folders, and where they lead to.
///
/// Windows has two kinds. A symbolic link can start from its own folder, but making one needs special
/// rights or the developer mode of Windows. Everyone can make a junction, but it always has a full path.
/// </summary>
internal static class FolderLinks
{
    internal static bool IsSamePath(string first, string second) => string.Equals(first, second, PathTools.Comparison);

    internal static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>True when something has this path, even if it is only a link that leads nowhere.</summary>
    internal static bool IsTaken(string path) => Path.Exists(path) || IsLink(path);

    /// <summary>
    /// The path without links in it, to use and to show. There can be many ways to write the path
    /// of one file, so compare this one. It also works for a file that does not exist.
    /// </summary>
    internal static string RealPathOf(string path)
    {
        return WithoutLongPathMark(PathTools.ResolveLinks(WithoutLongPathMark(path)));
    }

    /// <summary>
    /// Makes a link to a folder. With a short destination, the link starts from its own folder,
    /// so that it still works when both are moved together.
    /// </summary>
    internal static void Make(string link, string folder, string? shortDestination = null)
    {
        try
        {
            Directory.CreateSymbolicLink(link, shortDestination ?? folder);
        }
        catch (Exception error) when (
            OperatingSystem.IsWindows() && error is (IOException or UnauthorizedAccessException) && !IsTaken(link))
        {
            // The user may not make symbolic links on this computer.
            MakeJunction(link, folder);
        }
    }

    /// <summary>Removes only the link. What it leads to stays.</summary>
    internal static void Remove(string link)
    {
        bool isFolderOnWindows = OperatingSystem.IsWindows()
            && File.GetAttributes(link).HasFlag(FileAttributes.Directory);
        if (isFolderOnWindows)
        {
            Directory.Delete(link);
            return;
        }
        File.Delete(link);
    }

    /// <summary>
    /// Windows and some programs put a mark in front of a path, to allow very long ones.
    /// Example: "\\?\C:\code\shop" becomes "C:\code\shop".
    /// </summary>
    internal static string WithoutLongPathMark(string path)
    {
        const string networkMark = @"\\?\UNC\";
        const string mark = @"\\?\";
        if (path.StartsWith(networkMark, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[networkMark.Length..];
        }
        return path.StartsWith(mark, StringComparison.Ordinal) ? path[mark.Length..] : path;
    }

    // MARK: Junctions

    /// <summary>
    /// A junction is an empty folder with a note that leads to another folder. .NET can read such a note,
    /// but not write it. Its form is described under REPARSE_DATA_BUFFER in the documentation of Windows.
    /// </summary>
    private static void MakeJunction(string link, string folder)
    {
        Directory.CreateDirectory(link);
        try
        {
            byte[] note = JunctionNote(Path.GetFullPath(folder));
            using SafeFileHandle handle = CreateFile(
                link, WriteAccess, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
                OpensFolders | OpensLinkItself, IntPtr.Zero);
            bool worked = !handle.IsInvalid
                && DeviceIoControl(handle, SetLinkNote, note, note.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
            if (!worked)
            {
                string reason = Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError());
                throw new CrosscodeError($"Crosscode could not make a link to {folder}: {reason}");
            }
        }
        catch
        {
            // An empty folder would look like a skill without a file.
            Directory.Delete(link);
            throw;
        }
    }

    internal static byte[] JunctionNote(string folder)
    {
        // The first path is for Windows itself, which needs a mark in front. The second is to show to people.
        byte[] pathForWindows = Encoding.Unicode.GetBytes(@"\??\" + folder);
        byte[] pathToShow = Encoding.Unicode.GetBytes(folder);
        const int endMarkLength = 2;
        const int lengthOfFourNumbers = 8;
        int pathsLength = pathForWindows.Length + endMarkLength + pathToShow.Length + endMarkLength;

        using var note = new MemoryStream();
        using var writer = new BinaryWriter(note);
        writer.Write(JunctionTag);
        writer.Write((ushort)(lengthOfFourNumbers + pathsLength));
        writer.Write((ushort)0);
        // Where each path starts, and how long it is.
        writer.Write((ushort)0);
        writer.Write((ushort)pathForWindows.Length);
        writer.Write((ushort)(pathForWindows.Length + endMarkLength));
        writer.Write((ushort)pathToShow.Length);
        writer.Write(pathForWindows);
        writer.Write((ushort)0);
        writer.Write(pathToShow);
        writer.Write((ushort)0);
        writer.Flush();
        return note.ToArray();
    }

    // The names of these numbers in the documentation of Windows are in the comments.
    private const uint WriteAccess = 0x40000000; // GENERIC_WRITE
    private const uint OpensFolders = 0x02000000; // FILE_FLAG_BACKUP_SEMANTICS
    private const uint OpensLinkItself = 0x00200000; // FILE_FLAG_OPEN_REPARSE_POINT
    private const uint SetLinkNote = 0x000900A4; // FSCTL_SET_REPARSE_POINT
    private const uint JunctionTag = 0xA0000003; // IO_REPARSE_TAG_MOUNT_POINT

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, FileShare sharing, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint code, byte[] input, int inputLength, IntPtr output, int outputLength,
        out int returnedLength, IntPtr overlapped);
}

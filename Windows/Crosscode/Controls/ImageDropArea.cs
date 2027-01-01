using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using IDataObject = System.Windows.IDataObject;

namespace Crosscode;

/// <summary>Where the content of a dropped picture is.</summary>
public abstract record DroppedImageContent
{
    public sealed record File(string Path) : DroppedImageContent;
    public sealed record Data(byte[] Bytes) : DroppedImageContent;
}

/// <summary>A picture that the user dropped or pasted, before Crosscode has read it.</summary>
public sealed record DroppedImage(string Name, DroppedImageContent Content)
{
    /// <summary>Can take a moment for a large picture, so call it away from the window's thread.</summary>
    public DraftImage MakeDraft()
    {
        return Content switch
        {
            DroppedImageContent.File file => new DraftImage(Name, File.ReadAllBytes(file.Path)),
            DroppedImageContent.Data data => new DraftImage(Name, data.Bytes),
            _ => throw new InvalidOperationException("There is no other kind of content.")
        };
    }
}

/// <summary>
/// Lies in the same panel as the message box, and accepts files that the user drags onto that panel.
///
/// It looks at them before the panel's other views do. The text field in the message box would
/// otherwise refuse the files, because it only knows text.
/// </summary>
public sealed class ImageDropArea : View
{
    private readonly Action<bool> onHover;
    private readonly Action<IReadOnlyList<DroppedImage>> onDropImages;
    private readonly Action<IReadOnlyList<string>> onDropOtherFiles;
    private UIElement? panel;
    private bool isDraggingOver;

    /// <summary>What is dragged now, and whether Crosscode can use it. The pointer asks for this many times.</summary>
    private IDataObject? knownData;
    private bool isKnownDataUsable;

    /// <param name="onDropOtherFiles">Gets the paths of files that are not pictures.</param>
    public ImageDropArea(
        Action<bool> onHover, Action<IReadOnlyList<DroppedImage>> onDropImages,
        Action<IReadOnlyList<string>> onDropOtherFiles)
    {
        this.onHover = onHover;
        this.onDropImages = onDropImages;
        this.onDropOtherFiles = onDropOtherFiles;
        // Clicks go to the message box.
        IsHitTestVisible = false;
        Loaded += (_, _) => StartListening();
        Unloaded += (_, _) => StopListening();
    }

    private void StartListening()
    {
        StopListening();
        panel = VisualTreeHelper.GetParent(this) as UIElement;
        if (panel is null)
        {
            return;
        }
        panel.AllowDrop = true;
        panel.PreviewDragEnter += NoticeDrag;
        panel.PreviewDragOver += NoticeDrag;
        panel.PreviewDragLeave += NoticeLeaving;
        panel.PreviewDrop += AcceptDrop;
    }

    private void StopListening()
    {
        if (panel is null)
        {
            return;
        }
        panel.PreviewDragEnter -= NoticeDrag;
        panel.PreviewDragOver -= NoticeDrag;
        panel.PreviewDragLeave -= NoticeLeaving;
        panel.PreviewDrop -= AcceptDrop;
        panel = null;
    }

    // MARK: Dragging

    private void NoticeDrag(object sender, DragEventArgs drag)
    {
        if (!CanUse(drag.Data))
        {
            // Such as selected text, which the text field accepts itself.
            return;
        }
        drag.Effects = DragDropEffects.Copy;
        drag.Handled = true;
        isDraggingOver = true;
        onHover(true);
    }

    /// <summary>
    /// WPF also reports this when the pointer moves from one part of the panel to the next.
    /// Then it reports the next part right away, so this waits for that before it hides the hint.
    /// </summary>
    private void NoticeLeaving(object sender, DragEventArgs drag)
    {
        isDraggingOver = false;
        WindowThread.Post(() =>
        {
            if (!isDraggingOver)
            {
                onHover(false);
                knownData = null;
            }
        });
    }

    private void AcceptDrop(object sender, DragEventArgs drag)
    {
        if (!CanUse(drag.Data))
        {
            return;
        }
        drag.Effects = DragDropEffects.Copy;
        drag.Handled = true;
        isDraggingOver = false;
        knownData = null;
        onHover(false);
        DroppedContent.Accept(drag.Data, onDropImages, onDropOtherFiles);
    }

    private bool CanUse(IDataObject data)
    {
        if (!ReferenceEquals(data, knownData))
        {
            knownData = data;
            isKnownDataUsable = DroppedContent.CanUse(data);
        }
        return isKnownDataUsable;
    }
}

/// <summary>
/// Finds the pictures and files in something that was dropped or copied. Other apps offer them in
/// several ways: as files, as only a picture, or as a promise to make a file when somebody asks for it.
/// </summary>
internal static class DroppedContent
{
    private const string NameOfImageWithoutFile = "Picture";
    /// <summary>Browsers and Office use this name, and "image/png" is what some other apps use.</summary>
    private static readonly string[] PngFormats = ["PNG", "image/png"];
    private static readonly string[] BitmapFormats = ["Format17", DataFormats.Dib];

    /// <summary>
    /// The endings of picture files that Windows can read. SVG is not one of them, because that is
    /// a drawing written as text. Agents read it like code.
    /// </summary>
    private static readonly HashSet<string> ImageEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".webp",
        ".heic", ".heif", ".avif", ".ico", ".jxr", ".wdp", ".jxl"
    };

    public static bool IsImage(string path) => ImageEndings.Contains(Path.GetExtension(path));

    /// <summary>Whether there is something here for a message, other than text.</summary>
    public static bool CanUse(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) || HasPicture(data))
        {
            return true;
        }
        List<string> promisedNames = PromisedFiles.Names(data);
        // A link from a browser also promises a file. The text field uses its text.
        bool hasText = data.GetDataPresent(DataFormats.UnicodeText);
        return promisedNames.Any(IsImage) || (promisedNames.Count > 0 && !hasText);
    }

    /// <summary>
    /// The same for something that was copied. Office also copies a picture of the text that the user
    /// selected, and then the text is what the user wants.
    /// </summary>
    public static bool CanPaste(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            return true;
        }
        return !data.GetDataPresent(DataFormats.UnicodeText) && CanUse(data);
    }

    public static void Accept(
        IDataObject data, Action<IReadOnlyList<DroppedImage>> onImages, Action<IReadOnlyList<string>> onOtherFiles)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            AcceptFiles(files, onImages, onOtherFiles);
            return;
        }
        // A promised file comes first, because it has a name and is the original.
        List<DroppedImage> promisedImages = PromisedFiles.Read(data);
        if (promisedImages.Count > 0)
        {
            onImages(promisedImages);
            return;
        }
        if (ReadPicture(data) is { } picture)
        {
            onImages([new DroppedImage(NameOfImageWithoutFile, new DroppedImageContent.Data(picture))]);
            return;
        }
        System.Media.SystemSounds.Beep.Play();
    }

    /// <summary>Pictures are sent along with the message, and of other files only the path.</summary>
    public static void AcceptFiles(
        string[] files, Action<IReadOnlyList<DroppedImage>> onImages, Action<IReadOnlyList<string>> onOtherFiles)
    {
        List<DroppedImage> images = [];
        List<string> otherFiles = [];
        foreach (string file in files)
        {
            if (IsImage(file))
            {
                images.Add(new DroppedImage(Path.GetFileName(file), new DroppedImageContent.File(file)));
            }
            else
            {
                otherFiles.Add(file);
            }
        }
        if (images.Count > 0)
        {
            onImages(images);
        }
        if (otherFiles.Count > 0)
        {
            onOtherFiles(otherFiles);
        }
    }

    // MARK: Pictures without a file

    private static bool HasPicture(IDataObject data)
    {
        return PngFormats.Any(data.GetDataPresent) || BitmapFormats.Any(data.GetDataPresent)
            || data.GetDataPresent(DataFormats.Tiff);
    }

    private static byte[]? ReadPicture(IDataObject data)
    {
        foreach (string format in PngFormats)
        {
            if (ReadBytes(data, format) is { } png)
            {
                return png;
            }
        }
        if (ReadBytes(data, DataFormats.Tiff) is { } tiff)
        {
            return tiff;
        }
        foreach (string format in BitmapFormats)
        {
            if (ReadBytes(data, format) is { } bitmap && MakeBitmapFile(bitmap) is { } file)
            {
                return file;
            }
        }
        return null;
    }

    internal static byte[]? ReadBytes(IDataObject data, string format)
    {
        try
        {
            object? content = data.GetDataPresent(format) ? data.GetData(format) : null;
            if (content is byte[] { Length: > 0 } bytes)
            {
                return bytes;
            }
            if (content is not Stream stream)
            {
                return null;
            }
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.Length > 0 ? copy.ToArray() : null;
        }
        catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
        {
            // The other app no longer has it. There may be another format.
            return null;
        }
    }

    /// <summary>
    /// Windows copies a picture as a BMP file without its first 14 bytes. They say how long the file is,
    /// and where the pixels start: after the description and the list of colors.
    /// </summary>
    internal static byte[]? MakeBitmapFile(byte[] content)
    {
        const int fileHeaderLength = 14;
        const int shortDescriptionLength = 40;
        const int bitCountPlace = 14;
        const int compressionPlace = 16;
        const int colorCountPlace = 32;
        const int largestBitCountWithColorList = 8;
        const int bytesPerColor = 4;
        const int hasMasks = 3;
        const int hasMasksWithAlpha = 6;
        if (content.Length < shortDescriptionLength)
        {
            return null;
        }
        int descriptionLength = BinaryPrimitives.ReadInt32LittleEndian(content);
        int bitCount = BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan(bitCountPlace));
        int compression = BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(compressionPlace));
        int colorCount = BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(colorCountPlace));
        if (colorCount == 0 && bitCount <= largestBitCountWithColorList)
        {
            // Zero means as many as there can be.
            colorCount = 1 << bitCount;
        }
        int maskCount = 0;
        // Longer descriptions have the masks inside.
        if (descriptionLength == shortDescriptionLength)
        {
            maskCount = compression switch
            {
                hasMasks => 3,
                hasMasksWithAlpha => 4,
                _ => 0
            };
        }
        long pixelsStart = fileHeaderLength + (long)descriptionLength + (maskCount + (long)colorCount) * bytesPerColor;
        long fileLength = fileHeaderLength + (long)content.Length;
        if (descriptionLength < shortDescriptionLength || colorCount < 0 || pixelsStart >= fileLength)
        {
            return null;
        }

        var file = new byte[fileLength];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        const int lengthPlace = 2;
        const int pixelsStartPlace = 10;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(lengthPlace), (int)fileLength);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(pixelsStartPlace), (int)pixelsStart);
        content.CopyTo(file, fileHeaderLength);
        return file;
    }
}

/// <summary>
/// Files that do not exist yet. A picture from a web page or an attachment of an email is one:
/// the other app gives a list of names, and the content of each when it is asked for.
/// </summary>
internal static class PromisedFiles
{
    private const string ListFormat = "FileGroupDescriptorW";
    private const string ContentFormat = "FileContents";

    public static List<string> Names(IDataObject data)
    {
        // The list starts with a count. Each entry has a fixed length, and the name is at its end.
        const int countLength = 4;
        const int entryLength = 592;
        const int namePlace = 72;
        List<string> names = [];
        if (DroppedContent.ReadBytes(data, ListFormat) is not { Length: > countLength } list)
        {
            return names;
        }
        int count = BinaryPrimitives.ReadInt32LittleEndian(list);
        for (int i = 0; i < count; i++)
        {
            int start = countLength + i * entryLength;
            if (start + entryLength > list.Length)
            {
                break;
            }
            string name = Encoding.Unicode.GetString(list, start + namePlace, entryLength - namePlace);
            // The rest of the place for the name is filled with zeros.
            names.Add(name.Split('\0')[0]);
        }
        return names;
    }

    /// <summary>
    /// Reads all of them. Only possible during the drop, because the other app then takes them back.
    /// Leaves out a file that the other app could not make.
    /// </summary>
    public static List<DroppedImage> Read(IDataObject data)
    {
        List<DroppedImage> images = [];
        List<string> names = Names(data);
        for (int i = 0; i < names.Count; i++)
        {
            if (ReadContent(data, i) is { Length: > 0 } content)
            {
                images.Add(new DroppedImage(Path.GetFileName(names[i]), new DroppedImageContent.Data(content)));
            }
        }
        return images;
    }

    private static byte[]? ReadContent(IDataObject data, int index)
    {
        if (data is not System.Runtime.InteropServices.ComTypes.IDataObject source)
        {
            return null;
        }
        var format = new FORMATETC
        {
            cfFormat = unchecked((short)DataFormats.GetDataFormat(ContentFormat).Id),
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = index,
            tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
        };
        STGMEDIUM medium = default;
        try
        {
            source.GetData(ref format, out medium);
            return medium.tymed switch
            {
                TYMED.TYMED_ISTREAM => ReadStream(medium.unionmember),
                TYMED.TYMED_HGLOBAL => ReadMemory(medium.unionmember),
                _ => null
            };
        }
        catch (Exception error) when (error is ExternalException or ArgumentException or NotSupportedException
            or NotImplementedException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static byte[] ReadStream(IntPtr address)
    {
        const int partLength = 81_920;
        var stream = (IStream)Marshal.GetObjectForIUnknown(address);
        IntPtr readCountAddress = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            using var content = new MemoryStream();
            var part = new byte[partLength];
            while (true)
            {
                Marshal.WriteInt32(readCountAddress, 0);
                stream.Read(part, part.Length, readCountAddress);
                int readCount = Marshal.ReadInt32(readCountAddress);
                if (readCount == 0)
                {
                    return content.ToArray();
                }
                content.Write(part, 0, readCount);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(readCountAddress);
            Marshal.ReleaseComObject(stream);
        }
    }

    private static byte[]? ReadMemory(IntPtr handle)
    {
        IntPtr address = GlobalLock(handle);
        if (address == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var content = new byte[(int)GlobalSize(handle)];
            Marshal.Copy(address, content, 0, content.Length);
            return content;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(IntPtr handle);
}

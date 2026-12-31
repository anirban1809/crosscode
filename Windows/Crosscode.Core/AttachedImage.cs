namespace Crosscode.Core;

/// <summary>A picture that belongs to a message in a conversation.</summary>
/// <param name="Name">The name of the file that the user added, such as "login page.png".</param>
/// <param name="Path">
/// Crosscode's own copy, so the conversation stays complete when the user moves the original.
/// </param>
public sealed record AttachedImage(Guid Id, string Name, string Path, int Width, int Height);

/// <summary>A picture in a form that an agent can use.</summary>
public sealed record ConvertedPicture(byte[] Data, int Width, int Height);

/// <summary>
/// Changes the size and the kind of a picture. The app sets one at the start, because only
/// Windows itself can read all kinds of pictures. This can be called on any thread.
/// </summary>
public interface IPictureConverter
{
    /// <summary>
    /// Reads a picture of any kind that Windows knows, and makes a new file from its first image.
    ///
    /// The result is upright: a photo that is stored on its side is turned the way its note says.
    /// The longest side of the result is maxSidePixels, or less when the picture is smaller.
    /// A picture never gets larger, and keeps its shape.
    /// </summary>
    /// <param name="fileType">Only ever PNG or JPEG.</param>
    /// <param name="quality">From 0 to 1. Only counts for JPEG.</param>
    /// <returns>Null when this is not a picture that Windows can read. It never throws for that.</returns>
    ConvertedPicture? Convert(byte[] data, int maxSidePixels, ImageFileType fileType, double quality);
}

/// <summary>
/// A picture in the message box. It is only saved to disk when the user sends the message.
/// </summary>
public sealed record DraftImage
{
    /// <summary>
    /// Both agents refuse a request that is too large, so a message can't have more pictures than this.
    /// </summary>
    public const int MaxImagesPerMessage = 8;

    /// <summary>Agents make larger pictures smaller themselves, so sending more would only take longer.</summary>
    internal const int MaxSidePixels = 2_000;
    internal const int MaxFileBytes = 2_500_000;
    private const double PhotoQuality = 0.85;

    /// <summary>
    /// Null until the app sets it. Without it, only pictures that agents can use as they are work.
    /// </summary>
    public static IPictureConverter? PictureConverter { get; set; }

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; }
    public byte[] Data { get; init; }
    public ImageFileType FileType { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>
    /// Reads a picture of any kind that Windows knows. Makes it smaller, or turns it into
    /// a common kind of file, when an agent could not use it as it is.
    /// </summary>
    public DraftImage(string name, byte[] data)
    {
        Name = name;
        PictureHeader? header = PictureHeader.Read(data);
        if (header is not null && CanUseAsItIs(header, data))
        {
            Data = data;
            FileType = header.FileType;
            Width = header.Width;
            Height = header.Height;
            return;
        }

        // PNG keeps the text in a screenshot sharp. It gets too large for photos.
        ImageFileType fileType = ImageFileType.Png;
        ConvertedPicture? picture = PictureConverter?.Convert(data, MaxSidePixels, fileType, PhotoQuality);
        if (picture is null)
        {
            throw new CrosscodeError($"\"{name}\" is not a picture that Crosscode can read.");
        }
        if (picture.Data.Length > MaxFileBytes)
        {
            fileType = ImageFileType.Jpeg;
            picture = PictureConverter?.Convert(data, MaxSidePixels, fileType, PhotoQuality);
        }
        if (picture is null)
        {
            throw new CrosscodeError($"Crosscode could not prepare \"{name}\" for the agent.");
        }
        Data = picture.Data;
        FileType = fileType;
        Width = picture.Width;
        Height = picture.Height;
    }

    private static bool CanUseAsItIs(PictureHeader header, byte[] data)
    {
        bool isSmallEnough = Math.Max(header.Width, header.Height) <= MaxSidePixels && data.Length <= MaxFileBytes;
        // Photos can be stored on their side, with a note that says how to turn them. Agents may not read that note.
        return isSmallEnough && header.IsUpright;
    }
}

/// <summary>The kinds of picture files that both agents accept.</summary>
public enum ImageFileType
{
    Png,
    Jpeg,
    Gif,
    Webp
}

public static class ImageFileTypes
{
    public static readonly ValueList<ImageFileType> All =
        [ImageFileType.Png, ImageFileType.Jpeg, ImageFileType.Gif, ImageFileType.Webp];

    /// <summary>Also the ending of Crosscode's own files.</summary>
    public static string RawValue(this ImageFileType fileType) => fileType switch
    {
        ImageFileType.Png => "png",
        ImageFileType.Jpeg => "jpeg",
        ImageFileType.Gif => "gif",
        ImageFileType.Webp => "webp",
        _ => throw new ArgumentOutOfRangeException(nameof(fileType))
    };

    /// <summary>Null for all other names.</summary>
    internal static ImageFileType? FromRawValue(string name)
    {
        foreach (ImageFileType fileType in All)
        {
            if (fileType.RawValue() == name)
            {
                return fileType;
            }
        }
        return null;
    }

    /// <summary>The name that web services use.</summary>
    internal static string MediaType(this ImageFileType fileType) => "image/" + fileType.RawValue();
}

public sealed partial record Storage
{
    /// <summary>Pictures that the user sent to an agent.</summary>
    internal string ImagesFolder => Path.Combine(Folder, "images");

    public ValueList<AttachedImage> SaveImages(IReadOnlyList<DraftImage> drafts)
    {
        if (drafts.Count == 0)
        {
            return [];
        }
        Directory.CreateDirectory(ImagesFolder);
        List<AttachedImage> images = [];
        foreach (DraftImage draft in drafts)
        {
            string file = Path.Combine(ImagesFolder, $"{draft.Id}.{draft.FileType.RawValue()}");
            PathTools.WriteWholeFile(file, draft.Data);
            images.Add(new AttachedImage(draft.Id, draft.Name, file, draft.Width, draft.Height));
        }
        return images.ToValueList();
    }

    /// <summary>
    /// Turns pictures that were sent back into pictures for the message box.
    /// Leaves out pictures whose file is gone.
    /// </summary>
    public ValueList<DraftImage> ReadImages(IReadOnlyList<AttachedImage> images)
    {
        List<DraftImage> drafts = [];
        foreach (AttachedImage image in images)
        {
            try
            {
                drafts.Add(new DraftImage(image.Name, File.ReadAllBytes(image.Path)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CrosscodeError)
            {
                // The message can still be sent again without this picture.
            }
        }
        return drafts.ToValueList();
    }

    /// <summary>Removes Crosscode's copies of the pictures in a conversation.</summary>
    public void RemoveImages(IReadOnlyList<ChatItem> items)
    {
        foreach (ChatItem item in items)
        {
            if (item.Content is not ChatItemContent.Images images)
            {
                continue;
            }
            foreach (AttachedImage image in images.Pictures)
            {
                try
                {
                    File.Delete(image.Path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // The conversation is gone, so a copy that stays behind does no harm.
                }
            }
        }
    }
}

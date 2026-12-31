using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Crosscode;

/// <summary>
/// Changes the size and the kind of a picture with the part of Windows that knows all kinds of pictures.
/// Nothing here belongs to a window, so it works on any thread.
/// </summary>
public sealed class PictureConverter : IPictureConverter
{
    private const double DotsPerInch = 96;
    private const int BytesPerPixel = 4;
    private const int Upright = 1;

    /// <summary>
    /// How Windows calls the kind of file that iPhones make. It turns these pictures while reading them,
    /// but still gives the note that says how to turn them.
    /// </summary>
    private static readonly Guid HeifFiles = new("e1e62521-6787-405b-a339-500715b5763f");

    /// <summary>The places where the different kinds of files keep the note about turning the picture.</summary>
    private static readonly string[] OrientationQueries =
    [
        "System.Photo.Orientation", "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}", "/eXIf/{ushort=274}"
    ];

    public ConvertedPicture? Convert(byte[] data, int maxSidePixels, ImageFileType fileType, double quality)
    {
        try
        {
            return ConvertReadable(data, maxSidePixels, fileType, quality);
        }
        catch (Exception error) when (IsAboutThePicture(error))
        {
            // The caller tells the user that this is not a picture that Crosscode can read.
            return null;
        }
    }

    /// <summary>
    /// Windows has no single kind of error for a file that it can't read. It depends on where the reading stops.
    /// </summary>
    private static bool IsAboutThePicture(Exception error)
    {
        return error is NotSupportedException or IOException or FormatException or ArgumentException
            or InvalidOperationException or ArithmeticException or UnauthorizedAccessException
            or ExternalException or OutOfMemoryException;
    }

    private static ConvertedPicture ConvertReadable(
        byte[] data, int maxSidePixels, ImageFileType fileType, double quality)
    {
        using var stream = new MemoryStream(data);
        BitmapDecoder decoder = BitmapDecoder.Create(
            stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapFrame frame = decoder.Frames[0];
        int orientation = decoder.CodecInfo?.ContainerFormat == HeifFiles ? Upright : ReadOrientation(frame);

        // Colors that are already mixed with their transparency don't get dark edges when the picture is made smaller.
        BitmapSource picture = new FormatConvertedBitmap(UseStandardColors(frame), PixelFormats.Pbgra32, null, 0);
        picture = MakeSmaller(picture, maxSidePixels);
        picture = MakeUpright(picture, orientation);

        BitmapEncoder encoder = MakeEncoder(fileType, quality);
        // JPEG has no transparency.
        BitmapSource result = fileType == ImageFileType.Jpeg
            ? PutOnWhite(picture)
            : new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        encoder.Frames.Add(BitmapFrame.Create(result));
        using var file = new MemoryStream();
        encoder.Save(file);
        return new ConvertedPicture(file.ToArray(), result.PixelWidth, result.PixelHeight);
    }

    private static BitmapEncoder MakeEncoder(ImageFileType fileType, double quality)
    {
        if (fileType == ImageFileType.Jpeg)
        {
            const int bestQuality = 100;
            int level = (int)Math.Round(quality * bestQuality);
            return new JpegBitmapEncoder { QualityLevel = Math.Clamp(level, 1, bestQuality) };
        }
        return new PngBitmapEncoder();
    }

    /// <summary>
    /// Photos can have their own meaning of each color, which a file says in its color profile.
    /// The new file has none, so the colors have to be the ones that every program expects.
    /// </summary>
    private static BitmapSource UseStandardColors(BitmapFrame frame)
    {
        try
        {
            if (frame.ColorContexts is not { Count: > 0 } profiles)
            {
                return frame;
            }
            var standardColors = new ColorContext(PixelFormats.Bgra32);
            var converted = new ColorConvertedBitmap(frame, profiles[0], standardColors, PixelFormats.Bgra32);
            // Reads one pixel, because a profile that can't be used is only noticed then.
            converted.CopyPixels(new Int32Rect(0, 0, 1, 1), new byte[BytesPerPixel], BytesPerPixel, 0);
            return converted;
        }
        catch (Exception error) when (IsAboutThePicture(error))
        {
            // Slightly different colors are better than no picture.
            return frame;
        }
    }

    private static BitmapSource MakeSmaller(BitmapSource picture, int maxSidePixels)
    {
        int longestSide = Math.Max(picture.PixelWidth, picture.PixelHeight);
        if (longestSide <= maxSidePixels)
        {
            return picture;
        }
        double scale = (double)maxSidePixels / longestSide;
        // A very long and thin picture still needs one pixel in its other direction.
        double scaleX = Math.Max(scale, 1.0 / picture.PixelWidth);
        double scaleY = Math.Max(scale, 1.0 / picture.PixelHeight);
        return new TransformedBitmap(picture, new ScaleTransform(scaleX, scaleY));
    }

    // MARK: Turning

    private static int ReadOrientation(BitmapFrame frame)
    {
        if (frame.Metadata is not BitmapMetadata notes)
        {
            return Upright;
        }
        foreach (string query in OrientationQueries)
        {
            try
            {
                if (notes.GetQuery(query) is ushort orientation)
                {
                    return orientation;
                }
            }
            catch (Exception error) when (IsAboutThePicture(error))
            {
                // This kind of file has no such place. The next one may fit.
            }
        }
        return Upright;
    }

    /// <summary>
    /// The numbers are the ones that cameras write. Those from 5 on are on their side, and
    /// 2, 4, 5 and 7 are also mirrored.
    /// </summary>
    private static BitmapSource MakeUpright(BitmapSource picture, int orientation)
    {
        double angle = orientation switch
        {
            3 or 4 => 180,
            5 or 6 => 90,
            7 or 8 => 270,
            _ => 0
        };
        bool isMirrored = orientation is 2 or 4 or 5 or 7;
        BitmapSource result = picture;
        if (angle != 0)
        {
            result = new TransformedBitmap(result, new RotateTransform(angle));
        }
        if (isMirrored)
        {
            result = new TransformedBitmap(result, new ScaleTransform(-1, 1));
        }
        return result;
    }

    // MARK: Transparency

    /// <summary>Puts the picture on a white page, which is what see-through pictures are mostly made for.</summary>
    private static BitmapSource PutOnWhite(BitmapSource picture)
    {
        const int white = 255;
        const int alphaPlace = 3;
        int rowLength = picture.PixelWidth * BytesPerPixel;
        var pixels = new byte[rowLength * picture.PixelHeight];
        picture.CopyPixels(pixels, rowLength, 0);
        for (int i = 0; i < pixels.Length; i += BytesPerPixel)
        {
            int missingPart = white - pixels[i + alphaPlace];
            for (int color = 0; color < alphaPlace; color++)
            {
                pixels[i + color] = (byte)Math.Min(pixels[i + color] + missingPart, white);
            }
        }
        // The fourth byte of each pixel has no meaning in this format.
        return BitmapSource.Create(
            picture.PixelWidth, picture.PixelHeight, DotsPerInch, DotsPerInch,
            PixelFormats.Bgr32, null, pixels, rowLength);
    }
}

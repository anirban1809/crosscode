using System.Buffers.Binary;

namespace Crosscode.Core;

/// <summary>
/// What the first part of a picture file says about it. This only knows the kinds of files that
/// agents accept, because all other kinds have to be converted anyway.
/// </summary>
/// <param name="Orientation">
/// How to turn the picture to see it upright, as a number from 1 to 8. 1 means that it already is.
/// </param>
internal sealed record PictureHeader(ImageFileType FileType, int Width, int Height, int Orientation)
{
    private const int UprightOrientation = 1;

    public bool IsUpright => Orientation == UprightOrientation;

    /// <summary>Null when this is another kind of file, or when it is damaged.</summary>
    public static PictureHeader? Read(ReadOnlySpan<byte> data)
    {
        PictureHeader? header = null;
        try
        {
            if (data.StartsWith((byte[])[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
            {
                header = ReadPng(data);
            }
            else if (data.StartsWith((byte[])[0xFF, 0xD8, 0xFF]))
            {
                header = ReadJpeg(data);
            }
            else if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
            {
                int width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
                int height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
                header = new PictureHeader(ImageFileType.Gif, width, height, UprightOrientation);
            }
            else if (data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8))
            {
                header = ReadWebp(data);
            }
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // The file ends in the middle of its own description.
            return null;
        }
        bool hasSize = header is not null && header.Width > 0 && header.Height > 0;
        return hasSize ? header : null;
    }

    /// <summary>A PNG file is a row of parts: a length, a name of 4 letters, the content and a checksum.</summary>
    private static PictureHeader? ReadPng(ReadOnlySpan<byte> data)
    {
        const int firstPart = 8;
        const int lengthOfNumber = 4;
        const int lengthAroundContent = 12;
        int width = 0;
        int height = 0;
        int orientation = UprightOrientation;
        int position = firstPart;
        while (position + lengthAroundContent <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            ReadOnlySpan<byte> name = data.Slice(position + lengthOfNumber, 4);
            ReadOnlySpan<byte> content = data[(position + 8)..];
            if (length > content.Length)
            {
                break;
            }
            content = content[..(int)length];
            if (name.SequenceEqual("IHDR"u8))
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(content);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(content[lengthOfNumber..]);
            }
            else if (name.SequenceEqual("eXIf"u8))
            {
                orientation = ReadOrientation(content);
            }
            position += lengthAroundContent + (int)length;
        }
        return new PictureHeader(ImageFileType.Png, width, height, orientation);
    }

    /// <summary>
    /// A JPEG file is also a row of parts. Each one starts with the byte FF, a byte that says what it is,
    /// and its length. The size is in one of the parts that describe a frame.
    /// </summary>
    private static PictureHeader? ReadJpeg(ReadOnlySpan<byte> data)
    {
        const int partStart = 0xFF;
        const int notesPart = 0xE1;
        const int pictureDataPart = 0xDA;
        ReadOnlySpan<byte> notesName = "Exif\0\0"u8;
        int orientation = UprightOrientation;
        int position = 2;
        while (data[position] == partStart)
        {
            int kind = data[position + 1];
            if (kind == partStart)
            {
                // Any number of these can stand before a part.
                position += 1;
                continue;
            }
            if (kind == pictureDataPart)
            {
                return null;
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
            ReadOnlySpan<byte> content = data.Slice(position + 4, length - 2);
            if (kind == notesPart && content.StartsWith(notesName))
            {
                orientation = ReadOrientation(content[notesName.Length..]);
            }
            // C0 to CF describe a frame, except for these three.
            bool isFrame = kind is >= 0xC0 and <= 0xCF && kind is not (0xC4 or 0xC8 or 0xCC);
            if (isFrame)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(content[1..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(content[3..]);
                return new PictureHeader(ImageFileType.Jpeg, width, height, orientation);
            }
            position += 2 + length;
        }
        return null;
    }

    /// <summary>
    /// A WebP file has parts with a name of 4 letters, a length and the content. There are three ways
    /// to store the picture, and each one writes the size in its own way.
    /// </summary>
    private static PictureHeader? ReadWebp(ReadOnlySpan<byte> data)
    {
        const int firstPart = 12;
        const int lengthBeforeContent = 8;
        const int sizeMask = 0x3FFF;
        int width = 0;
        int height = 0;
        int orientation = UprightOrientation;
        int position = firstPart;
        while (position + lengthBeforeContent <= data.Length)
        {
            ReadOnlySpan<byte> name = data.Slice(position, 4);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            ReadOnlySpan<byte> content = data[(position + lengthBeforeContent)..];
            bool hasNoSizeYet = width == 0;
            if (name.SequenceEqual("VP8X"u8))
            {
                // Both numbers are one less than the real size, and 3 bytes long.
                width = 1 + content[4] + (content[5] << 8) + (content[6] << 16);
                height = 1 + content[7] + (content[8] << 8) + (content[9] << 16);
            }
            else if (name.SequenceEqual("VP8 "u8) && hasNoSizeYet)
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(content[6..]) & sizeMask;
                height = BinaryPrimitives.ReadUInt16LittleEndian(content[8..]) & sizeMask;
            }
            else if (name.SequenceEqual("VP8L"u8) && hasNoSizeYet)
            {
                // Two numbers of 14 bits, right after each other.
                uint bothSizes = BinaryPrimitives.ReadUInt32LittleEndian(content[1..]);
                width = 1 + (int)(bothSizes & sizeMask);
                height = 1 + (int)((bothSizes >> 14) & sizeMask);
            }
            else if (name.SequenceEqual("EXIF"u8))
            {
                ReadOnlySpan<byte> jpegName = "Exif\0\0"u8;
                orientation = ReadOrientation(content.StartsWith(jpegName) ? content[jpegName.Length..] : content);
            }
            if (length > content.Length)
            {
                break;
            }
            // A part with an odd length has one empty byte after it.
            position += lengthBeforeContent + (int)length + (int)(length % 2);
        }
        return new PictureHeader(ImageFileType.Webp, width, height, orientation);
    }

    /// <summary>
    /// Finds the orientation in the notes of a camera, which are the same in all kinds of files.
    /// They are a list of entries with 12 bytes each: what it is, its type, a count and the value.
    /// </summary>
    private static int ReadOrientation(ReadOnlySpan<byte> notes)
    {
        const int orientationEntry = 0x0112;
        const int entryLength = 12;
        const int lastOrientation = 8;
        bool startsWithSmallPart = notes.StartsWith("II"u8);
        try
        {
            int listStart = (int)ReadNumber(notes[4..], 4, startsWithSmallPart);
            int entryCount = (int)ReadNumber(notes[listStart..], 2, startsWithSmallPart);
            for (int i = 0; i < entryCount; i++)
            {
                ReadOnlySpan<byte> entry = notes.Slice(listStart + 2 + i * entryLength, entryLength);
                if (ReadNumber(entry, 2, startsWithSmallPart) == orientationEntry)
                {
                    int orientation = (int)ReadNumber(entry[8..], 2, startsWithSmallPart);
                    return orientation is >= UprightOrientation and <= lastOrientation
                        ? orientation
                        : UprightOrientation;
                }
            }
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // Damaged notes do not make the picture itself useless.
        }
        return UprightOrientation;
    }

    /// <summary>Cameras write the bytes of a number in one of two orders.</summary>
    private static uint ReadNumber(ReadOnlySpan<byte> data, int byteCount, bool startsWithSmallPart)
    {
        if (byteCount == 2)
        {
            return startsWithSmallPart
                ? BinaryPrimitives.ReadUInt16LittleEndian(data)
                : BinaryPrimitives.ReadUInt16BigEndian(data);
        }
        return startsWithSmallPart
            ? BinaryPrimitives.ReadUInt32LittleEndian(data)
            : BinaryPrimitives.ReadUInt32BigEndian(data);
    }
}

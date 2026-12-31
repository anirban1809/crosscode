using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Crosscode;

/// <summary>Small versions of the pictures in the message box. Each has a button to remove it.</summary>
public sealed class DraftImageRow : View
{
    private const double SideLength = 60;
    /// <summary>The buttons stick out a little.</summary>
    private const double RoomForButton = 6;

    public DraftImageRow(Func<ValueList<DraftImage>> images, Action<DraftImage> onRemove)
    {
        Stack row = Ui.Row(10 - RoomForButton);
        row.ForEach(images, image => image.Id, image => MakePicture(image.Value, onRemove));
        ScrollViewer scroll = Ui.Scroll(row.Align(HorizontalAlignment.Left));
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        WheelScrolling.Improve(scroll);
        Child = scroll.Margin(14, 8, 14, 0);
    }

    private static UIElement MakePicture(DraftImage image, Action<DraftImage> onRemove)
    {
        FrameworkElement picture = new LoadedImage(() => new MemoryStream(image.Data), SideLength, SideLength, 10)
            .Tip(image.Name).Named($"Picture: {image.Name}")
            .Margin(0, RoomForButton, RoomForButton, 0);
        const double buttonSize = 18;
        Icon cross = Ui.Icon("xmark", 8, 2.4)
            .Foreground(Theme.OnInk).Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        Button remove = Buttons.Plain(
                Ui.Box(cross, buttonSize / 2).Sized(buttonSize, buttonSize).Background(Theme.Ink), () => onRemove(image))
            .Tip("Remove the picture").Named($"Remove {image.Name}")
            .Align(HorizontalAlignment.Right, VerticalAlignment.Top);
        return Ui.Layers(picture, remove);
    }
}

/// <summary>The pictures that the user sent with a message. A click opens one in its own app.</summary>
public sealed class SentImages : View
{
    private const double LargestSide = 280;
    private const double TileSide = 120;
    private const double Spacing = 8;

    public SentImages(ValueList<AttachedImage> images)
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        if (images.Count == 1)
        {
            Size size = SizeOfSingleImage(images[0]);
            Child = MakeButton(images[0], size.Width, size.Height);
            return;
        }
        var tiles = new ImageTiles(TileSide, Spacing);
        foreach (AttachedImage image in images)
        {
            tiles.Children.Add(MakeButton(image, TileSide, TileSide));
        }
        Child = tiles;
    }

    /// <summary>Small pictures keep their own size.</summary>
    private static Size SizeOfSingleImage(AttachedImage image)
    {
        double longestSide = Math.Max(Math.Max(image.Width, image.Height), 1);
        double scale = Math.Min(LargestSide / longestSide, 1);
        return new Size(image.Width * scale, image.Height * scale);
    }

    private static Button MakeButton(AttachedImage image, double width, double height)
    {
        return Buttons.Plain(new LoadedImage(() => File.OpenRead(image.Path), width, height, 12), () => Open(image))
            .Tip(image.Name).Named($"Open picture: {image.Name}");
    }

    private static void Open(AttachedImage image)
    {
        try
        {
            Process.Start(new ProcessStartInfo(image.Path) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or FileNotFoundException)
        {
            App.Model.ErrorMessage = $"Windows could not open \"{image.Name}\". {error.Message}";
        }
    }

    /// <summary>
    /// Puts four pictures in a row. The chat next to the code can be too narrow for that, and then
    /// there are two. The last row lines up at the right.
    /// </summary>
    private sealed class ImageTiles(double side, double spacing) : Panel
    {
        private int tilesPerRow = 4;

        private double WidthOf(int count) => count * side + (count - 1) * spacing;

        protected override Size MeasureOverride(Size available)
        {
            const int manyTiles = 4;
            const int fewTiles = 2;
            foreach (UIElement tile in InternalChildren)
            {
                tile.Measure(new Size(side, side));
            }
            int widestRow = Math.Min(manyTiles, InternalChildren.Count);
            tilesPerRow = WidthOf(widestRow) <= available.Width ? manyTiles : fewTiles;
            int rowCount = (InternalChildren.Count + tilesPerRow - 1) / tilesPerRow;
            return new Size(WidthOf(Math.Min(tilesPerRow, InternalChildren.Count)), WidthOf(rowCount));
        }

        protected override Size ArrangeOverride(Size final)
        {
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                int row = i / tilesPerRow;
                int column = i % tilesPerRow;
                int tilesInRow = Math.Min(tilesPerRow, InternalChildren.Count - row * tilesPerRow);
                double rowLeft = final.Width - WidthOf(tilesInRow);
                double step = side + spacing;
                InternalChildren[i].Arrange(new Rect(rowLeft + column * step, row * step, side, side));
            }
            return final;
        }
    }
}

/// <summary>Fills its frame with a picture. It shows a drawing of a picture until the real one is there.</summary>
internal sealed class LoadedImage : View
{
    /// <summary>Enough for a sharp picture on a screen that shows everything twice as large.</summary>
    private const int PixelsPerPoint = 2;

    public LoadedImage(Func<Stream> open, double width, double height, double cornerRadius)
    {
        var place = Ui.Layers(Ui.Icon("photo", 16).Foreground(Theme.Faint)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center));
        place.Clip = new RectangleGeometry(new Rect(0, 0, width, height), cornerRadius, cornerRadius);
        Border border = Ui.Box(null, cornerRadius).Bordered().IgnoringClicks();
        this.Sized(width, height);
        Child = Ui.Layers(Ui.Box(null, cornerRadius).Background(Theme.Track), place, border);

        void Show(BitmapSource? picture)
        {
            if (picture is null)
            {
                return;
            }
            var image = new Image { Source = picture, Stretch = Stretch.UniformToFill };
            image.HorizontalAlignment = HorizontalAlignment.Center;
            image.VerticalAlignment = VerticalAlignment.Center;
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            place.Children.Clear();
            place.Children.Add(image);
        }

        int smallestPixels = (int)Math.Ceiling(Math.Max(width, height)) * PixelsPerPoint;
        if (App.Model.UsesSampleData)
        {
            // A screenshot does not wait for work in the background.
            Show(Load(open, smallestPixels));
            return;
        }
        WindowThread.Start(async () => Show(await Task.Run(() => Load(open, smallestPixels))));
    }

    /// <summary>Null when the file is gone or is not a picture.</summary>
    private static BitmapSource? Load(Func<Stream> open, int smallestPixels)
    {
        try
        {
            using Stream stream = open();
            BitmapFrame original = BitmapFrame.Create(
                stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            bool isWide = original.PixelWidth > original.PixelHeight;
            int shortestSide = Math.Min(original.PixelWidth, original.PixelHeight);
            stream.Position = 0;

            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.StreamSource = stream;
            // Keeps only the pixels that are needed. The shortest side has to fill the frame.
            if (shortestSide > smallestPixels && isWide)
            {
                picture.DecodePixelHeight = smallestPixels;
            }
            else if (shortestSide > smallestPixels)
            {
                picture.DecodePixelWidth = smallestPixels;
            }
            picture.EndInit();
            // Another thread may only use a picture that never changes again.
            picture.Freeze();
            return picture;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or InvalidOperationException or ArgumentException or FormatException or OverflowException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

using System.Globalization;
using System.Windows.Documents;

namespace Crosscode;

/// <summary>The logo of the company that makes the models of an agent.</summary>
public sealed class ProviderLogo : View
{
    public ProviderLogo(HarnessKind harness)
    {
        Child = new IconTile(new LogoPicture(ImageName(harness)));
    }

    /// <summary>The pictures are in LogoShapes.cs.</summary>
    private static string ImageName(HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode => "AnthropicLogo",
        HarnessKind.Codex => "OpenAILogo",
        HarnessKind.Antigravity => "GoogleLogo",
        HarnessKind.OpenCode => "OpenCodeLogo",
        HarnessKind.GrokBuild => "XAILogo",
        HarnessKind.MuseCode => "MetaLogo",
        HarnessKind.Kiro => "KiroLogo",
        HarnessKind.OpenRouter => "OpenRouterLogo",
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };
}

/// <summary>The rounded square behind an icon in a list.</summary>
public sealed class IconTile : View
{
    public IconTile(UIElement icon)
    {
        const double sideLength = 32;
        if (icon is FrameworkElement element)
        {
            element.Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        }
        Child = Ui.Box(icon, 9).Background(Theme.Bubble).Foreground(Theme.Ink).Sized(sideLength, sideLength);
        VerticalAlignment = VerticalAlignment.Center;
    }
}

/// <summary>A logo as it is in LogoShapes.cs.</summary>
/// <param name="Size">The width and height of the square that the shapes are drawn on.</param>
internal sealed record LogoShape(double Size, LogoPart[] Parts);

/// <summary>One shape of a logo.</summary>
/// <param name="Color">
/// A color such as "#D97757", or "text" for the color of the text around the logo. A gradient is
/// written as "gradient box 0,0.5 1,0.5 #E2167E 0 #FE603C 1": what its places are measured in, its
/// start and its end, and then each color with its place between those two. "box" means parts
/// of the shape's own width and height, and "picture" means places in the whole picture.
/// </param>
/// <param name="Shape">In the language that Geometry.Parse reads.</param>
internal sealed record LogoPart(string Color, string Shape);

/// <summary>Draws one of the logos in LogoShapes.cs.</summary>
public sealed class LogoPicture : FrameworkElement
{
    public const double NormalSize = 18;

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(LogoPicture), new FrameworkPropertyMetadata(
            Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>A shape that is ready to draw. Without a brush, it gets the color of the text.</summary>
    private sealed record ReadyPart(Geometry Shape, Brush? Brush);

    /// <summary>The same logo is on screen many times, and reading its shapes takes a while.</summary>
    private static readonly Dictionary<string, List<ReadyPart>> ReadyParts = [];

    private readonly string name;

    public LogoPicture(string name, double size = NormalSize)
    {
        this.name = name;
        Width = size;
        Height = size;
        Loaded += (_, _) => Theme.Changed += InvalidateVisual;
        Unloaded += (_, _) => Theme.Changed -= InvalidateVisual;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        string darkName = name + "Dark";
        bool usesDarkVersion = Theme.IsDark && LogoShapes.All.ContainsKey(darkName);
        string shownName = usesDarkVersion ? darkName : name;
        var textColor = (Brush)GetValue(ForegroundProperty);
        double scale = ActualWidth / LogoShapes.All[shownName].Size;

        drawing.PushTransform(new ScaleTransform(scale, scale));
        foreach (ReadyPart part in FindParts(shownName))
        {
            drawing.DrawGeometry(part.Brush ?? textColor, null, part.Shape);
        }
        drawing.Pop();
    }

    private static List<ReadyPart> FindParts(string name)
    {
        if (ReadyParts.TryGetValue(name, out List<ReadyPart>? knownParts))
        {
            return knownParts;
        }
        List<ReadyPart> parts = [];
        foreach (LogoPart part in LogoShapes.All[name].Parts)
        {
            Geometry shape = Geometry.Parse(part.Shape);
            shape.Freeze();
            Brush? brush = MakeBrush(part.Color, shape);
            brush?.Freeze();
            parts.Add(new ReadyPart(shape, brush));
        }
        ReadyParts[name] = parts;
        return parts;
    }

    private static Brush? MakeBrush(string color, Geometry shape)
    {
        if (color == "text")
        {
            return null;
        }
        if (!color.StartsWith("gradient ", StringComparison.Ordinal))
        {
            return new SolidColorBrush(ReadColor(color));
        }

        const int firstColor = 4;
        string[] words = color.Split(' ');
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = Point.Parse(words[2]), EndPoint = Point.Parse(words[3])
        };
        for (int i = firstColor; i < words.Length; i += 2)
        {
            double place = double.Parse(words[i + 1], CultureInfo.InvariantCulture);
            brush.GradientStops.Add(new GradientStop(ReadColor(words[i]), place));
        }
        if (words[1] == "box")
        {
            // Stretches the gradient together with its box. The own way of WPF only moves the
            // start and the end, and the colors would then lie at another angle than in the original.
            Rect box = shape.Bounds;
            brush.Transform = new MatrixTransform(box.Width, 0, 0, box.Height, box.X, box.Y);
        }
        return brush;
    }

    private static Color ReadColor(string text) => (Color)ColorConverter.ConvertFromString(text);
}

using System.Windows.Documents;

namespace Crosscode;

/// <summary>
/// A small picture drawn with lines. It has the color of the text around it, unless it gets its own.
/// </summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(Icon), new FrameworkPropertyMetadata(
            Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>All pictures are drawn on a square of this size.</summary>
    private const double DrawingSize = 24;

    private string name = "";
    private double thickness = 1.5;

    public Icon()
    {
        VerticalAlignment = VerticalAlignment.Center;
    }

    /// <summary>One of the names in Icons. The Mac app has the same names.</summary>
    public new string Name
    {
        get => name;
        set
        {
            name = value;
            InvalidateVisual();
        }
    }

    /// <summary>How thick the lines are on screen, no matter how large the picture is.</summary>
    public double Thickness
    {
        get => thickness;
        set
        {
            thickness = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        Geometry shape = Icons.Find(name);
        var brush = (Brush)GetValue(ForegroundProperty);
        double scale = Math.Min(ActualWidth, ActualHeight) / DrawingSize;
        if (scale <= 0)
        {
            return;
        }
        drawing.PushTransform(new TranslateTransform(
            (ActualWidth - DrawingSize * scale) / 2, (ActualHeight - DrawingSize * scale) / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        if (Icons.IsFilled(name))
        {
            drawing.DrawGeometry(brush, null, shape);
        }
        var pen = new Pen(brush, Thickness / scale)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        drawing.DrawGeometry(null, pen, shape);
        drawing.Pop();
        drawing.Pop();
    }
}

/// <summary>
/// The shapes of all pictures, on a square of 24 by 24. The names are the ones that the Mac app
/// uses, so that both apps show the same picture in the same place.
/// </summary>
public static class Icons
{
    private const string Document = "M6,2.5 H14 L19,7.5 V21.5 H6 Z M14,2.5 V7.5 H19 ";
    private const string Folder = "M3,6 Q3,4.5 4.5,4.5 H9 L11.5,7 H19.5 Q21,7 21,8.5 V18 Q21,19.5 19.5,19.5 H4.5 Q3,19.5 3,18 Z ";
    private const string Triangle = "M12,3.5 L22,20.5 H2 Z M12,10 V14.5 M12,17.4 V17.5";
    private const string Window = "M4.5,4.5 H19.5 Q21,4.5 21,6 V18 Q21,19.5 19.5,19.5 H4.5 Q3,19.5 3,18 V6 Q3,4.5 4.5,4.5 Z ";
    private const string Shield = "M12,2.5 L20,5.5 V11.5 C20,16.5 16.5,20 12,21.5 C7.5,20 4,16.5 4,11.5 V5.5 Z ";
    private const string Circle = "M12,3 A9,9 0 1 1 11.99,3 Z ";

    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["archivebox"] = "M3,4 H21 V8.5 H3 Z M4.5,8.5 V20 H19.5 V8.5 M9.5,12.5 H14.5",
        ["arrow.clockwise"] = "M20,12 A8,8 0 1 1 17.2,5.9 M20.5,3 V7.5 H16",
        ["arrow.down"] = "M12,4 V20 M5,13 L12,20 L19,13",
        ["arrow.triangle.branch"] =
            "M6,8.5 V20.5 M6,3.5 A2.5,2.5 0 1 1 5.99,3.5 Z M18,3.5 A2.5,2.5 0 1 1 17.99,3.5 Z M18,8.5 C18,14 6,11.5 6,17",
        ["arrow.turn.down.right"] = "M5,4 V11 Q5,15 9,15 H20 M15,10 L20,15 L15,20",
        ["arrow.up"] = "M12,20 V4 M5,11 L12,4 L19,11",
        ["arrow.uturn.backward"] = "M9,4 L4,9 L9,14 M4,9 H14 A5.5,5.5 0 0 1 14,20 H9",
        ["atom"] =
            "M12,8 C17.5,8 22,9.8 22,12 C22,14.2 17.5,16 12,16 C6.5,16 2,14.2 2,12 C2,9.8 6.5,8 12,8 Z " +
            "M8.5,10 C11.2,5.2 15.1,2.2 17,3.3 C18.9,4.4 18.2,9.2 15.5,14 C12.8,18.8 8.9,21.8 7,20.7 C5.1,19.6 5.8,14.8 8.5,10 Z " +
            "M8.5,14 C5.8,9.2 5.1,4.4 7,3.3 C8.9,2.2 12.8,5.2 15.5,10 C18.2,14.8 18.9,19.6 17,20.7 C15.1,21.8 11.2,18.8 8.5,14 Z",
        ["bolt"] = "M13,2.5 L4.5,13.5 H11.5 L10.5,21.5 L19.5,10 H12.5 Z",
        ["bubble.left"] = "M5,4 H19 Q21,4 21,6 V15 Q21,17 19,17 H11 L6.5,21 V17 H5 Q3,17 3,15 V6 Q3,4 5,4 Z",
        ["checklist"] = "M3,6 L5,8 L8.5,4 M3,16 L5,18 L8.5,14 M12,6.5 H21 M12,16.5 H21",
        ["checkmark"] = "M4.5,12.5 L9.5,18 L19.5,6",
        ["checkmark.circle"] = Circle + "M8,12.3 L11,15.3 L16,9",
        ["checkmark.seal"] =
            "M12,2.5 L14.7,4.5 L18,4.3 L19,7.5 L21.7,9.5 L20.6,12.5 L21.7,15.5 L19,17.2 L18,20.3 L14.7,20 L12,22 " +
            "L9.3,20 L6,20.3 L5,17.2 L2.3,15.5 L3.4,12.5 L2.3,9.5 L5,7.5 L6,4.3 L9.3,4.5 Z M8.3,12.4 L11,15 L15.8,9.6",
        ["checkmark.shield"] = Shield + "M8.3,12 L11,14.7 L15.8,9.3",
        ["chevron.down"] = "M5,9 L12,16 L19,9",
        ["chevron.left"] = "M15,5 L8,12 L15,19",
        ["chevron.left.forwardslash.chevron.right"] = "M7.5,7 L2.5,12 L7.5,17 M16.5,7 L21.5,12 L16.5,17 M13.8,4.5 L10.2,19.5",
        ["chevron.right"] = "M9,5 L16,12 L9,19",
        ["chevron.up"] = "M5,15 L12,8 L19,15",
        ["circle"] = Circle,
        ["circle.dotted"] =
            "M12,3 V3.1 M16.5,4.2 V4.3 M19.8,7.5 V7.6 M21,12 V12.1 M19.8,16.5 V16.6 M16.5,19.8 V19.9 M12,21 V21.1 " +
            "M7.5,19.8 V19.9 M4.2,16.5 V16.6 M3,12 V12.1 M4.2,7.5 V7.6 M7.5,4.2 V4.3",
        ["clock"] = Circle + "M12,7 V12 L15.5,14",
        ["clock.arrow.circlepath"] = "M4,12 A8,8 0 1 0 6.8,5.9 M3.5,3 V7.5 H8 M12,8 V12.3 L15,14",
        ["cpu"] =
            "M7,6 H17 Q18,6 18,7 V17 Q18,18 17,18 H7 Q6,18 6,17 V7 Q6,6 7,6 Z M9.5,9.5 H14.5 V14.5 H9.5 Z " +
            "M9,3 V6 M15,3 V6 M9,18 V21 M15,18 V21 M3,9 H6 M3,15 H6 M18,9 H21 M18,15 H21",
        ["curlybraces"] =
            "M9,3.5 C6,3.5 6.5,6 6.5,8.5 C6.5,10.5 6,12 4,12 C6,12 6.5,13.5 6.5,15.5 C6.5,18 6,20.5 9,20.5 " +
            "M15,3.5 C18,3.5 17.5,6 17.5,8.5 C17.5,10.5 18,12 20,12 C18,12 17.5,13.5 17.5,15.5 C17.5,18 18,20.5 15,20.5",
        ["cylinder.split.1x2"] =
            "M12,3 C16.5,3 20,4.3 20,6 C20,7.7 16.5,9 12,9 C7.5,9 4,7.7 4,6 C4,4.3 7.5,3 12,3 Z " +
            "M4,6 V18 C4,19.7 7.5,21 12,21 C16.5,21 20,19.7 20,18 V6 M4,12 C4,13.7 7.5,15 12,15 C16.5,15 20,13.7 20,12",
        ["doc"] = Document,
        ["doc.on.doc"] = "M9,3 H15.5 L20,7.5 V16.5 H9 Z M15.5,3 V7.5 H20 M9,7.5 H4 V21 H15 V16.5",
        ["doc.richtext"] = Document + "M9,11.5 H13 V15 H9 Z M9,18 H16",
        ["doc.text"] = Document + "M9,12 H16 M9,15 H16 M9,18 H13",
        ["ellipsis"] = "M5,11.9 V12.1 M12,11.9 V12.1 M19,11.9 V12.1",
        ["exclamationmark.circle"] = Circle + "M12,7.5 V13 M12,16.3 V16.4",
        ["exclamationmark.shield"] = Shield + "M12,7.5 V12.5 M12,15.9 V16",
        ["exclamationmark.triangle"] = Triangle,
        ["exclamationmark.triangle.fill"] = Triangle,
        ["eye"] = "M2,12 C5,6.5 8.5,5 12,5 C15.5,5 19,6.5 22,12 C19,17.5 15.5,19 12,19 C8.5,19 5,17.5 2,12 Z M12,9 A3,3 0 1 1 11.99,9 Z",
        ["film"] = "M3,4.5 H21 V19.5 H3 Z M7.5,4.5 V19.5 M16.5,4.5 V19.5 M3,9.5 H7.5 M3,14.5 H7.5 M16.5,9.5 H21 M16.5,14.5 H21",
        ["folder"] = Folder,
        ["folder.fill"] = Folder,
        ["gauge.with.dots.needle.50percent"] = "M5,18.5 A9.5,9.5 0 1 1 19,18.5 M12,12.5 V6.5 M12,12.5 A1.5,1.5 0 1 1 11.99,12.5 Z",
        ["gearshape"] =
            "M12,8.7 A3.3,3.3 0 1 1 11.99,8.7 Z M10.2,2.8 H13.8 L14.4,5.6 L16.4,6.7 L19.1,5.8 L20.9,8.9 L18.8,10.8 V13.2 " +
            "L20.9,15.1 L19.1,18.2 L16.4,17.3 L14.4,18.4 L13.8,21.2 H10.2 L9.6,18.4 L7.6,17.3 L4.9,18.2 L3.1,15.1 " +
            "L5.2,13.2 V10.8 L3.1,8.9 L4.9,5.8 L7.6,6.7 L9.6,5.6 Z",
        ["globe"] = Circle + "M3,12 H21 M12,3 C6.5,8.5 6.5,15.5 12,21 C17.5,15.5 17.5,8.5 12,3 Z",
        ["hand.raised"] =
            "M7,12 V6.5 A1.5,1.5 0 0 1 10,6.5 V11 V4.5 A1.5,1.5 0 0 1 13,4.5 V11 V5.5 A1.5,1.5 0 0 1 16,5.5 V12 " +
            "V8.5 A1.5,1.5 0 0 1 19,8.5 V14.5 C19,18.7 16.5,21.5 12.8,21.5 C9.8,21.5 8.3,20.2 6.8,17.8 L4,13.3 A1.5,1.5 0 0 1 6.5,11.6 L7,12.3",
        ["info.circle"] = Circle + "M12,11 V16.5 M12,7.6 V7.7",
        ["key"] = "M8,10.5 A5,5 0 1 1 7.99,10.5 Z M11.5,12 L20.5,3 M16.5,7 L19.5,10 M13.8,9.7 L16,11.9",
        ["line.3.horizontal"] = "M4,7 H20 M4,12 H20 M4,17 H20",
        ["lock"] = "M6,11 H18 Q19,11 19,12 V20 Q19,21 18,21 H6 Q5,21 5,20 V12 Q5,11 6,11 Z M8,11 V7.5 A4,4 0 0 1 16,7.5 V11",
        ["magnifyingglass"] = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20.5,20.5",
        ["map"] = "M3,6 L9,3.5 L15,6 L21,3.5 V18 L15,20.5 L9,18 L3,20.5 Z M9,3.5 V18 M15,6 V20.5",
        ["minus"] = "M5,12 H19",
        ["nosign"] = Circle + "M5.7,5.7 L18.3,18.3",
        ["paintbrush"] = "M20.5,3.5 C15,6 11,10 9.5,13 L12,15.5 C15,14 18.5,9.5 20.5,3.5 Z M9.5,13 C6,13 6.5,17.5 3,19 C6.5,21.5 12,20.5 12,15.5",
        ["paintpalette"] =
            "M12,3 C6.8,3 3,6.8 3,12 C3,17.2 7,21 11.5,21 C13.5,21 13.5,19 12.8,18 C12,16.8 12.6,15 14.5,15 H17.5 " +
            "C19.7,15 21,13.5 21,11.2 C21,6.5 17,3 12,3 Z M7.5,11.9 V12 M10,7.4 V7.5 M15,7.4 V7.5",
        ["paperplane"] = "M21,3 L3,10.5 L10.5,13.5 L13.5,21 Z M21,3 L10.5,13.5",
        ["pencil"] = "M4,20 L5,15.5 L16.5,4 L20,7.5 L8.5,19 Z M14,6.5 L17.5,10",
        ["pencil.line"] = "M4,17 L5,12.5 L14.5,3 L18,6.5 L8.5,16 Z M4,21 H20",
        ["photo"] = "M3,4.5 H21 V19.5 H3 Z M3,16 L8.5,10.5 L13,15 L16,12 L21,17 M16,7.6 A1.2,1.2 0 1 1 15.99,7.6 Z",
        ["play"] = "M7,4.5 L19,12 L7,19.5 Z",
        ["plus"] = "M12,5 V19 M5,12 H19",
        ["plus.forwardslash.minus"] = "M3.5,7.5 H10.5 M7,4 V11 M19,4 L5,20 M13.5,17 H20.5",
        ["puzzlepiece.extension"] =
            "M4,8 H8.5 C7.5,5.5 8.5,3.5 10.5,3.5 C12.5,3.5 13.5,5.5 12.5,8 H17 V12 C19.5,11 21.5,12 21.5,14 " +
            "C21.5,16 19.5,17 17,16 V20.5 H4 V16 C6,16.8 7.5,15.8 7.5,14 C7.5,12.2 6,11.2 4,12 Z",
        ["questionmark.circle"] = Circle + "M9.3,9.3 C9.3,6.4 14.7,6.4 14.7,9.5 C14.7,11.6 12,11.6 12,13.7 M12,16.7 V16.8",
        ["rectangle.bottomhalf.inset.filled"] = Window + "M6,13 H18 V16.5 H6 Z M6,14.2 H18 M6,15.4 H18",
        ["rectangle.righthalf.inset.filled"] = Window + "M13,7.5 H18 V16.5 H13 Z M14.3,7.5 V16.5 M15.5,7.5 V16.5 M16.8,7.5 V16.5",
        ["scribble"] = "M4,17 C7,8 11,5 11,9 C11,13 6,17 9,18 C12,19 15,9 17,10.5 C19,12 14,17 16,18 C17.5,18.8 19,17 20.5,15",
        ["shippingbox"] = "M12,2.5 L20.5,7 V17 L12,21.5 L3.5,17 V7 Z M3.5,7 L12,11.5 L20.5,7 M12,11.5 V21.5 M7.7,4.8 L16.2,9.3",
        ["slider.horizontal.3"] = "M3,6 H13 M17,6 H21 M15,4 V8 M3,12 H7 M11,12 H21 M9,10 V14 M3,18 H14 M18,18 H21 M16,16 V20",
        ["sparkles"] = "M10,4 L11.8,9.2 L17,11 L11.8,12.8 L10,18 L8.2,12.8 L3,11 L8.2,9.2 Z M18,14.5 L18.9,17.1 L21.5,18 L18.9,18.9 L18,21.5 L17.1,18.9 L14.5,18 L17.1,17.1 Z",
        ["square.and.arrow.down"] = "M8,9 H5 V20.5 H19 V9 H16 M12,3 V15 M8,11.3 L12,15.3 L16,11.3",
        ["square.and.pencil"] = "M12,4.5 H5.5 Q4,4.5 4,6 V18.5 Q4,20 5.5,20 H18 Q19.5,20 19.5,18.5 V12 M9,15 L9.7,11.8 L18.3,3.2 L20.8,5.7 L12.2,14.3 Z",
        ["square.on.square"] = "M8.5,8.5 H20 V20 H8.5 Z M8.5,15.5 H4 V4 H15.5 V8.5",
        ["star"] = "M12,3 L14.7,9 L21.2,9.6 L16.3,13.9 L17.7,20.3 L12,16.9 L6.3,20.3 L7.7,13.9 L2.8,9.6 L9.3,9 Z",
        ["stop.fill"] = "M6.5,5 H17.5 Q19,5 19,6.5 V17.5 Q19,19 17.5,19 H6.5 Q5,19 5,17.5 V6.5 Q5,5 6.5,5 Z",
        ["swift"] = "M4,5 C8,9 11,11.5 14,13.5 C11.5,11 9,8 7.5,5.5 C11,8.8 14,11 17,13 C17.5,10 16.5,7 14.5,4 C19.5,7.5 21,12 19.5,16 C20.8,17.5 21,19 20.5,20.5 C19.5,19 18,18.8 16.5,19.5 C11.5,21.5 6.5,19 3.5,15 C6.5,17 10,17.8 13,16.8 C9.5,14 6,9.5 4,5 Z",
        ["tablecells"] = "M3,4.5 H21 V19.5 H3 Z M3,9.5 H21 M3,14.5 H21 M9,4.5 V19.5 M15,4.5 V19.5",
        ["terminal"] = Window + "M7,9 L10,12 L7,15 M12.5,15.5 H17",
        ["text.alignleft"] = "M4,6 H20 M4,10 H15 M4,14 H20 M4,18 H12",
        ["text.cursor"] = "M8,3.5 C10.5,3.5 12,4.5 12,6.5 V17.5 C12,19.5 10.5,20.5 8,20.5 M16,3.5 C13.5,3.5 12,4.5 12,6.5 M12,17.5 C12,19.5 13.5,20.5 16,20.5 M9.5,12 H14.5",
        ["text.quote"] = "M4,4.5 V19.5 M8.5,6 H20 M8.5,10 H16 M8.5,14 H20 M8.5,18 H13",
        ["textformat"] = "M2.5,19 L8,5 L13.5,19 M4.5,14 H11.5 M21,12.5 V19 M21,15.7 A3,3.2 0 1 1 20.99,15.6",
        ["trash"] = "M4,6.5 H20 M9,6.5 V4 H15 V6.5 M6,6.5 L7,20.5 H17 L18,6.5 M10,10.5 V16.5 M14,10.5 V16.5",
        ["waveform"] = "M3,10.5 V13.5 M7.5,7 V17 M12,3.5 V20.5 M16.5,7 V17 M21,10.5 V13.5",
        ["wrench"] = "M14.5,9.5 L4.5,19.5 M14.5,9.5 C13,6 16,2.5 19.5,3.5 L16.5,6.5 L17.5,8 L20.5,7.5 C21,11 17.5,13.5 14.5,12 L7,19.5 L4.5,19.5 L4,17",
        ["xmark"] = "M6,6 L18,18 M18,6 L6,18",

        // The app itself does not use these. They are here for plugins.
        ["ant"] =
            "M12,2.5 A2.3,2.3 0 1 1 11.99,2.5 Z M12,7.1 A2.6,2.9 0 1 1 11.99,7.1 Z M12,12.9 A3.4,4.4 0 1 1 11.99,12.9 Z " +
            "M9.6,9 L5,6.5 M14.4,9 L19,6.5 M9.4,10.5 H4 M14.6,10.5 H20 M9,15 L4.5,18.5 M15,15 L19.5,18.5",
        ["arrow.left"] = "M20,12 H4 M11,5 L4,12 L11,19",
        ["arrow.right"] = "M4,12 H20 M13,5 L20,12 L13,19",
        ["arrow.triangle.2.circlepath"] = "M4,11 A8,8 0 0 1 18.5,7.3 M19,3 V7.5 H14.5 M20,13 A8,8 0 0 1 5.5,16.7 M5,21 V16.5 H9.5",
        ["arrow.triangle.pull"] =
            "M6,8.5 V15.5 M6,3.5 A2.5,2.5 0 1 1 5.99,3.5 Z M6,15.5 A2.5,2.5 0 1 1 5.99,15.5 Z " +
            "M18,15.5 A2.5,2.5 0 1 1 17.99,15.5 Z M18,15.5 V8.5 Q18,6 15.5,6 H12 M14.5,3 L11.5,6 L14.5,9",
        ["bell"] = "M5,17 C7,15 6.5,12 6.5,10 A5.5,5.5 0 0 1 17.5,10 C17.5,12 17,15 19,17 Z M10,20 Q12,22 14,20",
        ["book"] = "M12,6 C9.5,4.3 6,4 3,4.5 V18.5 C6,18 9.5,18.3 12,20 C14.5,18.3 18,18 21,18.5 V4.5 C18,4 14.5,4.3 12,6 Z M12,6 V20",
        ["bookmark"] = "M6.5,3 H17.5 V21 L12,16.5 L6.5,21 Z",
        ["calendar"] = "M4,5 H20 V20.5 H4 Z M4,9.5 H20 M8,2.5 V6.5 M16,2.5 V6.5",
        ["camera"] = "M3,7.5 H7 L8.5,5 H15.5 L17,7.5 H21 V19.5 H3 Z M12,9 A4,4 0 1 1 11.99,9 Z",
        ["chart.bar"] = "M3,20.5 H21 M5,20.5 V12 H8.5 V20.5 M10.3,20.5 V4 H13.7 V20.5 M15.5,20.5 V8.5 H19 V20.5",
        ["chart.line.uptrend.xyaxis"] = "M3,3.5 V20.5 H21 M6.5,16 L11,11 L14,14 L20,6.5 M15.5,6.5 H20 V11",
        ["chart.pie"] = Circle + "M12,3 V12 H21",
        ["cloud"] = "M7,19 A4.5,4.5 0 0 1 6.5,10 A6,6 0 0 1 18,11 A4,4 0 0 1 17.5,19 Z",
        ["cube"] = "M12,2.5 L20.5,7 V17 L12,21.5 L3.5,17 V7 Z M3.5,7 L12,11.5 L20.5,7 M12,11.5 V21.5",
        ["envelope"] = "M3,5.5 H21 V18.5 H3 Z M3,6.5 L12,13.5 L21,6.5",
        ["flag"] = "M5,3 V21.5 M5,4 H18.5 L15.5,8.5 L18.5,13 H5",
        ["flame"] = "M12,2.5 C13,7 18.5,9 18.5,15 A6.5,6.5 0 0 1 5.5,15 C5.5,12 7.5,10.5 8,8 C10,9 10.5,10.5 10.5,12 C12.5,9.5 12.5,5.5 12,2.5 Z",
        ["heart"] = "M12,20.5 C5,15.5 3,12 3,8.8 A4.7,4.7 0 0 1 12,6.8 A4.7,4.7 0 0 1 21,8.8 C21,12 19,15.5 12,20.5 Z",
        ["house"] = "M3,11.5 L12,3.5 L21,11.5 M5.5,9.5 V20.5 H10 V14.5 H14 V20.5 H18.5 V9.5",
        ["ladybug"] =
            "M12,7 A6.5,7 0 1 1 11.99,7 Z M12,7 V21 M8.5,7.8 A3.5,3.5 0 0 1 15.5,7.8 M9,4.5 L7.5,2.5 M15,4.5 L16.5,2.5 " +
            "M5.7,12 H3 M18.3,12 H21 M5.8,17 L3.5,19 M18.2,17 L20.5,19",
        ["leaf"] = "M5,19 C2.5,10 9,4 20.5,4 C20.5,15 14,21 5,19 Z M3.5,21 L13.5,10.5",
        ["lightbulb"] = "M9,17 C9,14.5 6,13.5 6,9.5 A6,6 0 0 1 18,9.5 C18,13.5 15,14.5 15,17 Z M9.5,19.5 H14.5 M10.5,21.8 H13.5",
        ["link"] = "M10,14 A4,4 0 0 1 10,8.3 L13.5,4.8 A4,4 0 0 1 19.2,10.5 L17.2,12.5 M14,10 A4,4 0 0 1 14,15.7 L10.5,19.2 A4,4 0 0 1 4.8,13.5 L6.8,11.5",
        ["list.bullet"] = "M8,6 H21 M8,12 H21 M8,18 H21 M3.7,6 V6.1 M3.7,12 V12.1 M3.7,18 V18.1",
        ["person"] = "M12,3 A4.3,4.3 0 1 1 11.99,3 Z M4,21 C4,16 7.5,14 12,14 C16.5,14 20,16 20,21 Z",
        ["person.2"] = "M9,4 A3.7,3.7 0 1 1 8.99,4 Z M2,20 C2,15.5 5,14 9,14 C13,14 16,15.5 16,20 Z M15.5,4.5 A3.5,3.5 0 0 1 15.5,11 M18,14.5 C20.5,15.3 22,17 22,20 H19",
        ["server.rack"] = "M3.5,4 H20.5 V10.5 H3.5 Z M3.5,13.5 H20.5 V20 H3.5 Z M7,7.2 V7.3 M7,16.7 V16.8 M11,7.25 H17 M11,16.75 H17",
        ["tag"] = "M3,3.5 H11.5 L21,13 L13,21 L3,11.5 Z M7.5,7.5 V7.6",
        ["target"] = Circle + "M12,7.5 A4.5,4.5 0 1 1 11.99,7.5 Z M12,11.9 V12.1",
        ["timer"] = "M12,5 A8,8 0 1 1 11.99,5 Z M12,13 V8.5 M9.5,2.5 H14.5"
    };

    private static readonly Dictionary<string, Geometry> FoundShapes = [];

    /// <summary>Plugins should show another picture when they ask for one that is not here.</summary>
    public static bool IsKnown(string name) => Shapes.ContainsKey(name);

    /// <summary>These are filled in, instead of only having an outline.</summary>
    internal static bool IsFilled(string name) => name is "folder.fill" or "stop.fill" or "swift";

    internal static Geometry Find(string name)
    {
        if (FoundShapes.TryGetValue(name, out Geometry? knownShape))
        {
            return knownShape;
        }
        // Plugins can ask for any name, so an unknown one must not stop the app.
        string path = Shapes.GetValueOrDefault(name, Shapes["circle.dotted"]);
        Geometry shape = Geometry.Parse(path);
        shape.Freeze();
        FoundShapes[name] = shape;
        return shape;
    }
}

namespace Crosscode;

/// <summary>
/// Draws the characters that programs use to build bars and boxes. Fonts leave small gaps
/// between them, so progress bars would look striped and frames would have holes.
/// The place always has whole pixels, and so has everything that is drawn here.
/// </summary>
internal static class BlockShapes
{
    private const int FirstBoxLine = 0x2500;
    private const int UpperHalf = 0x2580;
    private const int FullBlock = 0x2588;
    private const int LeftEighth = 0x258F;
    private const int RightHalf = 0x2590;
    private const int LightShade = 0x2591;
    private const int DarkShade = 0x2593;
    private const int UpperEighth = 0x2594;
    private const int RightEighth = 0x2595;
    private const int FirstQuarters = 0x2596;
    private const int LastQuarters = 0x259F;

    /// <summary>Returns false when the text is not one of these characters.</summary>
    public static bool Draw(string text, Rect place, Brush brush, double lineThickness, DrawingContext context)
    {
        if (text.Length != 1 || text[0] < FirstBoxLine || text[0] > LastQuarters)
        {
            return false;
        }
        int character = text[0];
        if (character < UpperHalf)
        {
            new BoxLines(place, brush, lineThickness, context).Draw(character - FirstBoxLine);
            return true;
        }
        if (character >= FirstQuarters)
        {
            DrawQuarters(character - FirstQuarters, place, brush, context);
            return true;
        }
        if (character is >= LightShade and <= DarkShade)
        {
            // One, two or three quarters of the color.
            double strength = (character - LightShade + 1) / 4.0;
            context.PushOpacity(strength);
            context.DrawRectangle(brush, null, place);
            context.Pop();
            return true;
        }
        context.DrawRectangle(brush, null, BlockFor(character, place));
        return true;
    }

    private static Rect BlockFor(int character, Rect place)
    {
        const int eighths = 8;
        switch (character)
        {
            case UpperHalf:
                return Part(place, 0, 0, 1, 0.5);
            case <= FullBlock:
                // One eighth of the height up to all of it, from the bottom.
                double emptyHeight = (double)(FullBlock - character) / eighths;
                return Part(place, 0, emptyHeight, 1, 1);
            case <= LeftEighth:
                // Seven eighths of the width down to one, from the left.
                double width = (double)(eighths - (character - FullBlock)) / eighths;
                return Part(place, 0, 0, width, 1);
            case RightHalf:
                return Part(place, 0.5, 0, 1, 1);
            case UpperEighth:
                return Part(place, 0, 0, 1, 1.0 / eighths);
            default:
                return Part(place, 1 - 1.0 / eighths, 0, 1, 1);
        }
    }

    /// <summary>Which quarters of the cell are filled: top left, top right, bottom left and bottom right.</summary>
    private static readonly string[] FilledQuarters =
    [
        "0010", "0001", "1000", "1011", "1001", "1110", "1101", "0100", "0110", "0111" // ▖ ▗ ▘ ▙ ▚ ▛ ▜ ▝ ▞ ▟
    ];

    private static void DrawQuarters(int number, Rect place, Brush brush, DrawingContext context)
    {
        string isFilled = FilledQuarters[number];
        for (int i = 0; i < isFilled.Length; i++)
        {
            if (isFilled[i] == '0')
            {
                continue;
            }
            double left = i % 2 == 0 ? 0 : 0.5;
            double top = i < 2 ? 0 : 0.5;
            context.DrawRectangle(brush, null, Part(place, left, top, left + 0.5, top + 0.5));
        }
    }

    /// <summary>
    /// A part of the cell. The edges are shares of its width and height, counted from the top left.
    /// Edges are rounded and not lengths, so that two parts next to each other always touch.
    /// </summary>
    private static Rect Part(Rect place, double left, double top, double right, double bottom)
    {
        var topLeft = new Point(
            place.Left + Math.Round(place.Width * left), place.Top + Math.Round(place.Height * top));
        var bottomRight = new Point(
            place.Left + Math.Round(place.Width * right), place.Top + Math.Round(place.Height * bottom));
        return new Rect(topLeft, bottomRight);
    }
}

/// <summary>Draws one character made of lines, such as a corner of a frame.</summary>
internal sealed class BoxLines
{
    private const char None = '0';
    private const char Light = '1';
    private const char Heavy = '2';
    private const char Double = '3';

    /// <summary>
    /// The lines of each character, from the middle of the cell to its left, top, right and bottom edge.
    /// The ones with 0000 are drawn in another way.
    /// </summary>
    private static readonly string[] LinesOfCharacters = (
        "1010 2020 0101 0202 0000 0000 0000 0000 " + // ─ ━ │ ┃ ┄ ┅ ┆ ┇
        "0000 0000 0000 0000 0011 0021 0012 0022 " + // ┈ ┉ ┊ ┋ ┌ ┍ ┎ ┏
        "1001 2001 1002 2002 0110 0120 0210 0220 " + // ┐ ┑ ┒ ┓ └ ┕ ┖ ┗
        "1100 2100 1200 2200 0111 0121 0211 0112 " + // ┘ ┙ ┚ ┛ ├ ┝ ┞ ┟
        "0212 0221 0122 0222 1101 2101 1201 1102 " + // ┠ ┡ ┢ ┣ ┤ ┥ ┦ ┧
        "1202 2201 2102 2202 1011 2011 1021 2021 " + // ┨ ┩ ┪ ┫ ┬ ┭ ┮ ┯
        "1012 2012 1022 2022 1110 2110 1120 2120 " + // ┰ ┱ ┲ ┳ ┴ ┵ ┶ ┷
        "1210 2210 1220 2220 1111 2111 1121 2121 " + // ┸ ┹ ┺ ┻ ┼ ┽ ┾ ┿
        "1211 1112 1212 2211 1221 2112 1122 2221 " + // ╀ ╁ ╂ ╃ ╄ ╅ ╆ ╇
        "2122 2212 1222 2222 0000 0000 0000 0000 " + // ╈ ╉ ╊ ╋ ╌ ╍ ╎ ╏
        "3030 0303 0031 0013 0033 3001 1003 3003 " + // ═ ║ ╒ ╓ ╔ ╕ ╖ ╗
        "0130 0310 0330 3100 1300 3300 0131 0313 " + // ╘ ╙ ╚ ╛ ╜ ╝ ╞ ╟
        "0333 3101 1303 3303 3031 1013 3033 3130 " + // ╠ ╡ ╢ ╣ ╤ ╥ ╦ ╧
        "1310 3330 3131 1313 3333 0000 0000 0000 " + // ╨ ╩ ╪ ╫ ╬ ╭ ╮ ╯
        "0000 0000 0000 0000 1000 0100 0010 0001 " + // ╰ ╱ ╲ ╳ ╴ ╵ ╶ ╷
        "2000 0200 0020 0002 1020 0102 2010 0201"    // ╸ ╹ ╺ ╻ ╼ ╽ ╾ ╿
    ).Split(' ');

    private readonly Rect place;
    private readonly Brush brush;
    private readonly double thickness;
    private readonly DrawingContext context;

    /// <summary>The left edge of a thin line that goes up and down in the middle.</summary>
    private readonly double middleX;
    /// <summary>The top edge of a thin line that goes from left to right in the middle.</summary>
    private readonly double middleY;

    public BoxLines(Rect place, Brush brush, double thickness, DrawingContext context)
    {
        this.place = place;
        this.brush = brush;
        this.thickness = thickness;
        this.context = context;
        middleX = place.Left + Math.Floor((place.Width - thickness) / 2);
        middleY = place.Top + Math.Floor((place.Height - thickness) / 2);
    }

    /// <summary>The number is the character's place in its Unicode block.</summary>
    public void Draw(int number)
    {
        switch (number)
        {
            case >= 0x04 and <= 0x0B:
                // The first four have three dashes, and the others have four.
                DrawDashes(number < 0x08 ? 3 : 4, isHeavy: number % 2 == 1, isHorizontal: number % 4 < 2);
                break;
            case >= 0x4C and <= 0x4F:
                DrawDashes(2, isHeavy: number % 2 == 1, isHorizontal: number % 4 < 2);
                break;
            case >= 0x6D and <= 0x70:
                bool goesRight = number is 0x6D or 0x70;
                bool goesDown = number is 0x6D or 0x6E;
                DrawRoundCorner(goesRight, goesDown);
                break;
            case 0x71:
                DrawLine(place.BottomLeft, place.TopRight);
                break;
            case 0x72:
                DrawLine(place.TopLeft, place.BottomRight);
                break;
            case 0x73:
                DrawLine(place.BottomLeft, place.TopRight);
                DrawLine(place.TopLeft, place.BottomRight);
                break;
            default:
                string lines = LinesOfCharacters[number];
                DrawStraightLines(lines[0], lines[1], lines[2], lines[3]);
                break;
        }
    }

    // MARK: Lines from the middle to the edges

    private void DrawStraightLines(char left, char up, char right, char down)
    {
        // Each line starts at the far side of the lines that cross it, so that corners are filled.
        (double startOfRight, double endOfLeft) = Crossing(middleX, up, down, left, right);
        (double startOfDown, double endOfUp) = Crossing(middleY, left, right, up, down);

        DrawHorizontal(
            left, place.Left, endOfLeft,
            InnerEnd(up, middleX, endOfLeft), InnerEnd(down, middleX, endOfLeft));
        DrawHorizontal(
            right, startOfRight, place.Right,
            InnerStart(up, middleX, startOfRight), InnerStart(down, middleX, startOfRight));
        DrawVertical(
            up, place.Top, endOfUp,
            InnerEnd(left, middleY, endOfUp), InnerEnd(right, middleY, endOfUp));
        DrawVertical(
            down, startOfDown, place.Bottom,
            InnerStart(left, middleY, startOfDown), InnerStart(right, middleY, startOfDown));
    }

    /// <summary>
    /// Where the lines in one direction begin and end in the middle of the cell. It depends on the two
    /// lines that cross them there. The middle is the near edge of a thin crossing line.
    /// </summary>
    private (double Start, double End) Crossing(
        double middle, char firstCrossing, char secondCrossing, char before, char after)
    {
        if (firstCrossing == Heavy || secondCrossing == Heavy)
        {
            (double heavyStart, double heavyEnd) = Edges(middle, isHeavy: true);
            return (heavyStart, heavyEnd);
        }
        bool isStraightCrossing = firstCrossing == secondCrossing;
        bool goesThrough = before == after;
        if (isStraightCrossing && !goesThrough && firstCrossing == Double)
        {
            // Ends at the nearest of the two lines, and leaves the space between them empty.
            return (middle + thickness, middle);
        }
        if (firstCrossing == Double || secondCrossing == Double)
        {
            return (middle - thickness, middle + 2 * thickness);
        }
        return (middle, middle + thickness);
    }

    /// <summary>
    /// A double line consists of two. The one on the side of a double crossing line stops early,
    /// because both of them turn the corner there.
    /// </summary>
    private static double InnerEnd(char crossing, double middle, double end) => crossing == Double ? middle : end;

    private double InnerStart(char crossing, double middle, double start)
    {
        return crossing == Double ? middle + thickness : start;
    }

    /// <summary>The last two values are for a double line: where its upper and its lower half have their inner end.</summary>
    private void DrawHorizontal(char kind, double left, double right, double upperInner, double lowerInner)
    {
        if (kind == None)
        {
            return;
        }
        if (kind != Double)
        {
            (double top, double bottom) = Edges(middleY, kind == Heavy);
            Fill(left, top, right, bottom);
            return;
        }
        bool touchesLeftEdge = left == place.Left;
        Fill(
            touchesLeftEdge ? left : upperInner, middleY - thickness,
            touchesLeftEdge ? upperInner : right, middleY);
        Fill(
            touchesLeftEdge ? left : lowerInner, middleY + thickness,
            touchesLeftEdge ? lowerInner : right, middleY + 2 * thickness);
    }

    /// <summary>The last two values are for a double line: where its left and its right half have their inner end.</summary>
    private void DrawVertical(char kind, double top, double bottom, double leftInner, double rightInner)
    {
        if (kind == None)
        {
            return;
        }
        if (kind != Double)
        {
            (double left, double right) = Edges(middleX, kind == Heavy);
            Fill(left, top, right, bottom);
            return;
        }
        bool touchesTopEdge = top == place.Top;
        Fill(
            middleX - thickness, touchesTopEdge ? top : leftInner,
            middleX, touchesTopEdge ? leftInner : bottom);
        Fill(
            middleX + thickness, touchesTopEdge ? top : rightInner,
            middleX + 2 * thickness, touchesTopEdge ? rightInner : bottom);
    }

    /// <summary>Both edges of a line. A heavy line is twice as thick.</summary>
    private (double Start, double End) Edges(double middle, bool isHeavy)
    {
        if (!isHeavy)
        {
            return (middle, middle + thickness);
        }
        double start = middle - Math.Floor(thickness / 2);
        return (start, start + 2 * thickness);
    }

    private void Fill(double left, double top, double right, double bottom)
    {
        if (right > left && bottom > top)
        {
            context.DrawRectangle(brush, null, new Rect(new Point(left, top), new Point(right, bottom)));
        }
    }

    // MARK: Other lines

    private void DrawDashes(int count, bool isHeavy, bool isHorizontal)
    {
        double start = isHorizontal ? place.Left : place.Top;
        double length = isHorizontal ? place.Width : place.Height;
        double gap = Math.Max(Math.Round(length / count / 3), 1);
        (double near, double far) = Edges(isHorizontal ? middleY : middleX, isHeavy);
        for (int i = 0; i < count; i++)
        {
            double dashStart = start + Math.Round(length * i / count);
            double dashEnd = start + Math.Round(length * (i + 1) / count) - gap;
            if (isHorizontal)
            {
                Fill(dashStart, near, dashEnd, far);
            }
            else
            {
                Fill(near, dashStart, far, dashEnd);
            }
        }
    }

    private void DrawRoundCorner(bool goesRight, bool goesDown)
    {
        var middle = new Point(middleX + thickness / 2, middleY + thickness / 2);
        double radius = Math.Min(place.Width, place.Height) / 2;
        double sideEdge = goesRight ? place.Right : place.Left;
        double otherEdge = goesDown ? place.Bottom : place.Top;
        double endOfCurveX = goesRight ? Math.Min(middle.X + radius, sideEdge) : Math.Max(middle.X - radius, sideEdge);
        double startOfCurveY = goesDown ? middle.Y + radius : middle.Y - radius;
        bool isClockwise = goesRight == goesDown;

        var shape = new StreamGeometry();
        using (StreamGeometryContext line = shape.Open())
        {
            line.BeginFigure(new Point(middle.X, otherEdge), isFilled: false, isClosed: false);
            line.LineTo(new Point(middle.X, startOfCurveY), isStroked: true, isSmoothJoin: true);
            line.ArcTo(
                new Point(endOfCurveX, middle.Y), new Size(radius, radius), rotationAngle: 0, isLargeArc: false,
                isClockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                isStroked: true, isSmoothJoin: true);
            line.LineTo(new Point(sideEdge, middle.Y), isStroked: true, isSmoothJoin: true);
        }
        shape.Freeze();
        context.DrawGeometry(null, new Pen(brush, thickness), shape);
    }

    private void DrawLine(Point start, Point end) => context.DrawLine(new Pen(brush, thickness), start, end);
}

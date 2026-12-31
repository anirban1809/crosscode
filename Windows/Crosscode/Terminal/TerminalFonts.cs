using System.Globalization;

namespace Crosscode;

/// <summary>How to draw the text of one cell.</summary>
internal abstract record TerminalGlyph
{
    /// <summary>One shape from a font. Neighbors like this can be drawn together, which is much faster.</summary>
    public sealed record Single(GlyphTypeface Font, ushort Number, double Size) : TerminalGlyph;

    /// <summary>Several shapes on top of each other, such as a letter with accents that the font has no single shape for.</summary>
    public sealed record Several(IReadOnlyList<GlyphRun> Parts, double Scale, double Baseline) : TerminalGlyph;
}

/// <summary>
/// The four versions of the terminal's font, and the size of one letter. Everything here is in
/// pixels of the screen. Whole pixels keep the letters sharp and leave no gaps between the rows.
/// </summary>
internal sealed class TerminalFonts
{
    private readonly TerminalFont regular;
    private readonly TerminalFont bold;
    private readonly TerminalFont italic;
    private readonly TerminalFont boldItalic;

    /// <summary>The scale says how many pixels one point of the layout has.</summary>
    public TerminalFonts(double textSize, double pixelScale)
    {
        TextSize = textSize;
        PixelScale = pixelScale;
        double size = textSize * pixelScale;
        regular = new TerminalFont(FontStyles.Normal, FontWeights.Normal, size);
        bold = new TerminalFont(FontStyles.Normal, FontWeights.Bold, size);
        italic = new TerminalFont(FontStyles.Italic, FontWeights.Normal, size);
        boldItalic = new TerminalFont(FontStyles.Italic, FontWeights.Bold, size);

        // All letters are equally wide in a code font.
        CellWidth = WholePixels(regular.LetterWidth);
        CellHeight = WholePixels(regular.LineHeight);
        Baseline = WholePixels(regular.Baseline);
        HeightOfSmallLetters = regular.HeightOfSmallLetters;
        LineThickness = WholePixels(pixelScale);
    }

    public double TextSize { get; }
    public double PixelScale { get; }
    public double CellWidth { get; }
    public double CellHeight { get; }
    /// <summary>How far the bottom of the letters is from the top of the row.</summary>
    public double Baseline { get; }
    /// <summary>The height of an x.</summary>
    public double HeightOfSmallLetters { get; }
    public double LineThickness { get; }

    public TerminalFont FontFor(TerminalTextStyle style)
    {
        if (style.IsBold)
        {
            return style.IsItalic ? boldItalic : bold;
        }
        return style.IsItalic ? italic : regular;
    }

    /// <summary>A length in the layout, in pixels. Never zero, so that thin lines stay visible.</summary>
    public double Pixels(double length) => WholePixels(length * PixelScale);

    private static double WholePixels(double length)
    {
        return Math.Max(Math.Round(length, MidpointRounding.AwayFromZero), 1);
    }
}

/// <summary>One version of the font, such as the bold one, together with the fonts that help out.</summary>
internal sealed class TerminalFont
{
    /// <summary>A program can print any character there is, so this must not grow forever.</summary>
    private const int LargestCacheSize = 20_000;

    private static readonly FontFamily FontsForOtherCharacters =
        new($"{Theme.CodeFont.Source}, Segoe UI Emoji, Segoe UI Symbol");

    private readonly double size;
    private readonly GlyphTypeface font;
    private readonly Typeface fontsForOtherCharacters;
    private readonly Dictionary<(string Text, double Width), TerminalGlyph> knownGlyphs = [];

    public TerminalFont(FontStyle style, FontWeight weight, double size)
    {
        this.size = size;
        font = FindFont(style, weight);
        fontsForOtherCharacters = new Typeface(FontsForOtherCharacters, style, weight, FontStretches.Normal);
    }

    public double LetterWidth => font.AdvanceWidths[font.CharacterToGlyphMap['M']] * size;
    public double LineHeight => font.Height * size;
    public double Baseline => font.Baseline * size;
    public double HeightOfSmallLetters => font.XHeight * size;

    private static GlyphTypeface FindFont(FontStyle style, FontWeight weight)
    {
        FontFamily[] families = [Theme.CodeFont, new FontFamily("Consolas"), new FontFamily("Courier New")];
        foreach (FontFamily family in families)
        {
            var typeface = new Typeface(family, style, weight, FontStretches.Normal);
            if (typeface.TryGetGlyphTypeface(out GlyphTypeface found) && found.CharacterToGlyphMap.ContainsKey('M'))
            {
                return found;
            }
        }
        throw new CrosscodeError(
            "Could not find a font for the terminal. Install the font Consolas again, which is a part of Windows.");
    }

    /// <summary>The width is the room that the text has, in pixels.</summary>
    public TerminalGlyph GlyphFor(string text, double width)
    {
        if (knownGlyphs.TryGetValue((text, width), out TerminalGlyph? knownGlyph))
        {
            return knownGlyph;
        }
        if (knownGlyphs.Count >= LargestCacheSize)
        {
            knownGlyphs.Clear();
        }
        TerminalGlyph glyph = FindInFont(text) ?? FindInOtherFonts(text, width);
        knownGlyphs[(text, width)] = glyph;
        return glyph;
    }

    /// <summary>Returns null when the font can't draw this text with one shape.</summary>
    private TerminalGlyph? FindInFont(string text)
    {
        if (text.Length == 1 && font.CharacterToGlyphMap.TryGetValue(text[0], out ushort number))
        {
            return new TerminalGlyph.Single(font, number, size);
        }
        return null;
    }

    /// <summary>For a character such as an emoji. WPF finds a font that has it.</summary>
    private TerminalGlyph FindInOtherFonts(string text, double width)
    {
        const double onePixelPerUnit = 1;
        var line = new FormattedText(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, fontsForOtherCharacters, size,
            Brushes.Black, onePixelPerUnit);
        // Drawing it on paper that nobody sees shows which shapes WPF has chosen.
        var paper = new DrawingGroup();
        using (DrawingContext context = paper.Open())
        {
            context.DrawText(line, new Point(0, 0));
        }
        List<GlyphRun> parts = [];
        AddGlyphs(paper, parts);

        // Shapes from other fonts are often wider than a letter here, and would cover their neighbor.
        double textWidth = line.WidthIncludingTrailingWhitespace;
        double scale = textWidth > width ? width / textWidth : 1;
        if (parts.Count == 1 && IsOneSimpleShape(parts[0]))
        {
            return new TerminalGlyph.Single(
                parts[0].GlyphTypeface, parts[0].GlyphIndices[0], parts[0].FontRenderingEmSize * scale);
        }
        return new TerminalGlyph.Several(parts, scale, line.Baseline);
    }

    private static bool IsOneSimpleShape(GlyphRun part)
    {
        bool isMoved = part.GlyphOffsets is { Count: > 0 } offsets && offsets[0] != default;
        return part.GlyphIndices.Count == 1 && !isMoved && !part.IsSideways;
    }

    private static void AddGlyphs(DrawingGroup group, List<GlyphRun> parts)
    {
        foreach (Drawing drawing in group.Children)
        {
            if (drawing is DrawingGroup innerGroup)
            {
                AddGlyphs(innerGroup, parts);
            }
            else if (drawing is GlyphRunDrawing { GlyphRun: { } part })
            {
                parts.Add(part);
            }
        }
    }
}

using System.Globalization;
using System.Windows.Media.TextFormatting;

namespace Crosscode;

/// <summary>Turns a TextLook into the fonts and brushes that WPF draws with. Equal looks share them.</summary>
internal static class TextLooks
{
    /// <summary>Only used for rules that all languages share, such as where a line may end.</summary>
    internal static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    private static readonly Dictionary<TextLook, TextRunProperties> KnownLooks = [];

    static TextLooks()
    {
        // The brushes have the colors of the theme that is in use.
        Theme.Changed += KnownLooks.Clear;
    }

    public static TextRunProperties PropertiesOf(TextLook look)
    {
        if (!KnownLooks.TryGetValue(look, out TextRunProperties? properties))
        {
            properties = new LookProperties(look);
            KnownLooks[look] = properties;
        }
        return properties;
    }

    /// <summary>How wide a text is on one line.</summary>
    public static double WidthOf(string text, TextLook look)
    {
        const double pixelsPerPoint = 1;
        TextRunProperties properties = PropertiesOf(look);
        var formatted = new FormattedText(
            text, Culture, FlowDirection.LeftToRight, properties.Typeface, look.Size, properties.ForegroundBrush,
            pixelsPerPoint);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private sealed class LookProperties : TextRunProperties
    {
        public LookProperties(TextLook look)
        {
            FontFamily family = look.UsesCodeFont ? Theme.CodeFont : Theme.TextFont;
            FontStyle style = look.IsItalic ? FontStyles.Italic : FontStyles.Normal;
            Typeface = new Typeface(family, style, look.Weight, FontStretches.Normal);
            FontRenderingEmSize = look.Size;
            ForegroundBrush = Theme.Brush(look.Color);
            TextDecorations = MakeDecorations(look);
            TypographyProperties = look.UsesCodeFont ? SeparateCharacters.Shared : null;
        }

        public override Typeface Typeface { get; }
        public override double FontRenderingEmSize { get; }
        public override double FontHintingEmSize => FontRenderingEmSize;
        public override TextDecorationCollection? TextDecorations { get; }
        public override Brush ForegroundBrush { get; }
        public override Brush? BackgroundBrush => null;
        public override CultureInfo CultureInfo => Culture;
        public override TextEffectCollection? TextEffects => null;
        public override TextRunTypographyProperties? TypographyProperties { get; }

        private static TextDecorationCollection? MakeDecorations(TextLook look)
        {
            if (!look.IsUnderlined && !look.IsStruckThrough)
            {
                return null;
            }
            var decorations = new TextDecorationCollection();
            if (look.IsUnderlined)
            {
                decorations.Add(System.Windows.TextDecorations.Underline);
            }
            if (look.IsStruckThrough)
            {
                decorations.Add(System.Windows.TextDecorations.Strikethrough);
            }
            decorations.Freeze();
            return decorations;
        }
    }

    /// <summary>
    /// Code fonts can join characters, so ":=" looks like one symbol. This turns that off, because a
    /// reviewer must see the exact characters. WPF wants an answer about everything else a font can do too.
    /// </summary>
    private sealed class SeparateCharacters : TextRunTypographyProperties
    {
        public static readonly SeparateCharacters Shared = new();

        public override bool StandardLigatures => false;
        public override bool ContextualLigatures => false;
        public override bool ContextualAlternates => false;

        // Everything below is what WPF does for normal text.
        public override bool DiscretionaryLigatures => false;
        public override bool HistoricalLigatures => false;
        public override bool HistoricalForms => false;
        public override bool Kerning => true;
        public override bool CapitalSpacing => false;
        public override bool CaseSensitiveForms => false;
        public override bool SlashedZero => false;
        public override bool MathematicalGreek => false;
        public override bool EastAsianExpertForms => false;
        public override bool StylisticSet1 => false;
        public override bool StylisticSet2 => false;
        public override bool StylisticSet3 => false;
        public override bool StylisticSet4 => false;
        public override bool StylisticSet5 => false;
        public override bool StylisticSet6 => false;
        public override bool StylisticSet7 => false;
        public override bool StylisticSet8 => false;
        public override bool StylisticSet9 => false;
        public override bool StylisticSet10 => false;
        public override bool StylisticSet11 => false;
        public override bool StylisticSet12 => false;
        public override bool StylisticSet13 => false;
        public override bool StylisticSet14 => false;
        public override bool StylisticSet15 => false;
        public override bool StylisticSet16 => false;
        public override bool StylisticSet17 => false;
        public override bool StylisticSet18 => false;
        public override bool StylisticSet19 => false;
        public override bool StylisticSet20 => false;
        public override int StandardSwashes => 0;
        public override int ContextualSwashes => 0;
        public override int StylisticAlternates => 0;
        public override int AnnotationAlternates => 0;
        public override FontVariants Variants => FontVariants.Normal;
        public override FontCapitals Capitals => FontCapitals.Normal;
        public override FontFraction Fraction => FontFraction.Normal;
        public override FontNumeralStyle NumeralStyle => FontNumeralStyle.Normal;
        public override FontNumeralAlignment NumeralAlignment => FontNumeralAlignment.Normal;
        public override FontEastAsianWidths EastAsianWidths => FontEastAsianWidths.Normal;
        public override FontEastAsianLanguage EastAsianLanguage => FontEastAsianLanguage.Normal;
    }
}

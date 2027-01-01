namespace Crosscode;

/// <summary>The sets of colors that the user can choose from. Each one has a light and a dark version.</summary>
public enum AppColorScheme
{
    Crosscode,
    Catppuccin,
    Gruvbox,
    Neutral,
    Nord,
    Solarized
}

public static class AppColorSchemes
{
    public static readonly AppColorScheme[] All = Enum.GetValues<AppColorScheme>();

    public static string Label(this AppColorScheme scheme) => scheme.ToString();

    internal static ThemeColors Colors(this AppColorScheme scheme)
    {
        return scheme switch
        {
            AppColorScheme.Catppuccin => Catppuccin,
            AppColorScheme.Gruvbox => Gruvbox,
            AppColorScheme.Neutral => Neutral,
            AppColorScheme.Nord => Nord,
            AppColorScheme.Solarized => Solarized,
            _ => Standard
        };
    }

    // These follow the well-known schemes with the same names. Some of the original colors are
    // too weak for small text, so here those are a bit darker on light, or lighter on dark.
    private static readonly ThemeColors Standard = new();

    private static readonly ThemeColors Catppuccin = ThemeColors.Mixed(
        light: new BaseColors
        {
            Window = 0xEFF1F5, Sidebar = 0xE6E9EF, Raised = 0xFFFFFF, CodeBlock = 0xE6E9EF,
            Ink = 0x4C4F69, Soft = 0x5C5F77, Faint = 0x65677C, Accent = 0xDF8E1D,
            Red = 0xBF0E34, Orange = 0xB74301, Yellow = 0x915D13, Green = 0x2E731F,
            Teal = 0x127479, Blue = 0x0E5BF4, Purple = 0x8737EF, Pink = 0xBE1D93
        },
        dark: new BaseColors
        {
            Window = 0x1E1E2E, Sidebar = 0x181825, Raised = 0x313244, CodeBlock = 0x181825,
            Ink = 0xCDD6F4, Soft = 0xA6ADC8, Faint = 0x949AB3, Accent = 0xF9E2AF,
            Red = 0xF38BA8, Orange = 0xFAB387, Yellow = 0xF9E2AF, Green = 0xA6E3A1,
            Teal = 0x94E2D5, Blue = 0x89B4FA, Purple = 0xCBA6F7, Pink = 0xF5C2E7
        });

    private static readonly ThemeColors Gruvbox = ThemeColors.Mixed(
        light: new BaseColors
        {
            Window = 0xFBF1C7, Sidebar = 0xF2E5BC, Raised = 0xFFF9DE, CodeBlock = 0xF2E5BC,
            Ink = 0x3C3836, Soft = 0x665C54, Faint = 0x70645A, Accent = 0xD79921,
            Red = 0x9D0006, Orange = 0xAF3A03, Yellow = 0x8D5C10, Green = 0x6A660C,
            Teal = 0x3C7050, Blue = 0x076678, Purple = 0x8F3F71, Pink = 0x9B4D71
        },
        dark: new BaseColors
        {
            Window = 0x282828, Sidebar = 0x1D2021, Raised = 0x3C3836, CodeBlock = 0x1D2021,
            Ink = 0xEBDBB2, Soft = 0xBDAE93, Faint = 0xAEA08C, Accent = 0xFABD2F,
            Red = 0xFC6B5A, Orange = 0xFE8019, Yellow = 0xFABD2F, Green = 0xB8BB26,
            Teal = 0x8EC07C, Blue = 0x83A598, Purple = 0xD3869B, Pink = 0xE8A5B8
        });

    /// <summary>White, black and grays with some blue. The glow has the color of the sidebar, so nobody sees it.</summary>
    private static readonly ThemeColors Neutral = ThemeColors.Mixed(
        light: new BaseColors
        {
            Window = 0xFFFFFF, Sidebar = 0xF9F9F9, Raised = 0xFFFFFF, CodeBlock = 0xF7F7F7,
            Ink = 0x0D0D0D, Soft = 0x5F5F5F, Faint = 0x6F6F6F, Accent = 0x0285FF,
            Red = 0xC92A24, Orange = 0xAE4A06, Yellow = 0x856000, Green = 0x007A30,
            Teal = 0x0B7480, Blue = 0x0B66C2, Purple = 0x8A3FC7, Pink = 0xB02F78,
            RemovedRow = 0xFDECEA, AddedRow = 0xE6F6EB, SelectedCode = 0xE3F1FF, Tint = 0xF9F9F9, OnAccent = 0xFFFFFF
        },
        dark: new BaseColors
        {
            Window = 0x181818, Sidebar = 0x202020, Raised = 0x2A2A2A, CodeBlock = 0x1F1F1F,
            Ink = 0xF2F2F2, Soft = 0xAFAFAF, Faint = 0x9A9A9A, Accent = 0x339CFF,
            Red = 0xFF8583, Orange = 0xFFB27A, Yellow = 0xE6C35C, Green = 0x40C977,
            Teal = 0x5CC8D0, Blue = 0x7CC0FF, Purple = 0xC79BF2, Pink = 0xF29AC4,
            SelectedCode = 0x1B3044, Tint = 0x202020
        });

    private static readonly ThemeColors Nord = ThemeColors.Mixed(
        light: new BaseColors
        {
            Window = 0xF4F6F9, Sidebar = 0xE5E9F0, Raised = 0xFFFFFF, CodeBlock = 0xECEFF4,
            Ink = 0x2E3440, Soft = 0x4C566A, Faint = 0x5F697E, Accent = 0xDDA63A,
            Red = 0xA64650, Orange = 0xA3522C, Yellow = 0x86631C, Green = 0x556F40,
            Teal = 0x44706F, Blue = 0x4B6B92, Purple = 0x885A7F, Pink = 0x9A507E
        },
        dark: new BaseColors
        {
            Window = 0x2E3440, Sidebar = 0x272C36, Raised = 0x373E4C, CodeBlock = 0x272C36,
            Ink = 0xD8DEE9, Soft = 0xB3BCCB, Faint = 0xA3ADBF, Accent = 0xEBCB8B,
            Red = 0xE6979E, Orange = 0xDC9A7A, Yellow = 0xEBCB8B, Green = 0xA3BE8C,
            Teal = 0x8FBCBB, Blue = 0x82A2C2, Purple = 0xB894B1, Pink = 0xD3A5C6
        });

    private static readonly ThemeColors Solarized = ThemeColors.Mixed(
        light: new BaseColors
        {
            Window = 0xFDF6E3, Sidebar = 0xF3ECD9, Raised = 0xFFFDF5, CodeBlock = 0xF5EEDC,
            Ink = 0x2F464E, Soft = 0x52666D, Faint = 0x5A6E75, Accent = 0xD9A60A,
            Red = 0xC32421, Orange = 0xBA4514, Yellow = 0x866500, Green = 0x606E00,
            Teal = 0x1F7770, Blue = 0x1E70A9, Purple = 0x5C62BE, Pink = 0xC42B75
        },
        dark: new BaseColors
        {
            Window = 0x002B36, Sidebar = 0x00242D, Raised = 0x073642, CodeBlock = 0x00242D,
            Ink = 0xB4C1C1, Soft = 0x97A5A5, Faint = 0x8B9B9D, Accent = 0xD9A60A,
            Red = 0xE66B69, Orange = 0xE96833, Yellow = 0xB58900, Green = 0x90A500,
            Teal = 0x2AA198, Blue = 0x3496DA, Purple = 0x8589CE, Pink = 0xDE67A0, RemovedRow = 0x3B2B33
        });

}

/// <summary>A color with a version for light and one for dark windows, such as 0xFCFEFC.</summary>
internal readonly record struct ColorPair(int Light, int Dark);

/// <summary>
/// All colors of one color scheme. The values here are the ones of the standard scheme, Crosscode.
/// Its dark text is light gray, because pure white on dark is tiring to read.
/// </summary>
internal sealed record ThemeColors
{
    public ColorPair Window { get; init; } = new(0xFCFEFC, 0x191D1C);
    public ColorPair Sidebar { get; init; } = new(0xF1F5F1, 0x121615);
    public ColorPair Tint { get; init; } = new(0x35CE7D, 0x35CE7D);
    public ColorPair Raised { get; init; } = new(0xFFFFFF, 0x242726);
    public ColorPair Bubble { get; init; } = new(0xEDF0ED, 0x2A2D2C);
    public ColorPair Hover { get; init; } = new(0xE7EBE7, 0x222625);
    public ColorPair Selected { get; init; } = new(0xDDE2DD, 0x2C302F);
    public ColorPair CodeBlock { get; init; } = new(0xF5F7F5, 0x131615);
    public ColorPair Ink { get; init; } = new(0x17181B, 0xC8C9CC);
    public ColorPair Soft { get; init; } = new(0x5D6068, 0x9A9CA3);
    public ColorPair Faint { get; init; } = new(0x74777F, 0x8A8D95);
    public ColorPair OnInk { get; init; } = new(0xFFFFFF, 0x17181B);
    public ColorPair Line { get; init; } = new(0xE0E4E0, 0x2D3130);
    public ColorPair Border { get; init; } = new(0xCBD0CB, 0x414645);
    public ColorPair SelectedCode { get; init; } = new(0xDDF1E5, 0x213A2D);
    public ColorPair Track { get; init; } = new(0xDADFDA, 0x343837);
    public ColorPair RaisedChoice { get; init; } = new(0xFFFFFF, 0x4B504E);
    public ColorPair SwitchOff { get; init; } = new(0xB0B5B0, 0x4B504E);
    public ColorPair SwitchKnob { get; init; } = new(0xFFFFFF, 0xE1E2E4);
    public ColorPair Accent { get; init; } = new(0xFFC61A, 0xEBB92E);
    public ColorPair OnAccent { get; init; } = new(0x17181B, 0x17181B);
    public ColorPair Note { get; init; } = new(0xFFF5D1, 0x2A2616);
    public ColorPair NoteLine { get; init; } = new(0xECD68A, 0x57491D);
    public ColorPair AddedRow { get; init; } = new(0xE4F6E6, 0x18301F);
    public ColorPair RemovedRow { get; init; } = new(0xFDE8E6, 0x381E1E);
    public ColorPair Good { get; init; } = new(0x1B7F37, 0x6DB583);
    public ColorPair Bad { get; init; } = new(0xC5291F, 0xDC857E);
    public ColorPair LineNumber { get; init; } = new(0x8C8F8C, 0x6F727A);
    public ColorPair Keyword { get; init; } = new(0x8A2FA8, 0xB792D4);
    public ColorPair String { get; init; } = new(0xA14A00, 0xCF9C6E);
    public ColorPair Function { get; init; } = new(0x1B4FC4, 0x82A6E3);
    public ColorPair FolderIcon { get; init; } = new(0x7FA38D, 0x6F8F7D);
    public ColorPair BlueIcon { get; init; } = new(0x2F6FC9, 0x7FA9DE);
    public ColorPair TealIcon { get; init; } = new(0x0B7F92, 0x67B3C0);
    public ColorPair GreenIcon { get; init; } = new(0x2C8247, 0x79B88C);
    public ColorPair YellowIcon { get; init; } = new(0x8F6A00, 0xCDB05C);
    public ColorPair OrangeIcon { get; init; } = new(0xBC5312, 0xD6966B);
    public ColorPair RedIcon { get; init; } = new(0xBF3A35, 0xD9857F);
    public ColorPair PinkIcon { get; init; } = new(0xB03A7C, 0xCF8AB0);
    public ColorPair PurpleIcon { get; init; } = new(0x7748B8, 0xAE94D6);
    public ColorPair TerminalBlack { get; init; } = new(0x17181B, 0x414645);
    public ColorPair TerminalWhite { get; init; } = new(0x5D6068, 0xC8C9CC);
    public ColorPair TerminalBrightWhite { get; init; } = new(0x8C8F8C, 0xFFFFFF);

    /// <summary>
    /// For the parts of the context meter, in this order. They are the same in every scheme,
    /// because they were chosen so that color-blind people can tell neighbors apart.
    /// </summary>
    public ColorPair Meter1 { get; init; } = new(0x257DE0, 0x338CED);
    public ColorPair Meter2 { get; init; } = new(0xF47230, 0xE76624);
    public ColorPair Meter3 { get; init; } = new(0x00B894, 0x00A888);
    public ColorPair Meter4 { get; init; } = new(0xF2A600, 0xD28E05);
    public ColorPair Meter5 { get; init; } = new(0xEE7FAC, 0xE24D8B);
    public ColorPair Meter6 { get; init; } = new(0x008A17, 0x0AAC23);

    /// <summary>Mixes all colors of a scheme from a few base colors.</summary>
    public static ThemeColors Mixed(BaseColors light, BaseColors dark)
    {
        // Takes the same color from the light and the dark version.
        ColorPair Same(Func<BaseColors, int> part) => new(part(light), part(dark));

        // The background of the window, with some of another color in it.
        ColorPair WindowMixed(Func<BaseColors, int> part, double share)
        {
            return new ColorPair(Mix(light.Window, part(light), share), Mix(dark.Window, part(dark), share));
        }

        const int darkText = 0x17181B;
        return new ThemeColors
        {
            Window = Same(colors => colors.Window),
            Sidebar = Same(colors => colors.Sidebar),
            Tint = Same(colors => colors.Tint ?? colors.Green),
            Raised = Same(colors => colors.Raised),
            Bubble = WindowMixed(colors => colors.Ink, 0.08),
            Hover = WindowMixed(colors => colors.Ink, 0.07),
            Selected = WindowMixed(colors => colors.Ink, 0.13),
            CodeBlock = Same(colors => colors.CodeBlock),

            Ink = Same(colors => colors.Ink),
            Soft = Same(colors => colors.Soft),
            Faint = Same(colors => colors.Faint),
            OnInk = Same(colors => colors.Window),
            Line = WindowMixed(colors => colors.Ink, 0.12),
            Border = WindowMixed(colors => colors.Ink, 0.23),
            SelectedCode = Same(colors => colors.SelectedCode ?? Mix(colors.Window, colors.Green, 0.17)),
            Track = WindowMixed(colors => colors.Ink, 0.15),

            RaisedChoice = new ColorPair(light.Raised, Mix(dark.Window, dark.Ink, 0.29)),
            SwitchOff = WindowMixed(colors => colors.Ink, 0.32),

            Accent = Same(colors => colors.Accent),
            OnAccent = Same(colors => colors.OnAccent ?? darkText),
            Note = WindowMixed(colors => colors.Accent, 0.12),
            NoteLine = WindowMixed(colors => colors.Accent, 0.4),

            AddedRow = Same(colors => colors.AddedRow ?? Mix(colors.Window, colors.Green, 0.13)),
            RemovedRow = new ColorPair(
                light.RemovedRow ?? Mix(light.Window, light.Red, 0.13),
                dark.RemovedRow ?? Mix(dark.Window, dark.Red, 0.13)),
            Good = Same(colors => colors.Green),
            Bad = Same(colors => colors.Red),

            LineNumber = WindowMixed(colors => colors.Faint, 0.8),
            Keyword = Same(colors => colors.Purple),
            String = Same(colors => colors.Orange),
            Function = Same(colors => colors.Blue),

            FolderIcon = Same(colors => colors.Faint),
            BlueIcon = Same(colors => colors.Blue),
            TealIcon = Same(colors => colors.Teal),
            GreenIcon = Same(colors => colors.Green),
            YellowIcon = Same(colors => colors.Yellow),
            OrangeIcon = Same(colors => colors.Orange),
            RedIcon = Same(colors => colors.Red),
            PinkIcon = Same(colors => colors.Pink),
            PurpleIcon = Same(colors => colors.Purple),

            TerminalBlack = new ColorPair(light.Ink, Mix(dark.Window, dark.Ink, 0.23)),
            TerminalWhite = new ColorPair(light.Soft, dark.Ink),
            TerminalBrightWhite = new ColorPair(light.Faint, 0xFFFFFF),
        };
    }

    /// <summary>A share of 0 gives the first color, and a share of 1 gives the second one.</summary>
    private static int Mix(int first, int second, double share)
    {
        int result = 0;
        // Red, green and blue each have eight bits of the number.
        foreach (int shift in new[] { 16, 8, 0 })
        {
            double firstPart = (first >> shift) & 0xFF;
            double secondPart = (second >> shift) & 0xFF;
            double mixedPart = firstPart + (secondPart - firstPart) * share;
            result += (int)Math.Round(mixedPart, MidpointRounding.AwayFromZero) << shift;
        }
        return result;
    }
}

/// <summary>
/// The colors that a scheme has to choose itself, for either light or dark. Text in any of
/// these colors has to be easy to read on Window, Sidebar, Raised and CodeBlock.
/// </summary>
internal sealed record BaseColors
{
    // Backgrounds
    public required int Window { get; init; }
    public required int Sidebar { get; init; }
    /// <summary>For boxes that lie on top of the window, such as menus.</summary>
    public required int Raised { get; init; }
    public required int CodeBlock { get; init; }

    // Text, from strong to weak
    public required int Ink { get; init; }
    public required int Soft { get; init; }
    public required int Faint { get; init; }

    /// <summary>Marks what needs attention. There can be dark text on top of it.</summary>
    public required int Accent { get; init; }

    public required int Red { get; init; }
    public required int Orange { get; init; }
    public required int Yellow { get; init; }
    public required int Green { get; init; }
    public required int Teal { get; init; }
    public required int Blue { get; init; }
    public required int Purple { get; init; }
    public required int Pink { get; init; }

    /// <summary>Behind removed lines. Only needed when some red in the window color does not look red.</summary>
    public int? RemovedRow { get; init; }
    /// <summary>Behind added lines. Null means some green in the window color.</summary>
    public int? AddedRow { get; init; }
    /// <summary>Behind lines of code that the user selected. Null means some green in the window color.</summary>
    public int? SelectedCode { get; init; }
    /// <summary>The faint glow behind everything else. Null means that it is green.</summary>
    public int? Tint { get; init; }
    /// <summary>Text on top of the accent color. Null means that it is dark.</summary>
    public int? OnAccent { get; init; }
}

namespace Crosscode;

/// <summary>Goes from the colors of the app to the ones that the terminal works with.</summary>
internal static class TerminalTheme
{
    /// <summary>Has to be called again when the window changes between light and dark, or gets another color scheme.</summary>
    public static TerminalColors Colors()
    {
        // In the order that terminal programs use. See TerminalColors.Named.
        ThemeColor[] named =
        [
            Theme.TerminalBlack, Theme.Bad, Theme.Good, Theme.YellowIcon,
            Theme.Function, Theme.Keyword, Theme.TealIcon, Theme.TerminalWhite,
            Theme.Faint, Theme.RedIcon, Theme.GreenIcon, Theme.OrangeIcon,
            Theme.BlueIcon, Theme.PinkIcon, Theme.TealIcon, Theme.TerminalBrightWhite
        ];
        return new TerminalColors
        {
            Text = ColorOf(Theme.Ink),
            Background = ColorOf(Theme.Window),
            Named = named.Select(ColorOf).ToValueList(),
            IsDark = Theme.IsDark
        };
    }

    public static TerminalColor ColorOf(ThemeColor color)
    {
        Color shownColor = Theme.ColorOf(color);
        return new TerminalColor(shownColor.R, shownColor.G, shownColor.B);
    }

    /// <summary>A color between two others. A share of 1 gives the first one.</summary>
    public static TerminalColor Mix(TerminalColor first, TerminalColor second, double shareOfFirst)
    {
        return new TerminalColor(
            Mix(first.Red, second.Red, shareOfFirst),
            Mix(first.Green, second.Green, shareOfFirst),
            Mix(first.Blue, second.Blue, shareOfFirst));
    }

    private static byte Mix(byte first, byte second, double shareOfFirst)
    {
        return (byte)Math.Round(first * shareOfFirst + second * (1 - shareOfFirst));
    }
}

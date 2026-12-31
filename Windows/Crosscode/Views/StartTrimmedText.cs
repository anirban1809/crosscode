namespace Crosscode;

/// <summary>
/// One line of text that leaves out its start when there is not enough room. For the folder that a
/// file is in, because the last folders say the most.
/// </summary>
internal sealed class StartTrimmedText : Decorator
{
    private const string Dots = "...";
    private static readonly Size Endless = new(double.PositiveInfinity, double.PositiveInfinity);

    private readonly TextBlock shownText;
    private readonly string wholeText;

    public StartTrimmedText(string text, double size, ThemeColor color)
    {
        wholeText = text;
        shownText = Ui.Text(text, size, color);
        Child = shownText;
    }

    protected override Size MeasureOverride(Size available)
    {
        if (WidthOf(wholeText) > available.Width)
        {
            // Halves the range until it has found the largest number of characters that fits.
            int fittingCount = 0;
            int tooLargeCount = wholeText.Length;
            while (tooLargeCount - fittingCount > 1)
            {
                int count = (fittingCount + tooLargeCount) / 2;
                if (WidthOf(Dots + wholeText.Last(count)) <= available.Width)
                {
                    fittingCount = count;
                }
                else
                {
                    tooLargeCount = count;
                }
            }
            shownText.Text = Dots + wholeText.Last(fittingCount);
        }
        shownText.Measure(available);
        return shownText.DesiredSize;
    }

    private double WidthOf(string text)
    {
        shownText.Text = text;
        shownText.Measure(Endless);
        return shownText.DesiredSize.Width;
    }
}

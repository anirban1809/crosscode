namespace Crosscode;

/// <summary>
/// One line of text that leaves out its middle when there is not enough room.
/// For paths, because the end of a path says the most.
/// </summary>
internal sealed class MiddleTrimmedText : Decorator
{
    private const string Dots = "...";

    private readonly TextBlock shownText;
    private string wholeText = "";

    public MiddleTrimmedText(Func<string> text, double size = Ui.NormalTextSize, ThemeColor? color = null)
    {
        shownText = Ui.Text("", size, color);
        Child = shownText;
        this.Watch(view =>
        {
            view.wholeText = text();
            view.InvalidateMeasure();
        });
    }

    protected override Size MeasureOverride(Size available)
    {
        Size size = MeasureText(wholeText);
        if (size.Width <= available.Width)
        {
            return size;
        }
        // Halves the range until it has found the largest number of characters that fits.
        int fittingCount = 0;
        int tooLargeCount = wholeText.Length;
        while (tooLargeCount - fittingCount > 1)
        {
            int count = (fittingCount + tooLargeCount) / 2;
            if (MeasureText(LeaveOutMiddle(count)).Width <= available.Width)
            {
                fittingCount = count;
            }
            else
            {
                tooLargeCount = count;
            }
        }
        MeasureText(LeaveOutMiddle(fittingCount));
        shownText.Measure(available);
        return shownText.DesiredSize;
    }

    private Size MeasureText(string text)
    {
        shownText.Text = text;
        shownText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return shownText.DesiredSize;
    }

    /// <summary>Keeps this many characters, half of them at each end.</summary>
    private string LeaveOutMiddle(int keptCount)
    {
        int startCount = keptCount / 2;
        return wholeText.First(startCount) + Dots + wholeText.Last(keptCount - startCount);
    }
}

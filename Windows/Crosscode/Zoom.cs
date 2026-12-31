namespace Crosscode;

/// <summary>Makes everything in the window larger or smaller, like the zoom of a web browser.</summary>
public static class Zoom
{
    public const double NormalPercent = 100;
    public const double StepPercent = 10;
    private const double SmallestPercent = 80;
    private const double LargestPercent = 200;

    /// <summary>1 means normal size, and 1.5 means one and a half times as large.</summary>
    public static double Scale => AppSettings.ZoomPercent / NormalPercent;

    /// <summary>The largest zoom at which the smallest window still fits on this screen.</summary>
    public static double LargestUsablePercent
    {
        get
        {
            Rect screen = SystemParameters.WorkArea;
            double largestScale = Math.Min(
                screen.Width / Layout.SmallestWindow.Width, screen.Height / Layout.SmallestWindow.Height);
            double stepCount = Math.Floor(largestScale * NormalPercent / StepPercent);
            return Math.Clamp(stepCount * StepPercent, NormalPercent, LargestPercent);
        }
    }

    public static double SmallestUsablePercent => SmallestPercent;

    public static void Change(double amount)
    {
        AppSettings.ZoomPercent = Math.Clamp(
            AppSettings.ZoomPercent + amount, SmallestPercent, LargestUsablePercent);
    }

    public static void Reset() => AppSettings.ZoomPercent = NormalPercent;
}

namespace Crosscode;

/// <summary>
/// Gets several versions of the same content, from the widest to the narrowest, and shows the first one
/// that fits next to what is around it. When none does, it shows the last one.
/// </summary>
public sealed class FirstThatFits : Panel
{
    private UIElement? chosenVersion;

    public FirstThatFits(params UIElement[] versions)
    {
        foreach (UIElement version in versions)
        {
            Children.Add(version);
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        // WPF stores sizes with a tiny rounding error.
        const double tolerance = 0.5;
        chosenVersion = null;
        foreach (UIElement version in InternalChildren)
        {
            version.Measure(new Size(double.PositiveInfinity, available.Height));
            if (chosenVersion is null && version.DesiredSize.Width <= available.Width + tolerance)
            {
                chosenVersion = version;
            }
        }
        if (chosenVersion is null && InternalChildren.Count > 0)
        {
            chosenVersion = InternalChildren[^1];
            // Lets its texts end in dots.
            chosenVersion.Measure(available);
        }
        return chosenVersion?.DesiredSize ?? default;
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (UIElement version in InternalChildren)
        {
            version.Arrange(new Rect(final));
            // A hidden version keeps its size, so that this can choose it again when there is more room.
            // The mouse, the keyboard and screen readers skip it.
            version.Visibility = version == chosenVersion ? Visibility.Visible : Visibility.Hidden;
        }
        return final;
    }
}

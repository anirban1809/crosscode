namespace Crosscode;

/// <summary>
/// Puts views next to or below each other, with the same space between them.
/// A view that grows gets the space that the others leave. A view that shrinks is only as
/// large as it needs, but gives up space when there is not enough, so that its text ends in dots.
/// </summary>
public class Stack : Panel
{
    public static readonly DependencyProperty GrowsProperty = DependencyProperty.RegisterAttached(
        "Grows", typeof(bool), typeof(Stack),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty ShrinksProperty = DependencyProperty.RegisterAttached(
        "Shrinks", typeof(bool), typeof(Stack),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(Stack),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool IsRow { get; init; }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        double availableLength = IsRow ? available.Width : available.Height;
        double availableBreadth = IsRow ? available.Height : available.Width;
        List<UIElement> views = VisibleViews();
        double usedLength = Spacing * Math.Max(views.Count - 1, 0);
        double breadth = 0;

        // First the views with a fixed size, then those that shrink, and last those that take the rest.
        foreach (UIElement view in views.Where(view => !Grows(view) && !Shrinks(view)))
        {
            view.Measure(MakeSize(double.PositiveInfinity, availableBreadth));
            usedLength += LengthOf(view);
            breadth = Math.Max(breadth, BreadthOf(view));
        }
        foreach (UIElement view in views.Where(view => !Grows(view) && Shrinks(view)))
        {
            view.Measure(MakeSize(Math.Max(availableLength - usedLength, 0), availableBreadth));
            usedLength += LengthOf(view);
            breadth = Math.Max(breadth, BreadthOf(view));
        }
        List<UIElement> growingViews = views.Where(Grows).ToList();
        double share = Math.Max(availableLength - usedLength, 0) / Math.Max(growingViews.Count, 1);
        foreach (UIElement view in growingViews)
        {
            view.Measure(MakeSize(share, availableBreadth));
            usedLength += LengthOf(view);
            breadth = Math.Max(breadth, BreadthOf(view));
        }
        return MakeSize(usedLength, breadth);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double finalLength = IsRow ? final.Width : final.Height;
        double finalBreadth = IsRow ? final.Height : final.Width;
        List<UIElement> views = VisibleViews();
        double fixedLength = Spacing * Math.Max(views.Count - 1, 0);
        int growingCount = 0;
        foreach (UIElement view in views)
        {
            if (Grows(view))
            {
                growingCount += 1;
            }
            else
            {
                fixedLength += LengthOf(view);
            }
        }
        double share = Math.Max(finalLength - fixedLength, 0) / Math.Max(growingCount, 1);

        double position = 0;
        foreach (UIElement view in views)
        {
            double length = Grows(view) ? share : LengthOf(view);
            Point start = IsRow ? new Point(position, 0) : new Point(0, position);
            view.Arrange(new Rect(start, MakeSize(length, finalBreadth)));
            position += length + Spacing;
        }
        return final;
    }

    private List<UIElement> VisibleViews()
    {
        List<UIElement> views = [];
        foreach (UIElement view in InternalChildren)
        {
            if (view.Visibility == Visibility.Collapsed)
            {
                // WPF expects every view to be measured, also those that take no space.
                view.Measure(default);
                continue;
            }
            views.Add(view);
        }
        return views;
    }

    private static bool Grows(UIElement view) => (bool)view.GetValue(GrowsProperty);
    private static bool Shrinks(UIElement view) => (bool)view.GetValue(ShrinksProperty);
    private double LengthOf(UIElement view) => IsRow ? view.DesiredSize.Width : view.DesiredSize.Height;
    private double BreadthOf(UIElement view) => IsRow ? view.DesiredSize.Height : view.DesiredSize.Width;
    private Size MakeSize(double length, double breadth) => IsRow ? new Size(length, breadth) : new Size(breadth, length);
}

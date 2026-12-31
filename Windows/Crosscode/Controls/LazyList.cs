using System.Collections.ObjectModel;
using System.Windows.Automation.Peers;

namespace Crosscode;

/// <summary>
/// A list that scrolls, and only makes the rows that are on screen. For lists that can have thousands of rows.
/// Two rows must never have equal items.
/// </summary>
public sealed class LazyList<TItem> : ItemsControl where TItem : notnull
{
    /// <summary>Changing more rows than this one by one takes longer than starting again.</summary>
    private const int MostSingleChanges = 200;
    /// <summary>
    /// When a view asks how high this list would like to be, the answer must not be the height of all
    /// rows, because they would all be made to find out. No screen shows more than this.
    /// </summary>
    private const double LargestHeight = 4_000;

    private readonly Func<TItem, UIElement> makeView;
    private ObservableCollection<TItem> items = [];

    public LazyList(Func<TItem, UIElement> makeView)
    {
        this.makeView = makeView;
        Focusable = false;
        MaxHeight = LargestHeight;
        ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        Template = MakeTemplate();
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        ItemsSource = items;
    }

    private static ControlTemplate MakeTemplate()
    {
        var scroller = new FrameworkElementFactory(typeof(ScrollViewer));
        scroller.SetValue(ScrollViewer.CanContentScrollProperty, true);
        scroller.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroller.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroller.SetValue(FocusableProperty, false);
        scroller.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        return new ControlTemplate(typeof(ItemsControl)) { VisualTree = scroller };
    }

    /// <summary>Rows that stay the same keep their views, and the list stays where the user scrolled to.</summary>
    public void Show(IReadOnlyList<TItem> newItems)
    {
        int smallestCount = Math.Min(items.Count, newItems.Count);
        int sameAtStart = 0;
        while (sameAtStart < smallestCount && items[sameAtStart].Equals(newItems[sameAtStart]))
        {
            sameAtStart += 1;
        }
        int sameAtEnd = 0;
        while (sameAtEnd < smallestCount - sameAtStart && items[^(sameAtEnd + 1)].Equals(newItems[^(sameAtEnd + 1)]))
        {
            sameAtEnd += 1;
        }

        int removedCount = items.Count - sameAtStart - sameAtEnd;
        int addedCount = newItems.Count - sameAtStart - sameAtEnd;
        if (removedCount + addedCount > MostSingleChanges)
        {
            items = new ObservableCollection<TItem>(newItems);
            ItemsSource = items;
            return;
        }
        for (int i = 0; i < removedCount; i++)
        {
            items.RemoveAt(sameAtStart);
        }
        for (int i = 0; i < addedCount; i++)
        {
            items.Insert(sameAtStart + i, newItems[sameAtStart + i]);
        }
    }

    public void ScrollToTop()
    {
        if (VisualTreeHelper.GetChildrenCount(this) > 0 && VisualTreeHelper.GetChild(this, 0) is ScrollViewer scroller)
        {
            scroller.ScrollToTop();
        }
    }

    /// <summary>
    /// A screen reader reads the views in the rows. The usual list would first read the
    /// item behind each row, which has no name for people.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    // MARK: Rows

    /// <summary>The place for the view of one item.</summary>
    private sealed class Row : Decorator;

    protected override bool IsItemItsOwnContainerOverride(object item) => false;

    protected override DependencyObject GetContainerForItemOverride() => new Row();

    protected override void PrepareContainerForItemOverride(DependencyObject container, object item)
    {
        base.PrepareContainerForItemOverride(container, item);
        // The list asks for a row while it is being measured, and that must not depend on what the row reads.
        ((Row)container).Child = Watcher.WithoutWatching(() => makeView((TItem)item));
    }

    protected override void ClearContainerForItemOverride(DependencyObject container, object item)
    {
        var row = (Row)container;
        Watching.StopEverythingIn(row.Child);
        row.Child = null;
        base.ClearContainerForItemOverride(container, item);
    }
}

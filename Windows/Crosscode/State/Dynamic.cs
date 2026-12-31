namespace Crosscode;

/// <summary>
/// A place for content that can change completely, such as the page that is open.
/// It makes new content only when the key has changed. The content then updates itself.
/// </summary>
public sealed class Dynamic : Decorator
{
    /// <summary>Shows nothing when the content is null.</summary>
    public static Dynamic Show<TKey>(Func<TKey> key, Func<TKey, UIElement?> makeContent)
    {
        var place = new Dynamic();
        bool isFirstTime = true;
        TKey? shownKey = default;
        place.Watch(_ =>
        {
            TKey newKey = key();
            if (!isFirstTime && EqualityComparer<TKey?>.Default.Equals(shownKey, newKey))
            {
                return;
            }
            isFirstTime = false;
            shownKey = newKey;
            place.Replace(Watcher.WithoutWatching(() => makeContent(newKey)));
        });
        return place;
    }

    /// <summary>Shows the content only while the condition is true.</summary>
    public static Dynamic When(Func<bool> condition, Func<UIElement> makeContent)
    {
        return Show(condition, isTrue => isTrue ? makeContent() : null);
    }

    /// <summary>
    /// Makes the content again each time that any value it used changes.
    /// Only for small parts without text fields, because those would lose what was typed.
    /// </summary>
    public static Dynamic Redraw(Func<UIElement?> makeContent)
    {
        var place = new Dynamic();
        place.Watch(_ => place.Replace(makeContent()));
        return place;
    }

    private void Replace(UIElement? newContent)
    {
        Watching.StopEverythingIn(Child);
        Child = newContent;
        // An empty place must not get the space that a stack leaves between its parts.
        Visibility = newContent is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

/// <summary>Shows one view for each item in a list. Views stay when their item changes, moves or stays the same.</summary>
public static class Repeat
{
    private sealed record Entry<TItem>(State<TItem> Item, UIElement View);

    /// <summary>
    /// Fills the panel. Each view gets a State with its item, which changes when the list has
    /// a newer version of the item with the same key.
    /// </summary>
    public static TPanel ForEach<TPanel, TItem, TKey>(
        this TPanel panel, Func<IEnumerable<TItem>> items, Func<TItem, TKey> key, Func<State<TItem>, UIElement> makeView)
        where TPanel : Panel where TKey : notnull
    {
        Dictionary<TKey, Entry<TItem>> shownEntries = [];
        return panel.Watch(_ =>
        {
            Dictionary<TKey, Entry<TItem>> newEntries = [];
            List<UIElement> views = [];
            foreach (TItem item in items())
            {
                TKey itemKey = key(item);
                if (newEntries.ContainsKey(itemKey))
                {
                    continue;
                }
                if (shownEntries.TryGetValue(itemKey, out Entry<TItem>? entry))
                {
                    entry.Item.Value = item;
                }
                else
                {
                    entry = Watcher.WithoutWatching(() =>
                    {
                        var state = new State<TItem>(item);
                        return new Entry<TItem>(state, makeView(state));
                    });
                }
                newEntries[itemKey] = entry;
                views.Add(entry.View);
            }
            foreach ((TKey itemKey, Entry<TItem> entry) in shownEntries)
            {
                if (!newEntries.ContainsKey(itemKey))
                {
                    Watching.StopEverythingIn(entry.View);
                    panel.Children.Remove(entry.View);
                }
            }
            shownEntries = newEntries;
            Arrange(panel, views);
        });
    }

    /// <summary>Only moves the views that are in the wrong place, so that the others keep the keyboard.</summary>
    private static void Arrange(Panel panel, List<UIElement> views)
    {
        for (int index = 0; index < views.Count; index++)
        {
            UIElement view = views[index];
            if (index < panel.Children.Count && ReferenceEquals(panel.Children[index], view))
            {
                continue;
            }
            panel.Children.Remove(view);
            panel.Children.Insert(index, view);
        }
    }
}

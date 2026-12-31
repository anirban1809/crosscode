namespace Crosscode;

public static class ShownValues
{
    /// <summary>
    /// Calls the action with the value that is there now, and again when it has become another one.
    /// For values that come from a session, because a session changes many times while its agent works,
    /// and most of those changes are about something else.
    /// </summary>
    public static T Shows<T, TValue>(this T view, Func<TValue> read, Action<TValue> show) where T : FrameworkElement
    {
        show(Watcher.WithoutWatching(read));
        return view.OnChange(read, show);
    }
}

using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>One value that views can depend on.</summary>
internal sealed class Signal
{
    /// <summary>Weak, so that a view that is gone does not stay in memory because of a value it used.</summary>
    private readonly HashSet<WeakReference<Watcher>> watchers = [];

    public void Add(Watcher watcher) => watchers.Add(watcher.WeakSelf);
    public void Remove(Watcher watcher) => watchers.Remove(watcher.WeakSelf);

    public void Notify()
    {
        foreach (WeakReference<Watcher> reference in watchers.ToList())
        {
            if (reference.TryGetTarget(out Watcher? watcher))
            {
                watcher.Schedule();
            }
            else
            {
                watchers.Remove(reference);
            }
        }
    }
}

/// <summary>
/// Runs a piece of code, and runs it again each time one of the values it used has changed.
/// Several changes in a row lead to one run, right before the window is drawn again.
/// </summary>
internal sealed class Watcher
{
    /// <summary>The one that is running now. Values that are read belong to it.</summary>
    [ThreadStatic]
    internal static Watcher? Current;

    private static long lastNumber;
    private static readonly SortedDictionary<long, Watcher> Waiting = [];
    private static bool isRunPlanned;

    internal readonly WeakReference<Watcher> WeakSelf;
    /// <summary>Views are made from the outside in, so running in this order updates parents first.</summary>
    private readonly long number;
    private readonly Action action;
    private readonly HashSet<Signal> usedSignals = [];
    private bool isStopped;
    private bool hasMissedChange;

    public Watcher(Action action)
    {
        this.action = action;
        WeakSelf = new WeakReference<Watcher>(this);
        lastNumber += 1;
        number = lastNumber;
    }

    public void DependOn(Signal signal)
    {
        if (usedSignals.Add(signal))
        {
            signal.Add(this);
        }
    }

    public void Run()
    {
        ForgetSignals();
        hasMissedChange = false;
        Watcher? outerWatcher = Current;
        Current = this;
        try
        {
            action();
        }
        finally
        {
            Current = outerWatcher;
        }
    }

    public void Schedule()
    {
        if (isStopped)
        {
            hasMissedChange = true;
            return;
        }
        Waiting[number] = this;
        if (!isRunPlanned)
        {
            isRunPlanned = true;
            // Lower than normal work, so that all changes made by one piece of work count together.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.DataBind, RunWaiting);
        }
    }

    private static void RunWaiting()
    {
        isRunPlanned = false;
        while (Waiting.Count > 0)
        {
            (long firstNumber, Watcher watcher) = Waiting.First();
            Waiting.Remove(firstNumber);
            if (!watcher.isStopped)
            {
                watcher.Run();
            }
        }
    }

    /// <summary>For a view that is not on screen any more.</summary>
    public void Stop()
    {
        if (isStopped)
        {
            return;
        }
        isStopped = true;
        ForgetSignals();
        // It no longer hears of changes, so it has to look again when it comes back.
        hasMissedChange = true;
        Waiting.Remove(number);
    }

    public void Resume()
    {
        isStopped = false;
        if (hasMissedChange)
        {
            Run();
        }
    }

    /// <summary>Reads values without depending on them.</summary>
    public static T WithoutWatching<T>(Func<T> read)
    {
        Watcher? outerWatcher = Current;
        Current = null;
        try
        {
            return read();
        }
        finally
        {
            Current = outerWatcher;
        }
    }

    private void ForgetSignals()
    {
        foreach (Signal signal in usedSignals)
        {
            signal.Remove(this);
        }
        usedSignals.Clear();
    }
}

/// <summary>Connects views to the values they show.</summary>
public static class Watching
{
    private sealed class WatcherList
    {
        public readonly List<Watcher> Watchers = [];
    }

    private static readonly ConditionalWeakTable<FrameworkElement, WatcherList> WatchersByElement = [];

    /// <summary>
    /// Runs the code now, and again each time a value that it used has changed.
    /// This ends when the element leaves the window.
    /// </summary>
    public static T Watch<T>(this T element, Action<T> update) where T : FrameworkElement
    {
        // The element keeps the watcher alive, and the watcher must not keep the element alive.
        var watcher = new Watcher(() => update(element));
        if (!WatchersByElement.TryGetValue(element, out WatcherList? list))
        {
            list = new WatcherList();
            WatchersByElement.Add(element, list);
            element.Loaded += (_, _) => ResumeAll(element);
            element.Unloaded += (_, _) => StopAll(element);
        }
        list.Watchers.Add(watcher);
        watcher.Run();
        return element;
    }

    /// <summary>Calls the action when the value changes, but not for the value that it has now.</summary>
    public static T OnChange<T, TValue>(this T element, Func<TValue> read, Action<TValue> action)
        where T : FrameworkElement
    {
        bool isFirstTime = true;
        TValue? earlierValue = default;
        return element.Watch(_ =>
        {
            TValue newValue = read();
            bool isSame = EqualityComparer<TValue?>.Default.Equals(earlierValue, newValue);
            bool shouldCall = !isFirstTime && !isSame;
            isFirstTime = false;
            earlierValue = newValue;
            if (shouldCall)
            {
                Watcher.WithoutWatching(() =>
                {
                    action(newValue);
                    return true;
                });
            }
        });
    }

    private static void ResumeAll(FrameworkElement element)
    {
        if (WatchersByElement.TryGetValue(element, out WatcherList? list))
        {
            foreach (Watcher watcher in list.Watchers.ToList())
            {
                watcher.Resume();
            }
        }
    }

    private static void StopAll(FrameworkElement element)
    {
        if (WatchersByElement.TryGetValue(element, out WatcherList? list))
        {
            foreach (Watcher watcher in list.Watchers)
            {
                watcher.Stop();
            }
        }
    }

    /// <summary>
    /// Stops a view and everything in it right away. WPF reports later that a view has left the window,
    /// and until then it could ask for something that no longer exists.
    /// </summary>
    internal static void StopEverythingIn(DependencyObject? root)
    {
        if (root is null)
        {
            return;
        }
        if (root is FrameworkElement element)
        {
            StopAll(element);
        }
        if (root is not Visual)
        {
            return;
        }
        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            StopEverythingIn(VisualTreeHelper.GetChild(root, i));
        }
        // Content that was never drawn is not in the visual tree yet.
        if (childCount == 0 && root is ContentControl { Content: DependencyObject content })
        {
            StopEverythingIn(content);
        }
    }
}

/// <summary>Work for the thread of the window.</summary>
public static class WindowThread
{
    /// <summary>Runs this on the window's thread, after what it is doing now. Can be called from any thread.</summary>
    public static void Post(Action action)
    {
        Application.Current?.Dispatcher.BeginInvoke(action);
    }

    /// <summary>Starts work that nobody waits for. Its errors must be handled inside.</summary>
    public static async void Start(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            // Someone stopped it on purpose.
        }
    }
}

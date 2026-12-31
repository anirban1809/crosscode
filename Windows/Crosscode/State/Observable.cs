using System.Runtime.CompilerServices;

namespace Crosscode;

/// <summary>
/// Remembers which parts of the window used a value, so that they can be brought up to date
/// when it changes. Only the thread of the window may use this.
/// </summary>
public abstract class Observable
{
    private readonly Dictionary<string, Signal> signals = [];

    /// <summary>Reads a value. Example: public string Title { get => Get(field); set => Set(ref field, value); } = "";</summary>
    protected T Get<T>(T value, [CallerMemberName] string name = "")
    {
        if (Watcher.Current is { } watcher)
        {
            watcher.DependOn(SignalFor(name));
        }
        return value;
    }

    /// <summary>Changes a value. Nothing happens when it stays the same.</summary>
    protected bool Set<T>(ref T storedValue, T newValue, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(storedValue, newValue))
        {
            return false;
        }
        storedValue = newValue;
        NoteChange(name);
        return true;
    }

    /// <summary>For a value that is not stored in a property, such as an entry in a dictionary.</summary>
    protected void NoteUse(string name)
    {
        Watcher.Current?.DependOn(SignalFor(name));
    }

    protected void NoteChange(string name)
    {
        if (signals.TryGetValue(name, out Signal? signal))
        {
            signal.Notify();
        }
    }

    private Signal SignalFor(string name)
    {
        if (!signals.TryGetValue(name, out Signal? signal))
        {
            signal = new Signal();
            signals[name] = signal;
        }
        return signal;
    }
}

/// <summary>One value that can change, for the state of a single view.</summary>
public sealed class State<T>(T startValue) : Observable
{
    private T storedValue = startValue;

    public T Value
    {
        get => Get(storedValue);
        set => Set(ref storedValue, value);
    }

    public Bound<T> Bind() => new(() => Value, newValue => Value = newValue);
}

/// <summary>Lets a control show and change a value that belongs to someone else.</summary>
public sealed record Bound<T>(Func<T> Read, Action<T> Write)
{
    public T Value
    {
        get => Read();
        set => Write(value);
    }
}

/// <summary>
/// Values that are found by a key, such as one per session. Reading an entry only
/// depends on that entry, so a change in one session leaves the views of the others alone.
/// </summary>
public sealed class ObservableMap<TKey, TValue> : Observable where TKey : notnull
{
    private const string AllKeys = "all keys";
    private readonly Dictionary<TKey, TValue> entries = [];

    /// <summary>Null (or zero, or false) when there is no such entry. Setting null removes the entry.</summary>
    public TValue? this[TKey key]
    {
        get
        {
            NoteUse(key.ToString()!);
            return entries.GetValueOrDefault(key);
        }
        set
        {
            TValue? earlierValue = entries.GetValueOrDefault(key);
            if (value is null)
            {
                entries.Remove(key);
            }
            else
            {
                entries[key] = value;
            }
            if (!EqualityComparer<TValue?>.Default.Equals(earlierValue, value))
            {
                NoteChange(key.ToString()!);
                NoteChange(AllKeys);
            }
        }
    }

    public bool ContainsKey(TKey key)
    {
        NoteUse(key.ToString()!);
        return entries.ContainsKey(key);
    }

    /// <summary>All keys at this moment. Safe to use while entries are removed.</summary>
    public List<TKey> Keys
    {
        get
        {
            NoteUse(AllKeys);
            return entries.Keys.ToList();
        }
    }

    public List<TValue> Values
    {
        get
        {
            NoteUse(AllKeys);
            return entries.Values.ToList();
        }
    }
}

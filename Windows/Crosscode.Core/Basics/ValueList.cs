using System.Collections;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>
/// A list that never changes. Two lists are equal when their items are equal.
/// Each change gives a new list, so another thread can keep reading the old one safely.
/// </summary>
[CollectionBuilder(typeof(ValueList), nameof(ValueList.Create))]
[JsonConverter(typeof(ValueListConverterFactory))]
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>
{
    public static readonly ValueList<T> Empty = new(ImmutableArray<T>.Empty);

    private readonly ImmutableArray<T> items;

    internal ValueList(ImmutableArray<T> items)
    {
        this.items = items;
    }

    public int Count => items.Length;
    public bool IsEmpty => items.Length == 0;
    public T this[int index] => items[index];

    public ValueList<T> Adding(T item) => new(items.Add(item));
    public ValueList<T> AddingAll(IEnumerable<T> newItems) => new(items.AddRange(newItems));
    public ValueList<T> Inserting(int index, T item) => new(items.Insert(index, item));
    public ValueList<T> Replacing(int index, T item) => new(items.SetItem(index, item));
    public ValueList<T> RemovingAt(int index) => new(items.RemoveAt(index));
    public ValueList<T> RemovingLast() => new(items.RemoveAt(items.Length - 1));
    public ValueList<T> RemovingWhere(Predicate<T> shouldRemove) => new(items.RemoveAll(shouldRemove));

    /// <summary>Replaces one item with a changed copy of it.</summary>
    public ValueList<T> Updating(int index, Func<T, T> change) => Replacing(index, change(items[index]));

    /// <summary>The position of the first match, or null when there is none.</summary>
    public int? IndexWhere(Func<T, bool> isMatch)
    {
        for (int index = 0; index < items.Length; index++)
        {
            if (isMatch(items[index]))
            {
                return index;
            }
        }
        return null;
    }

    public bool Equals(ValueList<T>? other)
    {
        if (other is null)
        {
            return false;
        }
        // The same storage always has the same items. This keeps comparing long chats fast.
        return items == other.items || items.SequenceEqual(other.items);
    }

    public override bool Equals(object? other) => Equals(other as ValueList<T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (T item in items)
        {
            hash.Add(item);
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(ValueList<T>? left, ValueList<T>? right) => Equals(left, right);
    public static bool operator !=(ValueList<T>? left, ValueList<T>? right) => !Equals(left, right);

    public ImmutableArray<T>.Enumerator GetEnumerator() => items.GetEnumerator();
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)items).GetEnumerator();
}

public static class ValueList
{
    /// <summary>Lets code write a list as [one, two].</summary>
    public static ValueList<T> Create<T>(ReadOnlySpan<T> items)
    {
        return items.Length == 0 ? ValueList<T>.Empty : new ValueList<T>(ImmutableArray.Create(items));
    }

    public static ValueList<T> ToValueList<T>(this IEnumerable<T> items) => new(items.ToImmutableArray());
}

internal sealed class ValueListConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueList<>);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
    {
        Type converter = typeof(ValueListConverter<>).MakeGenericType(type.GetGenericArguments());
        return (JsonConverter)Activator.CreateInstance(converter)!;
    }
}

internal sealed class ValueListConverter<T> : JsonConverter<ValueList<T>>
{
    public override ValueList<T> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        List<T>? items = JsonSerializer.Deserialize<List<T>>(ref reader, options);
        return items is null ? ValueList<T>.Empty : items.ToValueList();
    }

    public override void Write(Utf8JsonWriter writer, ValueList<T> list, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (T item in list)
        {
            JsonSerializer.Serialize(writer, item, options);
        }
        writer.WriteEndArray();
    }
}

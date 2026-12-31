using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>
/// Values that are found by a key. It never changes: each change gives a new map.
/// Two maps are equal when they have equal keys and values.
/// </summary>
[JsonConverter(typeof(ValueMapConverterFactory))]
public sealed class ValueMap<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>, IEquatable<ValueMap<TKey, TValue>>
    where TKey : notnull
{
    public static readonly ValueMap<TKey, TValue> Empty = new(ImmutableDictionary<TKey, TValue>.Empty);

    private readonly ImmutableDictionary<TKey, TValue> entries;

    internal ValueMap(ImmutableDictionary<TKey, TValue> entries)
    {
        this.entries = entries;
    }

    public int Count => entries.Count;
    public TValue this[TKey key] => entries[key];
    public IEnumerable<TKey> Keys => entries.Keys;
    public IEnumerable<TValue> Values => entries.Values;
    public bool ContainsKey(TKey key) => entries.ContainsKey(key);
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value) => entries.TryGetValue(key, out value);

    /// <summary>Adds a value, or replaces the one with the same key.</summary>
    public ValueMap<TKey, TValue> Setting(TKey key, TValue value) => new(entries.SetItem(key, value));
    public ValueMap<TKey, TValue> Removing(TKey key) => new(entries.Remove(key));

    public bool Equals(ValueMap<TKey, TValue>? other)
    {
        if (other is null || other.Count != Count)
        {
            return false;
        }
        foreach ((TKey key, TValue value) in entries)
        {
            bool hasSameValue = other.entries.TryGetValue(key, out TValue? otherValue)
                && EqualityComparer<TValue>.Default.Equals(value, otherValue);
            if (!hasSameValue)
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? other) => Equals(other as ValueMap<TKey, TValue>);
    // The order of the entries is not fixed, so the number of entries has to be enough here.
    public override int GetHashCode() => entries.Count;
    public static bool operator ==(ValueMap<TKey, TValue>? left, ValueMap<TKey, TValue>? right) => Equals(left, right);
    public static bool operator !=(ValueMap<TKey, TValue>? left, ValueMap<TKey, TValue>? right) => !Equals(left, right);

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => entries.GetEnumerator();
}

public static class ValueMap
{
    public static ValueMap<TKey, TValue> ToValueMap<TKey, TValue>(this IEnumerable<KeyValuePair<TKey, TValue>> entries)
        where TKey : notnull
    {
        return new ValueMap<TKey, TValue>(entries.ToImmutableDictionary());
    }
}

internal sealed class ValueMapConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueMap<,>);

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
    {
        Type converter = typeof(ValueMapConverter<,>).MakeGenericType(type.GetGenericArguments());
        return (JsonConverter)Activator.CreateInstance(converter)!;
    }
}

internal sealed class ValueMapConverter<TKey, TValue> : JsonConverter<ValueMap<TKey, TValue>> where TKey : notnull
{
    public override ValueMap<TKey, TValue> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        Dictionary<TKey, TValue>? entries = JsonSerializer.Deserialize<Dictionary<TKey, TValue>>(ref reader, options);
        return entries is null ? ValueMap<TKey, TValue>.Empty : entries.ToValueMap();
    }

    public override void Write(Utf8JsonWriter writer, ValueMap<TKey, TValue> map, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(writer, map.ToDictionary(), options);
    }
}

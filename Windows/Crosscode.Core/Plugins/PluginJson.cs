using System.Text.Json;

namespace Crosscode.Core;

internal enum PluginJsonProblem
{
    NotJson,
    Missing,
    WrongKind,
    /// <summary>The right kind of value, but not one that Crosscode knows. Example: a color "pink".</summary>
    UnknownValue
}

/// <summary>Says which part of a plugin's JSON is wrong, so that its maker can find it.</summary>
internal sealed class PluginJsonError(PluginJsonProblem problem, string place) : Exception
{
    public PluginJsonProblem Problem { get; } = problem;

    /// <summary>Example: "permissions.commands". Empty when it is about everything.</summary>
    public string Place { get; } = place;

    /// <summary>Example: "commands"</summary>
    public string LastName => Place[(Place.LastIndexOf('.') + 1)..];

    /// <summary>What is wrong, as the end of a sentence that starts with the name of the file.</summary>
    public string Explanation => Problem switch
    {
        PluginJsonProblem.NotJson => "this is not valid JSON.",
        PluginJsonProblem.Missing => $"\"{LastName}\" is missing.",
        PluginJsonProblem.WrongKind when Place == "" => "this has to be an object, such as { \"version\": 1 }.",
        PluginJsonProblem.WrongKind => $"\"{Place}\" has the wrong kind of value.",
        _ => $"\"{Place}\" has a value that Crosscode does not know."
    };
}

/// <summary>
/// An object in JSON from a plugin. Unlike the helpers in Json.cs, a wrong value is an error here
/// and not the same as a missing one.
/// </summary>
internal sealed class PluginJsonObject
{
    private readonly JsonElement values;
    private readonly string place;

    private PluginJsonObject(JsonElement value, string place)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new PluginJsonError(PluginJsonProblem.WrongKind, place);
        }
        values = value;
        this.place = place;
    }

    public static PluginJsonObject Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = PluginValue.MaxJsonDepth });
            // The copy can still be used after the document is closed.
            return new PluginJsonObject(document.RootElement.Clone(), "");
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new PluginJsonError(PluginJsonProblem.NotJson, "");
        }
    }

    // MARK: One value

    public string Text(string name) => ReadText(Find(name), PlaceOf(name));
    public string? OptionalText(string name) => FindOptional(name) is { } value ? ReadText(value, PlaceOf(name)) : null;

    public bool Flag(string name) => ReadFlag(Find(name), PlaceOf(name));
    public bool? OptionalFlag(string name) => FindOptional(name) is { } value ? ReadFlag(value, PlaceOf(name)) : null;

    public double Number(string name)
    {
        JsonElement value = Find(name);
        if (value.ValueKind != JsonValueKind.Number)
        {
            throw new PluginJsonError(PluginJsonProblem.WrongKind, PlaceOf(name));
        }
        double number = value.GetDouble();
        if (!double.IsFinite(number))
        {
            throw new PluginJsonError(PluginJsonProblem.UnknownValue, PlaceOf(name));
        }
        return number;
    }

    public int Whole(string name)
    {
        double number = Number(name);
        bool isWhole = number == Math.Floor(number) && number >= int.MinValue && number <= int.MaxValue;
        if (!isWhole)
        {
            throw new PluginJsonError(PluginJsonProblem.UnknownValue, PlaceOf(name));
        }
        return (int)number;
    }

    /// <summary>One of the names of an enum, with a small first letter.</summary>
    public TChoice Choice<TChoice>(string name) where TChoice : struct, Enum
    {
        return ReadChoice<TChoice>(Text(name), PlaceOf(name));
    }

    public TChoice? OptionalChoice<TChoice>(string name) where TChoice : struct, Enum
    {
        return OptionalText(name) is { } text ? ReadChoice<TChoice>(text, PlaceOf(name)) : null;
    }

    /// <summary>Nothing when it is missing.</summary>
    public PluginValue Value(string name)
    {
        return FindOptional(name)?.Deserialize<PluginValue>(PluginValue.JsonOptions) ?? new PluginValue.Nothing();
    }

    // MARK: More than one value

    public PluginJsonObject Object(string name) => new(Find(name), PlaceOf(name));

    public PluginJsonObject? OptionalObject(string name)
    {
        return FindOptional(name) is { } value ? new PluginJsonObject(value, PlaceOf(name)) : null;
    }

    public List<PluginJsonObject> Objects(string name)
    {
        List<PluginJsonObject> objects = [];
        foreach ((JsonElement item, string itemPlace) in ReadItems(Find(name), PlaceOf(name)))
        {
            objects.Add(new PluginJsonObject(item, itemPlace));
        }
        return objects;
    }

    public ValueList<string> Texts(string name)
    {
        List<string> texts = [];
        foreach ((JsonElement item, string itemPlace) in ReadItems(Find(name), PlaceOf(name)))
        {
            texts.Add(ReadText(item, itemPlace));
        }
        return texts.ToValueList();
    }

    public bool Has(string name) => FindOptional(name) is not null;
    public bool HasText(string name) => FindOptional(name)?.ValueKind == JsonValueKind.String;

    public IEnumerable<string> Names => values.EnumerateObject().Select(property => property.Name);

    // MARK: Reading

    private string PlaceOf(string name) => place == "" ? name : $"{place}.{name}";

    private JsonElement Find(string name)
    {
        if (values.TryGetProperty(name, out JsonElement value))
        {
            return value;
        }
        throw new PluginJsonError(PluginJsonProblem.Missing, PlaceOf(name));
    }

    /// <summary>Null when it is missing. "null" in the JSON means the same.</summary>
    private JsonElement? FindOptional(string name)
    {
        bool isThere = values.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null;
        return isThere ? value : null;
    }

    private static List<(JsonElement Item, string Place)> ReadItems(JsonElement value, string place)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new PluginJsonError(PluginJsonProblem.WrongKind, place);
        }
        List<(JsonElement, string)> items = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            items.Add((item, $"{place}.Index {items.Count}"));
        }
        return items;
    }

    private static string ReadText(JsonElement value, string place)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new PluginJsonError(PluginJsonProblem.WrongKind, place);
        }
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // JavaScript can cut an emoji in half, and half an emoji is not text.
            throw new PluginJsonError(PluginJsonProblem.WrongKind, place);
        }
    }

    private static bool ReadFlag(JsonElement value, string place)
    {
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new PluginJsonError(PluginJsonProblem.WrongKind, place)
        };
    }

    private static TChoice ReadChoice<TChoice>(string text, string place) where TChoice : struct, Enum
    {
        foreach (TChoice choice in Enum.GetValues<TChoice>())
        {
            if (JsonNamingPolicy.CamelCase.ConvertName(choice.ToString()) == text)
            {
                return choice;
            }
        }
        throw new PluginJsonError(PluginJsonProblem.UnknownValue, place);
    }
}

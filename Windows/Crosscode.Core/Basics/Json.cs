using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>Reads JSON from other programs. A missing or unexpected value is null, never an error.</summary>
public static class Json
{
    /// <summary>For files that Crosscode writes, and for answers that follow a schema.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Values that are worked out from other values don't belong in a file.
        IgnoreReadOnlyProperties = true,
        // An agent may give the parts of an answer in any order.
        AllowOutOfOrderMetadataProperties = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions OneLineOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Without this, a name that is there twice would only give an error later, when someone asks for a value.
    /// </summary>
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };

    /// <summary>Reads text such as one line from a program. Null when it is not a JSON object.</summary>
    public static JsonObject? ReadObject(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Writes JSON without line breaks, for programs that read one message per line.</summary>
    public static string ToLine(this JsonNode node) => node.ToJsonString(OneLineOptions);

    public static JsonObject? Object(this JsonObject? parent, string name) => parent?[name] as JsonObject;

    /// <summary>The objects in a list. Empty when there is no such list.</summary>
    public static List<JsonObject> Objects(this JsonObject? parent, string name)
    {
        return parent?[name] is JsonArray list ? list.OfType<JsonObject>().ToList() : [];
    }

    /// <summary>The texts in a list. Empty when there is no such list.</summary>
    public static List<string> Texts(this JsonObject? parent, string name)
    {
        List<string> texts = [];
        if (parent?[name] is JsonArray list)
        {
            foreach (JsonNode? item in list)
            {
                if (ReadValue(item, JsonValueKind.String) is { } value)
                {
                    texts.Add(value.GetValue<string>());
                }
            }
        }
        return texts;
    }

    public static string? Text(this JsonObject? parent, string name)
    {
        return ReadValue(parent?[name], JsonValueKind.String)?.GetValue<string>();
    }

    public static double? Number(this JsonObject? parent, string name)
    {
        JsonValue? value = ReadValue(parent?[name], JsonValueKind.Number);
        if (value is null)
        {
            return null;
        }
        // A number made in code can be an int, and a number from text can be anything.
        return double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static int? Whole(this JsonObject? parent, string name)
    {
        double? number = parent.Number(name);
        bool fits = number >= int.MinValue && number <= int.MaxValue;
        return fits ? (int)number!.Value : null;
    }

    public static bool? Flag(this JsonObject? parent, string name)
    {
        JsonValue? value = ReadValue(parent?[name], JsonValueKind.True) ?? ReadValue(parent?[name], JsonValueKind.False);
        return value?.GetValue<bool>();
    }

    private static JsonValue? ReadValue(JsonNode? node, JsonValueKind kind)
    {
        return node is JsonValue value && value.GetValueKind() == kind ? value : null;
    }
}

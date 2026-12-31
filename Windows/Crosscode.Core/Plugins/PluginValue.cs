using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>Any value that a plugin's script can hold. The names follow the everyday words for them.</summary>
[JsonConverter(typeof(PluginValueConverter))]
public abstract record PluginValue
{
    public sealed record Nothing : PluginValue;
    public sealed record YesOrNo(bool Value) : PluginValue;
    public sealed record Number(double Value) : PluginValue;
    public sealed record Text(string Value) : PluginValue;
    public sealed record List(ValueList<PluginValue> Values) : PluginValue;
    public sealed record Fields(ValueMap<string, PluginValue> Values) : PluginValue;

    /// <summary>
    /// One value goes over one line. Missing parts are errors, because these values come from a script.
    /// </summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = MaxJsonDepth
    };

    /// <summary>How many lists and objects can be inside each other. Without a limit, reading could crash.</summary>
    internal const int MaxJsonDepth = 512;

    /// <summary>Null when this is not a text.</summary>
    public string? AsText => (this as Text)?.Value;

    /// <summary>Reads the text that JavaScript makes with JSON.stringify.</summary>
    internal static PluginValue ReadJson(string json) => JsonSerializer.Deserialize<PluginValue>(json, JsonOptions)!;

    internal string Json() => JsonSerializer.Serialize(this, JsonOptions);
}

internal sealed class PluginValueConverter : JsonConverter<PluginValue>
{
    /// <summary>"null" is a value here too.</summary>
    public override bool HandleNull => true;

    public override PluginValue Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return new PluginValue.Nothing();
            case JsonTokenType.True:
                return new PluginValue.YesOrNo(true);
            case JsonTokenType.False:
                return new PluginValue.YesOrNo(false);
            case JsonTokenType.String:
                return new PluginValue.Text(reader.GetString()!);
            case JsonTokenType.Number:
                double number = reader.GetDouble();
                if (!double.IsFinite(number))
                {
                    throw new JsonException("The number is too big.");
                }
                return new PluginValue.Number(number);
            case JsonTokenType.StartArray:
                return new PluginValue.List(ReadList(ref reader, options));
            case JsonTokenType.StartObject:
                return new PluginValue.Fields(ReadFields(ref reader, options));
            default:
                throw new JsonException();
        }
    }

    private ValueList<PluginValue> ReadList(ref Utf8JsonReader reader, JsonSerializerOptions options)
    {
        List<PluginValue> values = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            values.Add(Read(ref reader, typeof(PluginValue), options));
        }
        return values.ToValueList();
    }

    private ValueMap<string, PluginValue> ReadFields(ref Utf8JsonReader reader, JsonSerializerOptions options)
    {
        Dictionary<string, PluginValue> values = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string name = reader.GetString()!;
            reader.Read();
            values[name] = Read(ref reader, typeof(PluginValue), options);
        }
        return values.ToValueMap();
    }

    public override void Write(Utf8JsonWriter writer, PluginValue value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case PluginValue.Nothing:
                writer.WriteNullValue();
                break;
            case PluginValue.YesOrNo yesOrNo:
                writer.WriteBooleanValue(yesOrNo.Value);
                break;
            case PluginValue.Number number:
                writer.WriteNumberValue(number.Value);
                break;
            case PluginValue.Text text:
                writer.WriteStringValue(text.Value);
                break;
            case PluginValue.List list:
                writer.WriteStartArray();
                foreach (PluginValue item in list.Values)
                {
                    Write(writer, item, options);
                }
                writer.WriteEndArray();
                break;
            case PluginValue.Fields fields:
                writer.WriteStartObject();
                foreach ((string name, PluginValue item) in fields.Values)
                {
                    writer.WritePropertyName(name);
                    Write(writer, item, options);
                }
                writer.WriteEndObject();
                break;
        }
    }
}

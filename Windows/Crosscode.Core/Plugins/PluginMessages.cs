using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

// The app and the helper process that runs a plugin's script send each other these messages.
// Each message is one line of JSON.

/// <summary>From the app to the helper. The helper reports each one as handled.</summary>
internal sealed record PluginRequest(int Id, PluginRequestContent Content);

[JsonConverter(typeof(PluginMessageConverter<PluginRequestContent>))]
internal abstract record PluginRequestContent
{
    /// <summary>Loads the script and shows it for the first time.</summary>
    /// <param name="Request">What the user typed after the name of the plugin.</param>
    public sealed record Start(string Script, string Request = "") : PluginRequestContent;
    /// <summary>The user clicked something.</summary>
    public sealed record Act(string Name, PluginValue Argument) : PluginRequestContent;
    /// <summary>The user changed a value, for example by typing in a field.</summary>
    public sealed record Change(string Name, PluginValue Value, string? Action = null) : PluginRequestContent;
    /// <summary>The result of a call that the script made. With a problem, the call failed.</summary>
    public sealed record Answer(int Call, PluginValue Value, string? Problem = null) : PluginRequestContent;
}

/// <summary>From the helper to the app.</summary>
[JsonConverter(typeof(PluginMessageConverter<PluginReply>))]
internal abstract record PluginReply
{
    /// <summary>What to show, as the JSON of a PluginBlock, and the names of the actions that are still busy.</summary>
    public sealed record Show(string View, ValueList<string> BusyActions) : PluginReply;
    /// <summary>The script wants something that only the app can do.</summary>
    public sealed record Call(int Id, string Name, ValueList<PluginValue> Arguments) : PluginReply;
    public sealed record Problem([property: JsonPropertyName("_0")] PluginProblem Details) : PluginReply;
    public sealed record Handled(int Id) : PluginReply;
}

/// <summary>Why a script failed.</summary>
/// <param name="Line">The line in main.js. Null when it is not known.</param>
public sealed record PluginProblem(string Message, int? Line = null);

internal static class PluginLine
{
    public static string Write<TMessage>(TMessage message)
    {
        // JSON writes a line break inside a text as two characters, so this is always one line.
        return JsonSerializer.Serialize(message, PluginValue.JsonOptions) + "\n";
    }

    /// <summary>Null for a line that is not such a message.</summary>
    public static TMessage? Read<TMessage>(string line) where TMessage : class
    {
        try
        {
            return JsonSerializer.Deserialize<TMessage>(line, PluginValue.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Writes a message as an object with one name in it, which says what kind of message it is.
/// Example: {"handled":{"id":3}}
/// </summary>
internal sealed class PluginMessageConverter<TMessage> : JsonConverter<TMessage> where TMessage : class
{
    private static readonly Dictionary<string, Type> Kinds = FindKinds();

    private static Dictionary<string, Type> FindKinds()
    {
        Dictionary<string, Type> kinds = [];
        foreach (Type kind in typeof(TMessage).GetNestedTypes())
        {
            kinds[NameOf(kind)] = kind;
        }
        return kinds;
    }

    private static string NameOf(Type kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.Name);

    public override TMessage Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (Kinds.TryGetValue(property.Name, out Type? kind))
                {
                    return (TMessage)property.Value.Deserialize(kind, options)!;
                }
            }
        }
        throw new JsonException("This is not a message that Crosscode knows.");
    }

    public override void Write(Utf8JsonWriter writer, TMessage message, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName(NameOf(message.GetType()));
        JsonSerializer.Serialize(writer, message, message.GetType(), options);
        writer.WriteEndObject();
    }
}

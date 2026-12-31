using System.Text.Json;

namespace Crosscode.Core;

/// <summary>Reads the answers of agents that follow a schema.</summary>
internal static class AgentAnswer
{
    /// <summary>
    /// Agents sometimes leave a part out. Without these two settings, that part would be null
    /// and cause a problem much later.
    /// </summary>
    private static readonly JsonSerializerOptions StrictOptions = new(Json.Options)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    internal static TAnswer Read<TAnswer>(AgentReply reply, HarnessKind harness)
    {
        TAnswer? answer = default;
        try
        {
            answer = JsonSerializer.Deserialize<TAnswer>(reply.Answer, StrictOptions);
        }
        catch (JsonException)
        {
            // The message below says what to do.
        }
        return answer ?? throw new CrosscodeError(
            $"{harness.Name()} answered in a form Crosscode could not read. Try again.");
    }
}

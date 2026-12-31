using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>
/// How long a model may think before it answers. More effort gives better answers to
/// hard questions, but takes longer and uses more of the plan.
///
/// The agents tell Crosscode which levels each model has, so this is their own name
/// for the level and not a fixed list.
/// </summary>
[JsonConverter(typeof(EffortLevelConverter))]
public sealed record EffortLevel(string Id)
{
    /// <summary>From low to high. Antigravity lists its levels in another order.</summary>
    internal static readonly ValueList<EffortLevel> AntigravityLevels =
        [new("low"), new("medium"), new("high"), new("xhigh"), new("max")];

    /// <summary>Claude Code knows the same ones.</summary>
    internal static readonly ValueList<EffortLevel> ClaudeCodeLevels = AntigravityLevels;

    /// <summary>
    /// Puts the levels in the order from low to high. Levels that Crosscode does not know come last.
    /// </summary>
    internal static ValueList<EffortLevel> Sort(IReadOnlyList<EffortLevel> levels)
    {
        List<EffortLevel> knownLevels = [new("none"), new("minimal"), .. AntigravityLevels];
        IEnumerable<EffortLevel> sortedLevels = knownLevels.Where(level => levels.Contains(level));
        IEnumerable<EffortLevel> otherLevels = levels.Where(level => !knownLevels.Contains(level));
        return [.. sortedLevels, .. otherLevels];
    }

    public string Label
    {
        get
        {
            if (Id == "xhigh")
            {
                return "Extra high";
            }
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Id.ToLowerInvariant());
        }
    }
}

/// <summary>Saves a level as plain text, such as "high".</summary>
internal sealed class EffortLevelConverter : JsonConverter<EffortLevel>
{
    public override EffortLevel Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        return new EffortLevel(reader.GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, EffortLevel level, JsonSerializerOptions options)
    {
        writer.WriteStringValue(level.Id);
    }
}

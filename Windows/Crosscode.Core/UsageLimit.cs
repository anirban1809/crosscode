using System.Globalization;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>One limit of a plan, for example how much can be used in 5 hours or in a week.</summary>
/// <param name="UsedPercent">From 0 to 100.</param>
/// <param name="ResetsAt">Null when the agent did not say.</param>
public sealed record UsageLimit(int LengthMinutes, double UsedPercent, DateTimeOffset? ResetsAt = null)
{
    internal const int MinutesPerHour = 60;
    internal const int MinutesPerDay = 24 * MinutesPerHour;
    internal const int FiveHours = 5 * MinutesPerHour;
    internal const int Week = 7 * MinutesPerDay;

    /// <summary>Plans differ in the length of their limits, so the name comes from the length.</summary>
    public string Name
    {
        get
        {
            if (LengthMinutes == Week)
            {
                return "Weekly";
            }
            if (LengthMinutes >= MinutesPerDay)
            {
                int days = LengthMinutes / MinutesPerDay;
                return days == 1 ? "Daily" : $"{days} days";
            }
            int hours = LengthMinutes / MinutesPerHour;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }
    }

    // Reading what the agents report

    /// <summary>Claude Code reports the used share as a fraction: 0.62 means 62%.</summary>
    internal static ValueList<UsageLimit> ReadClaudeCode(JsonObject message)
    {
        JsonObject? windows = message.Object("rate_limit_info").Object("unifiedWindows");
        (string Name, int Length)[] lengths = [("five_hour", FiveHours), ("seven_day", Week)];
        List<UsageLimit> limits = [];
        foreach ((string name, int length) in lengths)
        {
            JsonObject? window = windows.Object(name);
            if (window.Number("utilization") is { } fraction)
            {
                limits.Add(new UsageLimit(length, fraction * 100, ReadDate(window.Number("resetsAt"))));
            }
        }
        return limits.ToValueList();
    }

    /// <summary>Codex reports one or two limits, and how long each of them is.</summary>
    internal static ValueList<UsageLimit> ReadCodex(string line)
    {
        JsonObject? windows = Json.ReadObject(line).Object("result").Object("rateLimits");
        List<UsageLimit> limits = [];
        foreach (string name in new[] { "primary", "secondary" })
        {
            JsonObject? window = windows.Object(name);
            if (window.Number("usedPercent") is { } usedPercent && window.Whole("windowDurationMins") is { } length)
            {
                limits.Add(new UsageLimit(length, usedPercent, ReadDate(window.Number("resetsAt"))));
            }
        }
        return limits.ToValueList();
    }

    /// <summary>
    /// Antigravity reports what is left as a fraction: 0.9 means that 10% is used.
    /// Some accounts have separate limits for groups of models. The fullest one of each length counts.
    /// </summary>
    internal static ValueList<UsageLimit> ReadAntigravity(string line)
    {
        JsonObject? data = Json.ReadObject(line).Object("command").Object("data");
        // Only "weekly" was seen in real output. The other names are a guess, and unknown ones are left out.
        var lengths = new Dictionary<string, int> { ["5h"] = FiveHours, ["daily"] = MinutesPerDay, ["weekly"] = Week };
        var fullestLimits = new SortedDictionary<int, UsageLimit>();
        foreach (JsonObject group in data.Objects("groups"))
        {
            foreach (JsonObject bucket in group.Objects("buckets"))
            {
                bool isKnown = lengths.TryGetValue(bucket.Text("window") ?? "", out int length);
                if (!isKnown || bucket.Number("remaining_fraction") is not { } fractionLeft)
                {
                    continue;
                }
                var limit = new UsageLimit(length, (1 - fractionLeft) * 100, ReadDate(bucket.Text("reset_time")));
                bool hasFullerOne = fullestLimits.TryGetValue(length, out UsageLimit? otherLimit)
                    && otherLimit.UsedPercent >= limit.UsedPercent;
                if (!hasFullerOne)
                {
                    fullestLimits[length] = limit;
                }
            }
        }
        return fullestLimits.Values.ToValueList();
    }

    private static DateTimeOffset? ReadDate(double? secondsSince1970)
    {
        double latestSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        if (secondsSince1970 is not { } seconds || seconds < 0 || seconds > latestSeconds)
        {
            return null;
        }
        return DateTimeOffset.UnixEpoch.AddSeconds(seconds);
    }

    /// <summary>Example: "2026-12-30T10:00:00Z".</summary>
    private static DateTimeOffset? ReadDate(string? text)
    {
        bool isDate = DateTimeOffset.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date);
        return isDate ? date : null;
    }
}

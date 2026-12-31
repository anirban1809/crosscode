using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

public enum ContextUsagePartKind
{
    Used,
    /// <summary>Kept free, so that the agent has room to summarize the conversation.</summary>
    Buffer,
    /// <summary>Only loaded when the agent needs it, so it takes up no space yet.</summary>
    Deferred
}

/// <summary>One thing that takes up space, such as the messages.</summary>
public sealed record ContextUsagePart(string Id, string Name, int Tokens, ContextUsagePartKind Kind);

/// <summary>
/// How much of a conversation fits in the agent's memory, and what fills it.
/// Everything here is counted in tokens, the small pieces of text that a model reads.
/// </summary>
public sealed record ContextUsage(int UsedTokens, int MaxTokens)
{
    /// <summary>Empty when the agent only reports the total.</summary>
    public ValueList<ContextUsagePart> Parts { get; init; } = [];

    /// <summary>
    /// The agent summarizes older messages when the conversation gets this long. Null when it did not say.
    /// </summary>
    public int? CompactsAtTokens { get; init; }

    public double UsedPercent => PercentOf(UsedTokens);

    public int FreeTokens
    {
        get
        {
            int buffer = PartsOf(ContextUsagePartKind.Buffer).Sum(part => part.Tokens);
            return Math.Max(MaxTokens - UsedTokens - buffer, 0);
        }
    }

    public double PercentOf(int tokens) => MaxTokens > 0 ? (double)tokens / MaxTokens * 100 : 0;

    public ValueList<ContextUsagePart> PartsOf(ContextUsagePartKind kind)
    {
        return Parts.RemovingWhere(part => part.Kind != kind || part.Tokens <= 0);
    }

    /// <summary>Examples: 850 becomes "850", 172600 becomes "172.6K" and 1000000 becomes "1M".</summary>
    public static string ShortNumber(int tokens)
    {
        const int thousand = 1_000;
        const int million = 1_000_000;
        // From here on, the number would be rounded to "1000K".
        const int firstMillion = 999_950;
        if (tokens < thousand)
        {
            return tokens.ToString(CultureInfo.InvariantCulture);
        }
        bool isMillions = tokens >= firstMillion;
        double number = (double)tokens / (isMillions ? million : thousand);
        // The digit after the dot is left out when it is zero.
        return Math.Round(number, 1).ToString("0.#", CultureInfo.InvariantCulture) + (isMillions ? "M" : "K");
    }

    // Claude Code

    internal const string ClaudeRequestId = "context-usage";

    /// <summary>Asks Claude Code what fills its context. It counts that itself, without using a model.</summary>
    internal static JsonObject ClaudeRequest => new()
    {
        ["type"] = "control_request",
        ["request_id"] = ClaudeRequestId,
        ["request"] = new JsonObject { ["subtype"] = "get_context_usage", ["detail"] = "summary" }
    };

    /// <summary>Returns null for answers to other questions, and when this version can't tell.</summary>
    internal static ContextUsage? ReadClaudeCode(JsonObject message)
    {
        JsonObject? outer = message.Object("response");
        if (outer.Text("request_id") != ClaudeRequestId)
        {
            return null;
        }
        JsonObject? answer = outer.Object("response");
        if (answer.Whole("totalTokens") is not { } usedTokens || answer.Whole("maxTokens") is not { } maxTokens
            || maxTokens <= 0)
        {
            return null;
        }

        List<ContextUsagePart> parts = [];
        foreach (JsonObject entry in answer.Objects("categories"))
        {
            // Free space is left out here, because it follows from the other numbers.
            if (entry.Text("id") is { } id && entry.Text("name") is { } name
                && entry.Whole("tokens") is { } tokens && ReadKind(entry.Text("kind")) is { } kind)
            {
                parts.Add(new ContextUsagePart(id, name, tokens, kind));
            }
        }
        bool compactsByItself = answer.Flag("isAutoCompactEnabled") ?? false;
        return new ContextUsage(usedTokens, maxTokens)
        {
            Parts = parts.ToValueList(),
            CompactsAtTokens = compactsByItself ? answer.Whole("autoCompactThreshold") : null
        };
    }

    private static ContextUsagePartKind? ReadKind(string? name) => name switch
    {
        "used" => ContextUsagePartKind.Used,
        "buffer" => ContextUsagePartKind.Buffer,
        "deferred" => ContextUsagePartKind.Deferred,
        _ => null
    };

    // Codex

    /// <summary>
    /// Codex does not print this, but writes it to the file where it keeps the conversation.
    /// </summary>
    internal static ContextUsage? ReadCodex(string sessionId, IReadOnlyDictionary<string, string> environment)
    {
        string userFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string home = environment.GetValueOrDefault("CODEX_HOME") ?? Path.Combine(userFolder, ".codex");
        string sessionsFolder = Path.Combine(home, "sessions");
        if (!Directory.Exists(sessionsFolder))
        {
            return null;
        }
        var options = new EnumerationOptions { RecurseSubdirectories = true };
        foreach (string file in Directory.EnumerateFiles(sessionsFolder, "*.jsonl", options))
        {
            if (file.EndsWith($"-{sessionId}.jsonl", StringComparison.Ordinal))
            {
                return ReadCodexFile(file);
            }
        }
        return null;
    }

    internal static ContextUsage? ReadCodexFile(string file)
    {
        string[] lines;
        try
        {
            lines = ReadEnd(file).Lines();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The answer itself is fine, so a missing number is not worth an error.
            return null;
        }
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (!lines[i].Contains("\"token_count\"", StringComparison.Ordinal))
            {
                continue;
            }
            JsonObject? details = Json.ReadObject(lines[i]).Object("payload");
            JsonObject? info = details.Object("info");
            if (details.Text("type") == "token_count"
                && info.Object("last_token_usage").Whole("total_tokens") is { } usedTokens
                && info.Whole("model_context_window") is { } maxTokens && maxTokens > 0)
            {
                return new ContextUsage(usedTokens, maxTokens);
            }
        }
        return null;
    }

    /// <summary>A long conversation is a large file, and only its last count matters.</summary>
    private static string ReadEnd(string file)
    {
        const int maxBytes = 2_000_000;
        // Codex may still have the file open. Windows only allows that when both sides agree to share it.
        using var stream = new FileStream(
            file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = Math.Max(stream.Length - maxBytes, 0);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

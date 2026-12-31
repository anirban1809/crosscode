using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// Reads the smallest parts of the answers of a language server. The other types in this file pick out
/// the parts that the editor needs. An answer that is not as expected gives null.
/// </summary>
internal static class LanguageServerJson
{
    public static TextPosition? ReadPosition(JsonNode? json)
    {
        var position = json as JsonObject;
        int? line = position.Whole("line");
        int? character = position.Whole("character");
        return line is null || character is null ? null : new TextPosition(line.Value, character.Value);
    }

    public static TextRange? ReadRange(JsonNode? json)
    {
        var range = json as JsonObject;
        TextPosition? start = ReadPosition(range?["start"]);
        TextPosition? end = ReadPosition(range?["end"]);
        return start is null || end is null ? null : new TextRange(start, end);
    }

    public static JsonObject Write(TextPosition position)
    {
        return new JsonObject { ["line"] = position.Line, ["character"] = position.Character };
    }

    /// <summary>Null when this is not a text.</summary>
    public static string? ReadText(JsonNode? json)
    {
        return json is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
    }
}

/// <summary>The numbers are the ones that language servers use.</summary>
public enum CodeProblemSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3
}

/// <summary>Something that is wrong in a file.</summary>
public sealed record CodeProblem(TextRange Range, CodeProblemSeverity Severity, string Message)
{
    /// <summary>Null for a hint, the least important kind. Those would underline code that works fine.</summary>
    internal static CodeProblem? Read(JsonObject json)
    {
        TextRange? range = LanguageServerJson.ReadRange(json["range"]);
        string? message = json.Text("message");
        // A server that does not say how bad a problem is means that it is an error.
        var severity = (CodeProblemSeverity)(json.Whole("severity") ?? (int)CodeProblemSeverity.Error);
        if (range is null || message is null || !Enum.IsDefined(severity))
        {
            return null;
        }
        return new CodeProblem(range, severity, message);
    }

    /// <summary>Example: 12, for a problem on the twelfth line.</summary>
    public int LineNumber => Range.Start.Line + 1;
}

/// <summary>Replaces a part of a file.</summary>
public sealed record TextEdit(TextRange Range, string NewText)
{
    internal static TextEdit? Read(JsonNode? json)
    {
        var edit = json as JsonObject;
        TextRange? range = LanguageServerJson.ReadRange(edit?["range"]);
        string? newText = edit.Text("newText");
        return range is null || newText is null ? null : new TextEdit(range, newText);
    }

    internal static ValueList<TextEdit> ReadList(JsonNode? json)
    {
        List<TextEdit> edits = [];
        foreach (JsonNode? item in json as JsonArray ?? [])
        {
            if (Read(item) is { } edit)
            {
                edits.Add(edit);
            }
        }
        return edits.ToValueList();
    }
}

/// <summary>A name that the user may want to type next.</summary>
public sealed record Completion
{
    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>What the list shows. Example: "Println(a ...any)"</summary>
    public required string Label { get; init; }
    /// <summary>Example: "func(a ...any) (n int, err error)"</summary>
    public required string Details { get; init; }
    /// <summary>What the typed letters are compared with.</summary>
    public required string SearchedText { get; init; }
    /// <summary>The server's own order: the best suggestion comes first in the alphabet.</summary>
    internal string SortText { get; init; } = "";
    public required string NewText { get; init; }
    /// <summary>The text to replace. Null means the word before the cursor.</summary>
    public TextRange? Range { get; init; }
    /// <summary>Changes in other places of the file, such as an import at the top.</summary>
    public ValueList<TextEdit> OtherEdits { get; init; } = [];
    /// <summary>The whole answer, to ask the server for the rest of it.</summary>
    internal JsonObject Json { get; init; } = [];

    internal static Completion? Read(JsonObject json)
    {
        if (json.Text("label") is not { } untrimmedLabel)
        {
            return null;
        }
        // The other format has places to fill in, such as "for ${1:item} in". Crosscode does not support those.
        const int plainTextFormat = 1;
        bool isPlainText = (json.Whole("insertTextFormat") ?? plainTextFormat) == plainTextFormat;
        string label = untrimmedLabel.Trim();
        string searchedText = json.Text("filterText") ?? label;
        TextEdit? edit = TextEdit.Read(json["textEdit"]);
        string plainText = edit?.NewText ?? json.Text("insertText") ?? label;
        return new Completion
        {
            Label = label,
            Details = json.Text("detail") ?? "",
            SearchedText = searchedText,
            SortText = json.Text("sortText") ?? label,
            NewText = isPlainText ? plainText : searchedText,
            Range = edit?.Range,
            OtherEdits = TextEdit.ReadList(json["additionalTextEdits"]),
            Json = json
        };
    }

    internal static ValueList<Completion> ReadList(JsonNode? json)
    {
        // Some servers send only the list, others put it in an object.
        var items = json as JsonArray ?? (json as JsonObject)?["items"] as JsonArray ?? [];
        List<Completion> completions = [];
        foreach (JsonObject item in items.OfType<JsonObject>())
        {
            if (Read(item) is { } completion)
            {
                completions.Add(completion);
            }
        }
        return completions.OrderBy(completion => completion.SortText, StringComparer.Ordinal).ToValueList();
    }

    /// <summary>The suggestions that fit what the user has typed so far, with the best ones first.</summary>
    public static ValueList<Completion> Matching(string typedText, IReadOnlyList<Completion> completions)
    {
        string typed = typedText.ToLowerInvariant();
        List<Completion> startsWithTyped = [];
        List<Completion> containsTyped = [];
        foreach (Completion completion in completions)
        {
            string name = completion.SearchedText.ToLowerInvariant();
            if (name.StartsWith(typed, StringComparison.Ordinal))
            {
                startsWithTyped.Add(completion);
            }
            else if (HasLettersInOrder(name, typed))
            {
                containsTyped.Add(completion);
            }
        }
        startsWithTyped.AddRange(containsTyped);
        return startsWithTyped.ToValueList();
    }

    /// <summary>Example: "rdall" is in "readAll", because its letters come in the same order.</summary>
    private static bool HasLettersInOrder(string name, string typed)
    {
        int foundCount = 0;
        foreach (char letter in name)
        {
            if (foundCount < typed.Length && letter == typed[foundCount])
            {
                foundCount += 1;
            }
        }
        return foundCount == typed.Length;
    }
}

/// <summary>A place in a file, which may be outside the project. The file is a full path on this computer.</summary>
public sealed record CodeLocation(string File, TextRange Range)
{
    internal static CodeLocation? Read(JsonObject json)
    {
        // Servers have two ways to describe a place, with different names for the same things.
        string? address = json.Text("uri") ?? json.Text("targetUri");
        string? file = address is null ? null : LanguageServer.PathOfAddress(address);
        TextRange? range = LanguageServerJson.ReadRange(json["range"] ?? json["targetSelectionRange"]);
        return file is null || range is null ? null : new CodeLocation(file, range);
    }

    internal static CodeLocation? FirstIn(JsonNode? json)
    {
        if (json is JsonArray locations)
        {
            return locations.Count > 0 && locations[0] is JsonObject first ? Read(first) : null;
        }
        return json is JsonObject single ? Read(single) : null;
    }
}

/// <summary>The explanation that appears when the pointer rests on a name.</summary>
internal static class HoverText
{
    /// <summary>Servers can send plain text, code with the name of its language, or a list of those.</summary>
    public static string Read(JsonNode? contents)
    {
        if (LanguageServerJson.ReadText(contents) is { } onlyText)
        {
            return onlyText;
        }
        if (contents is JsonArray parts)
        {
            List<string> texts = [];
            foreach (JsonNode? item in parts)
            {
                string partText = Read(item);
                if (partText.Length > 0)
                {
                    texts.Add(partText);
                }
            }
            return string.Join("\n\n", texts);
        }
        var part = contents as JsonObject;
        string text = part.Text("value") ?? "";
        if (part.Text("language") is { } language && text.Length > 0)
        {
            return $"```{language}\n{text}\n```";
        }
        return text;
    }
}

using System.Text.Json.Nodes;

namespace Crosscode.Core;

internal sealed record AcpFileChange(string Path, string OldText, string NewText);

/// <summary>
/// Something the agent does with a tool, such as editing a file.
/// Agents may send this in parts, so each new part is added to what is already known.
/// </summary>
internal sealed class AcpToolCall(string id, JsonObject fields)
{
    private const string CodeBlockStart = "```\n";
    private const string CodeBlockEnd = "\n```";

    /// <summary>Windows accepts both between the parts of a path, and agents use both.</summary>
    private static readonly char[] PathSeparators = OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'];

    public string Id { get; } = id;

    /// <summary>
    /// A copy with the new details. Newer values replace older ones. Everything that is not mentioned stays.
    /// </summary>
    public AcpToolCall Adding(JsonObject newFields)
    {
        var allFields = (JsonObject)fields.DeepClone();
        foreach ((string name, JsonNode? value) in newFields)
        {
            if (value is not null)
            {
                allFields[name] = value.DeepClone();
            }
        }
        return new AcpToolCall(Id, allFields);
    }

    public string Kind => fields.Text("kind") ?? "";
    public string? Title => fields.Text("title");
    /// <summary>What the agent passes to the tool. Each agent has its own names for these.</summary>
    public JsonObject Input => fields.Object("rawInput") ?? new JsonObject();

    // Progress

    private string? Status => fields.Text("status");
    public bool HasFailed => Status == "failed";
    public bool IsFinished => Status == "completed" || HasFailed;
    public bool IsWaiting => Status == "pending";

    /// <summary>Some agents announce a tool before they know what they will do with it.</summary>
    public bool HasNoDetailsYet
    {
        get
        {
            if (Status is null && Kind.Length == 0)
            {
                return true;
            }
            return IsWaiting && Input.Count == 0 && FilePath.Length == 0;
        }
    }

    /// <summary>The text that the tool gave back.</summary>
    public string Output
    {
        get
        {
            string text = "";
            foreach (JsonObject part in ContentParts)
            {
                string partText = part.Object("content").Text("text") ?? "";
                partText = partText.Replace("\r\n", "\n");
                if (!RepeatsInput(partText))
                {
                    text += partText;
                }
            }
            return text;
        }
    }

    /// <summary>
    /// Muse Code puts the command or the file in a code block before the output.
    /// The conversation already shows it.
    /// </summary>
    private bool RepeatsInput(string text)
    {
        bool isLongEnough = text.Length >= CodeBlockStart.Length + CodeBlockEnd.Length;
        bool isCodeBlock = text.StartsWith(CodeBlockStart, StringComparison.Ordinal)
            && text.EndsWith(CodeBlockEnd, StringComparison.Ordinal);
        if (!isLongEnough || !isCodeBlock)
        {
            return false;
        }
        string code = text[CodeBlockStart.Length..^CodeBlockEnd.Length];
        JsonObject input = Input;
        foreach ((string name, _) in input)
        {
            if (input.Text(name)?.Replace("\r\n", "\n") == code)
            {
                return true;
            }
        }
        return false;
    }

    private List<JsonObject> ContentParts => fields.Objects("content");

    // Files

    public List<AcpFileChange> FileChanges
    {
        get
        {
            List<AcpFileChange> changes = [];
            foreach (JsonObject part in ContentParts)
            {
                string path = part.Text("path") ?? "";
                // Kiro sends an empty change first, and the real one later.
                if (part.Text("type") == "diff" && path.Length > 0)
                {
                    changes.Add(new AcpFileChange(path, part.Text("oldText") ?? "", part.Text("newText") ?? ""));
                }
            }
            return changes;
        }
    }

    private List<string> LocationPaths
    {
        get
        {
            List<string> paths = [];
            foreach (JsonObject location in fields.Objects("locations"))
            {
                if (location.Text("path") is { } path)
                {
                    paths.Add(path);
                }
            }
            return paths;
        }
    }

    /// <summary>The first file that the tool works with. Empty when it did not name one.</summary>
    public string FilePath => LocationPaths.FirstOrDefault() ?? "";

    public string FileName => PathTools.LastPart(FilePath);

    public bool ChangesFiles => Kind is "edit" or "delete" or "move";

    /// <summary>True for an edit that "Accept edits" allows without a question. When in doubt, this is false.</summary>
    public bool IsEditInside(string folder)
    {
        List<string> paths = LocationPaths;
        foreach (AcpFileChange change in FileChanges)
        {
            paths.Add(change.Path);
        }
        if (Kind != "edit" || paths.Count == 0)
        {
            return false;
        }
        return paths.All(path => IsOrdinaryFile(path, folder));
    }

    private static bool IsOrdinaryFile(string path, string folder)
    {
        if (!Path.IsPathFullyQualified(path) || path.Split(PathSeparators).Contains("..") || IsInGitFolder(path))
        {
            return false;
        }
        // On Windows, "a.txt:b" is a hidden part of a file. Only the letter of the drive has this character too.
        const int driveLength = 2;
        if (OperatingSystem.IsWindows() && path.IndexOf(':', driveLength) >= 0)
        {
            return false;
        }
        // A link inside the folder can lead to a file outside of it.
        string realPath = FolderLinks.RealPathOf(path);
        return !HasBrokenLink(path) && !IsInGitFolder(realPath)
            && PathTools.IsInside(realPath, FolderLinks.RealPathOf(folder));
    }

    /// <summary>
    /// True when the path goes through a link to something that does not exist.
    /// Nobody can tell where that leads.
    /// </summary>
    private static bool HasBrokenLink(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null && !Path.Exists(current))
        {
            if (FolderLinks.IsLink(current))
            {
                return true;
            }
            current = Path.GetDirectoryName(current);
        }
        return false;
    }

    /// <summary>
    /// Git runs some of the files in its own folder as programs, so those are not ordinary edits.
    /// </summary>
    private static bool IsInGitFolder(string path)
    {
        foreach (string part in path.Split(PathSeparators))
        {
            // Windows leaves out dots and spaces at the end of a name, so ".git." is the same folder there.
            string name = OperatingSystem.IsWindows() ? part.TrimEnd('.', ' ') : part;
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}

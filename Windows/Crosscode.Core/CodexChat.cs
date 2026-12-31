using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Conversations with Codex.</summary>
public sealed partial class CodexAgent
{
    private const int MaxOutputCharacters = 4_000;

    /// <summary>For agents that have no plan mode of their own.</summary>
    internal const string RequestToPlan =
        "Only write a plan for this. You can't change files until the user agrees.";

    /// <summary>
    /// Codex can put this in front of a command for PowerShell, so that it can read the output.
    /// It is not part of what the agent wanted to run.
    /// </summary>
    private const string PowerShellSetup = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8;";

    internal static List<string> ChatArguments(ChatTurn turn)
    {
        string sandbox = SandboxName(turn.PermissionModeFor(HarnessKind.Codex));
        List<string> arguments = ["exec"];
        if (turn.SessionId is not null)
        {
            arguments.Add("resume");
        }
        // Codex refuses folders without git, unless told that the user chose one.
        arguments.Add("--skip-git-repo-check");
        arguments.AddRange(ImageArguments(turn.ImagePaths));
        arguments.AddRange(["--json", "--config", $"sandbox_mode=\"{sandbox}\""]);
        if (turn.ModelId is not null)
        {
            arguments.AddRange(["--model", turn.ModelId]);
        }
        arguments.AddRange(EffortArguments(turn.Effort));
        if (turn.SessionId is not null)
        {
            arguments.Add(turn.SessionId);
        }
        // "-" means: read the message from standard input.
        arguments.Add("-");
        return arguments;
    }

    public async Task<ChatReply> Chat(
        ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(HarnessKind.Codex.CommandName());
        if (program is null)
        {
            throw new CrosscodeError("Codex is not installed. Install it from the model menu.");
        }
        var request = new CommandRequest(program, ChatArguments(turn), turn.Folder)
        {
            Input = MakeMessage(turn),
            ExtraEnvironment = turn.ExtraEnvironment
        };
        var builder = new ReplyBuilder();
        CommandResult result = await CommandRunner.Run(
            request, line => ReadChat(line, builder, onEvent), cancellationToken);
        builder.ReadCodexUsage(turn.ExtraEnvironment);
        return builder.MakeChatReply(HarnessKind.Codex.Name(), result);
    }

    /// <summary>Codex has no plan mode of its own here, so the message has to say it.</summary>
    internal static string MakeMessage(ChatTurn turn)
    {
        if (turn.PermissionModeFor(HarnessKind.Codex) != PermissionMode.Plan)
        {
            return turn.MessageWithChecklistRequest;
        }
        return RequestToPlan + "\n\n" + turn.MessageWithChecklistRequest;
    }

    internal static void ReadChat(string line, ReplyBuilder builder, Action<ChatEvent> onEvent)
    {
        if (Json.ReadObject(line) is not { } message)
        {
            return;
        }
        Read(line, builder, onActivity: _ => { });

        JsonObject? item = message.Object("item");
        if (item is null || item.Text("id") is not { } id)
        {
            return;
        }
        bool isStart = message.Text("type") == "item.started";
        bool isEnd = message.Text("type") == "item.completed";
        string? itemType = item.Text("type");
        if (itemType == "todo_list")
        {
            // The last report only says that the turn is over, and the list in it is the same.
            Checklist? checklist = Checklist.ReadCodex(item.Objects("items"));
            if (checklist is not null && !isEnd)
            {
                onEvent(new ChatEvent.ChecklistChanged(checklist));
            }
        }
        else if (isStart && ReadTool(item, id) is { } tool)
        {
            if (PathOfOnlyEdit(item) is { } path && ReadSmallFile(path) is { } text)
            {
                builder.TextBeforeEdit[id] = text;
            }
            onEvent(new ChatEvent.ToolStarted(tool));
        }
        else if (isEnd && itemType == "agent_message")
        {
            onEvent(new ChatEvent.TextFinished(item.Text("text") ?? ""));
        }
        else if (isEnd)
        {
            string output = (item.Text("aggregated_output") ?? "").First(MaxOutputCharacters);
            bool failed = item.Text("status") == "failed";
            string? newTitle = failed ? null : DescribeFinishedEdit(item, id, builder);
            onEvent(new ChatEvent.ToolFinished(id, output, failed, newTitle));
        }
    }

    // Edits

    /// <summary>
    /// Codex only names the files that it edits. To say what it did, Crosscode compares the file
    /// before and after. Null when that shows nothing, such as when the edit was there before the first look.
    /// </summary>
    private static string? DescribeFinishedEdit(JsonObject item, string id, ReplyBuilder builder)
    {
        if (!builder.TextBeforeEdit.TryRemove(id, out string? oldText)
            || PathOfOnlyEdit(item) is not { } path
            || ReadSmallFile(path) is not { } newText)
        {
            return null;
        }
        if (oldText.Length == 0 || newText == oldText)
        {
            return null;
        }
        return EditSummary.Describe(PathTools.LastPart(path), oldText, newText);
    }

    /// <summary>
    /// The full path of the file, when this is an edit of one file that was already there. Otherwise null.
    /// </summary>
    private static string? PathOfOnlyEdit(JsonObject item)
    {
        List<JsonObject> changes = item.Objects("changes");
        if (item.Text("type") != "file_change" || changes.Count != 1 || changes[0].Text("kind") != "update")
        {
            return null;
        }
        string path = changes[0].Text("path") ?? "";
        return Path.IsPathFullyQualified(path) ? path : null;
    }

    /// <summary>
    /// Null for a file that can't be read, or so large that reading it would hold up the conversation.
    /// </summary>
    private static string? ReadSmallFile(string path)
    {
        const int maxBytes = 1_000_000;
        try
        {
            // Codex may be about to write this file, so opening it must not keep others away from it.
            using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > maxBytes)
            {
                return null;
            }
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The conversation then only shows the name of the file.
            return null;
        }
    }

    /// <summary>Such as "Created a.go" or "Edited b.go and c.go".</summary>
    private static string DescribeFileChanges(JsonObject item)
    {
        List<string> names = [];
        HashSet<string> kinds = [];
        foreach (JsonObject change in item.Objects("changes"))
        {
            if (change.Text("path") is { } path)
            {
                names.Add(PathTools.LastPart(path));
                kinds.Add(change.Text("kind") ?? "update");
            }
        }
        string action = "Edited";
        if (kinds.SetEquals(["add"]))
        {
            action = "Created";
        }
        else if (kinds.SetEquals(["delete"]))
        {
            action = "Deleted";
        }
        return $"{action} {EditSummary.Join(names)}";
    }

    private static ToolUse? ReadTool(JsonObject item, string id)
    {
        switch (item.Text("type"))
        {
            case "command_execution":
                string command = WithoutShell(item.Text("command") ?? "");
                return new ToolUse(id, ToolUseKind.Command, CommandSummary.Describe(command), command);
            case "file_change":
                return new ToolUse(id, ToolUseKind.Edit, DescribeFileChanges(item));
            case "web_search":
                return new ToolUse(id, ToolUseKind.Search, "Searched the web");
            default:
                return null;
        }
    }

    /// <summary>
    /// Codex wraps each command in a shell. These all become go test:
    /// /bin/zsh -lc "go test"
    /// "C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" -Command "go test"
    /// cmd /c go test
    /// </summary>
    internal static string WithoutShell(string command)
    {
        // A program of the user can have the same option, so the name of the shell has to be there too.
        // "sh" also stands for bash and zsh.
        (string Shell, string Option)[] shells =
            [("sh", " -lc "), ("powershell", " -Command "), ("pwsh", " -Command "), ("cmd", " /c ")];
        foreach ((string shell, string option) in shells)
        {
            int optionStart = command.IndexOf(option, StringComparison.OrdinalIgnoreCase);
            if (optionStart < 0 || !IsShell(command[..optionStart], shell))
            {
                continue;
            }
            string inner = WithoutQuotes(command[(optionStart + option.Length)..]);
            return inner.StartsWith(PowerShellSetup, StringComparison.Ordinal)
                ? inner[PowerShellSetup.Length..].TrimStart()
                : inner;
        }
        return command;
    }

    /// <summary>Looks at the text before the option, such as "C:\Tools\pwsh.exe" -NoProfile</summary>
    private static bool IsShell(string start, string shell)
    {
        // The path can have spaces, so look for the last part that names a program.
        foreach (string part in start.Split('/', '\\'))
        {
            string programName = part.Trim('"', '\'').Split(' ', '.', '"', '\'')[0];
            if (programName.EndsWith(shell, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string WithoutQuotes(string text)
    {
        bool isLongEnough = text.Length > 1;
        bool hasQuotes = isLongEnough && text[0] is '"' or '\'' && text[^1] == text[0];
        return hasQuotes ? text[1..^1] : text;
    }
}

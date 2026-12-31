using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Conversations with Claude Code.</summary>
public sealed partial class ClaudeCodeAgent
{
    private const int MaxOutputCharacters = 4_000;
    private const string ChecklistTool = "TodoWrite";

    internal static List<string> ChatArguments(ChatTurn turn)
    {
        List<string> arguments =
        [
            "--print", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--permission-mode", turn.PermissionModeFor(HarnessKind.ClaudeCode).RawValue()
        ];
        bool canAsk = turn.Permissions.AskUser is not null;
        arguments.AddRange(ClaudePermissions.Arguments(canAsk));
        arguments.AddRange(["--disallowedTools", BlockedTools]);
        if (!turn.CanEditFiles)
        {
            arguments.Add("Edit,Write,NotebookEdit");
        }
        arguments.AddRange(InputArguments(turn.ImagePaths, canAsk));
        if (turn.ModelId is not null)
        {
            arguments.AddRange(["--model", turn.ModelId]);
        }
        if (turn.Effort is not null)
        {
            arguments.AddRange(["--effort", turn.Effort.Id]);
        }
        if (turn.SessionId is not null)
        {
            arguments.AddRange(["--resume", turn.SessionId]);
        }
        if (turn.ShouldKeepChecklist)
        {
            arguments.AddRange(["--append-system-prompt", Checklist.Request(ChecklistTool)]);
        }
        return arguments;
    }

    /// <summary>
    /// Claude Code leaves out its checklist when another app starts it. The first setting brings it back.
    /// The second one chooses the tool that sends the whole list each time, instead of single changes.
    /// The third one has the tool ready from the start. Otherwise the agent has to search for it first.
    /// </summary>
    internal static ValueMap<string, string> ChatEnvironment(ChatTurn turn)
    {
        if (!turn.ShouldKeepChecklist)
        {
            return turn.ExtraEnvironment;
        }
        return turn.ExtraEnvironment
            .Setting("CLAUDE_CODE_ENABLE_TODO_TOOLS", "1")
            .Setting("CLAUDE_CODE_ENABLE_TASKS", "0")
            .Setting("CLAUDE_CODE_UPFRONT_TOOLS", ChecklistTool);
    }

    public async Task<ChatReply> Chat(
        ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(HarnessKind.ClaudeCode.CommandName());
        if (program is null)
        {
            throw new CrosscodeError("Claude Code is not installed. Install it from the model menu.");
        }
        bool canAsk = turn.Permissions.AskUser is not null;
        var request = new CommandRequest(program, ChatArguments(turn), turn.Folder)
        {
            Input = MakeInput(turn.Message, turn.ImagePaths, canAsk),
            ExtraEnvironment = ChatEnvironment(turn)
        };
        var builder = new ReplyBuilder();
        CommandResult result = await Start(
            request, turn.Permissions, canApprovePlans: true,
            line => ReadChat(line, builder, onEvent), cancellationToken);
        return builder.MakeChatReply(HarnessKind.ClaudeCode.Name(), result);
    }

    internal static void ReadChat(string line, ReplyBuilder builder, Action<ChatEvent> onEvent)
    {
        if (Json.ReadObject(line) is not { } message)
        {
            return;
        }
        // The session id, usage and errors are the same as in the other kind of turn.
        Read(line, builder, onActivity: _ => { });

        // Helpers that Claude Code starts have their own messages. Only show the main one.
        if (message.Text("parent_tool_use_id") is not null)
        {
            return;
        }

        List<JsonObject> parts = message.Object("message").Objects("content");
        switch (message.Text("type"))
        {
            case "stream_event":
                if (message.Object("event").Object("delta").Text("text") is { Length: > 0 } addedText)
                {
                    onEvent(new ChatEvent.TextAdded(addedText));
                }
                break;

            case "assistant":
                foreach (JsonObject part in parts)
                {
                    if (ReadPart(part) is { } chatEvent)
                    {
                        onEvent(chatEvent);
                    }
                }
                break;

            case "user":
                foreach (JsonObject part in parts)
                {
                    if (part.Text("tool_use_id") is { } id)
                    {
                        string output = (part.Text("content") ?? "").First(MaxOutputCharacters);
                        bool failed = part.Flag("is_error") ?? false;
                        onEvent(new ChatEvent.ToolFinished(id, output, failed));
                    }
                }
                break;
        }
    }

    /// <summary>Reads one part of a message from the agent. Null when there is nothing to show.</summary>
    private static ChatEvent? ReadPart(JsonObject part)
    {
        if (part.Text("text") is { Length: > 0 } text)
        {
            return new ChatEvent.TextFinished(text);
        }
        if (ReadPlan(part) is { } plan)
        {
            // The user has to read the plan before they can agree to it.
            return new ChatEvent.TextFinished(plan);
        }
        if (part.Text("name") == ChecklistTool)
        {
            Checklist? checklist = Checklist.Read(part.Object("input").Objects("todos"));
            return checklist is null ? null : new ChatEvent.ChecklistChanged(checklist);
        }
        return ReadTool(part) is { } tool ? new ChatEvent.ToolStarted(tool) : null;
    }

    private static string? ReadPlan(JsonObject part)
    {
        if (part.Text("name") != ClaudePermissions.PlanTool)
        {
            return null;
        }
        string? plan = part.Object("input").Text("plan");
        return string.IsNullOrEmpty(plan) ? null : plan;
    }

    private static ToolUse? ReadTool(JsonObject part)
    {
        if (part.Text("type") != "tool_use" || part.Text("id") is not { } id || part.Text("name") is not { } name)
        {
            return null;
        }
        JsonObject? input = part.Object("input");
        string fileName = PathTools.LastPart(input.Text("file_path") ?? "");
        switch (name)
        {
            case "Read":
                return new ToolUse(id, ToolUseKind.Read, $"Read {fileName}");
            case "Edit":
                string oldText = input.Text("old_string") ?? "";
                string newText = input.Text("new_string") ?? "";
                return new ToolUse(id, ToolUseKind.Edit, EditSummary.Describe(fileName, oldText, newText));
            case "Write":
                string content = input.Text("content") ?? "";
                return new ToolUse(id, ToolUseKind.Edit, EditSummary.Describe(fileName, oldText: "", content));
            case "NotebookEdit":
                return new ToolUse(id, ToolUseKind.Edit, DescribeNotebookEdit(input));
            case "Bash" or "PowerShell":
                string command = input.Text("command") ?? "";
                string title = TextTools.Shorten(input.Text("description") ?? CommandSummary.Describe(command));
                return new ToolUse(id, ToolUseKind.Command, title, command);
            case "Grep" or "Glob":
                string pattern = TextTools.Shorten(input.Text("pattern") ?? "", limit: 60);
                return new ToolUse(id, ToolUseKind.Search, $"Searched for {pattern}");
            default:
                string description = input.Text("description") ?? $"Used {name}";
                return new ToolUse(id, ToolUseKind.Other, TextTools.Shorten(description));
        }
    }

    private static string DescribeNotebookEdit(JsonObject? input)
    {
        string fileName = PathTools.LastPart(input.Text("notebook_path") ?? "");
        return input.Text("edit_mode") switch
        {
            "insert" => $"Added a cell to {fileName}",
            "delete" => $"Removed a cell from {fileName}",
            _ => $"Changed a cell in {fileName}"
        };
    }
}

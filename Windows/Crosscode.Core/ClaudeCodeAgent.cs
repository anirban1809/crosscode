using System.Text;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Runs the user's own "claude" program, signed in the way they already are.</summary>
public sealed partial class ClaudeCodeAgent : ICodingAgent
{
    /// <summary>
    /// Tools that Crosscode never offers.
    /// The first one shows a list of choices, which Crosscode has no place for. Without it,
    /// the agent asks its question in a normal message.
    /// The second one lets the agent switch to plan mode by itself. After a plan it may edit
    /// files freely, so only the user can choose that mode.
    /// </summary>
    internal const string BlockedTools = "AskUserQuestion,EnterPlanMode";

    /// <summary>How Claude Code marks a message that says the user is not signed in.</summary>
    private const string SignInErrorName = "authentication_failed";

    internal static List<string> Arguments(AgentTurn turn)
    {
        string permissionMode = "plan";
        if (turn.CanEditFiles)
        {
            permissionMode = turn.Permissions.Mode.Adjusted(HarnessKind.ClaudeCode, SessionMode.Steps).RawValue();
        }
        else if (turn.IsQuickQuestion)
        {
            // Plan mode would ask for a plan. Without tools, nothing can be changed anyway.
            permissionMode = "default";
        }

        List<string> arguments =
        [
            "--print",
            "--output-format", "stream-json",
            "--verbose",
            "--permission-mode", permissionMode,
            "--json-schema", turn.AnswerSchema
        ];
        bool canAsk = turn.Permissions.AskUser is not null;
        arguments.AddRange(ClaudePermissions.Arguments(canAsk));
        arguments.AddRange(["--disallowedTools", BlockedTools]);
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
        if (turn.IsQuickQuestion)
        {
            // No tools, none of the user's own additions, and no saved conversation.
            arguments.AddRange(["--tools", "", "--safe-mode", "--no-session-persistence"]);
        }
        return arguments;
    }

    /// <summary>
    /// Plain text has no place for pictures or for answers to permission questions,
    /// so a message with those is sent as JSON.
    /// </summary>
    internal static List<string> InputArguments(IReadOnlyList<string> imagePaths, bool canAsk)
    {
        return imagePaths.Count == 0 && !canAsk ? [] : ["--input-format", "stream-json"];
    }

    internal static string MakeInput(string prompt, IReadOnlyList<string> imagePaths, bool canAsk = false)
    {
        if (imagePaths.Count == 0 && !canAsk)
        {
            return prompt;
        }
        var parts = new JsonArray();
        foreach (string path in imagePaths)
        {
            string ending = Path.GetExtension(path).TrimStart('.');
            if (ImageFileTypes.FromRawValue(ending) is not { } fileType)
            {
                throw new CrosscodeError($"Claude Code can't read the picture {PathTools.LastPart(path)}.");
            }
            var source = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = fileType.MediaType(),
                ["data"] = Convert.ToBase64String(File.ReadAllBytes(path))
            };
            parts.Add((JsonNode)new JsonObject { ["type"] = "image", ["source"] = source });
        }
        parts.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = prompt });

        var message = new JsonObject { ["role"] = "user", ["content"] = parts };
        return new JsonObject { ["type"] = "user", ["message"] = message }.ToLine() + "\n";
    }

    /// <summary>Runs Claude Code, and lets it ask for permission when someone can answer.</summary>
    internal static Task<CommandResult> Start(
        CommandRequest request, TurnPermissions permissions, bool canApprovePlans, Action<string> onLine,
        CancellationToken cancellationToken = default)
    {
        if (permissions.AskUser is null)
        {
            return CommandRunner.Run(request, onLine, cancellationToken);
        }
        var input = new LiveInput();
        var questions = new ClaudePermissions(input, canApprovePlans, permissions.AskUser);
        void ReadLine(string line)
        {
            onLine(line);
            questions.Read(line);
        }
        return CommandRunner.Run(request, input, keepsOutput: true, ReadLine, cancellationToken);
    }

    public async Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(HarnessKind.ClaudeCode.CommandName());
        if (program is null)
        {
            throw new CrosscodeError("Claude Code is not installed. Install it, then try again.");
        }
        bool canAsk = turn.Permissions.AskUser is not null;
        var request = new CommandRequest(program, Arguments(turn), turn.Folder)
        {
            Input = MakeInput(turn.Prompt, turn.ImagePaths, canAsk),
            ExtraEnvironment = turn.ExtraEnvironment
        };
        var builder = new ReplyBuilder();
        CommandResult result = await Start(
            request, turn.Permissions, canApprovePlans: false,
            line => Read(line, builder, onActivity), cancellationToken);
        return builder.MakeReply(HarnessKind.ClaudeCode.Name(), result);
    }

    internal static void Read(string line, ReplyBuilder builder, Action<string> onActivity)
    {
        if (Json.ReadObject(line) is not { } message)
        {
            return;
        }
        switch (message.Text("type"))
        {
            case "assistant":
                if (message.Text("error") == SignInErrorName)
                {
                    builder.HarnessToSignIn = HarnessKind.ClaudeCode;
                }
                foreach (JsonObject part in message.Object("message").Objects("content"))
                {
                    if (Describe(part) is { } activity)
                    {
                        onActivity(activity);
                    }
                }
                break;

            case "rate_limit_event":
                builder.Limits = UsageLimit.ReadClaudeCode(message);
                break;

            case "control_response":
                if (ContextUsage.ReadClaudeCode(message) is { } contextUsage)
                {
                    builder.ContextUsage = contextUsage;
                }
                break;

            case "result":
                ReadResult(message, builder);
                break;

            default:
                // Other types carry details that Crosscode does not show.
                break;
        }
    }

    private static void ReadResult(JsonObject message, ReplyBuilder builder)
    {
        builder.SessionId = message.Text("session_id");
        if (message.Flag("is_error") == true)
        {
            string problem = message.Text("result") ?? "it did not say why";
            builder.Problem = problem;
            if (problem.Contains(HarnessKind.ClaudeCode.LoginCommand(), StringComparison.Ordinal))
            {
                // Not every message about an expired sign-in is certain to have the error name.
                builder.HarnessToSignIn = HarnessKind.ClaudeCode;
            }
            return;
        }
        if (message["structured_output"] is { } answer)
        {
            builder.Answer = Encoding.UTF8.GetBytes(answer.ToLine());
        }
    }

    /// <summary>Null for a part that says nothing about what the agent is doing.</summary>
    private static string? Describe(JsonObject part)
    {
        string? type = part.Text("type");
        if (type == "text" && part.Text("text") is { Length: > 0 } text)
        {
            return TextTools.Shorten(text);
        }
        if (type != "tool_use" || part.Text("name") is not { } tool)
        {
            return null;
        }
        if (tool == "StructuredOutput")
        {
            return "Writing the explanation";
        }
        JsonObject? input = part.Object("input");
        if (input.Text("file_path") is { } filePath)
        {
            return $"{tool} {PathTools.LastPart(filePath)}";
        }
        if (input.Text("description") is { } description)
        {
            return TextTools.Shorten(description);
        }
        return $"Using {tool}";
    }
}

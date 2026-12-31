using System.Text;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>Runs the user's own "codex" program, signed in the way they already are.</summary>
public sealed partial class CodexAgent : ICodingAgent
{
    internal static List<string> Arguments(AgentTurn turn, string schemaFile)
    {
        string sandbox = "read-only";
        if (turn.CanEditFiles)
        {
            sandbox = SandboxName(turn.Permissions.Mode.Adjusted(HarnessKind.Codex, SessionMode.Steps));
        }

        List<string> arguments = ["exec"];
        if (turn.SessionId is not null)
        {
            arguments.Add("resume");
        }
        // Codex refuses folders without git, unless told that the user chose one.
        arguments.Add("--skip-git-repo-check");
        arguments.AddRange(ImageArguments(turn.ImagePaths));
        // The "resume" command has no --sandbox option, so set it as a config value.
        arguments.AddRange(["--json", "--config", $"sandbox_mode=\"{sandbox}\"", "--output-schema", schemaFile]);
        if (turn.ModelId is not null)
        {
            arguments.AddRange(["--model", turn.ModelId]);
        }
        arguments.AddRange(EffortArguments(turn.Effort));
        if (turn.IsQuickQuestion)
        {
            // Think only a little, and do not save the conversation.
            arguments.AddRange(["--config", "model_reasoning_effort=\"low\"", "--ephemeral"]);
        }
        if (turn.SessionId is not null)
        {
            arguments.Add(turn.SessionId);
        }
        // "-" means: read the message from standard input.
        arguments.Add("-");
        return arguments;
    }

    /// <summary>
    /// Codex can't ask for permission in this kind of session. Its sandbox decides what it can reach.
    /// </summary>
    internal static string SandboxName(PermissionMode mode) => mode switch
    {
        PermissionMode.Plan or PermissionMode.Manual or PermissionMode.DontAsk => "read-only",
        PermissionMode.AcceptEdits or PermissionMode.Auto => "workspace-write",
        PermissionMode.BypassPermissions => "danger-full-access",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>
    /// Codex takes everything after "--image" as a picture until the next option,
    /// so these must come before another option.
    /// </summary>
    internal static List<string> ImageArguments(IReadOnlyList<string> paths)
    {
        List<string> arguments = [];
        foreach (string path in paths)
        {
            arguments.AddRange(["--image", path]);
        }
        return arguments;
    }

    internal static List<string> EffortArguments(EffortLevel? effort)
    {
        return effort is null ? [] : ["--config", $"model_reasoning_effort=\"{effort.Id}\""];
    }

    public async Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        string? program = ToolFinder.Shared.PathOf(HarnessKind.Codex.CommandName());
        if (program is null)
        {
            throw new CrosscodeError("Codex is not installed. Install it, then try again.");
        }

        string schemaFile = Path.Combine(Path.GetTempPath(), $"crosscode-{Guid.NewGuid()}.json");
        await File.WriteAllTextAsync(schemaFile, turn.AnswerSchema, cancellationToken);
        try
        {
            var request = new CommandRequest(program, Arguments(turn, schemaFile), turn.Folder)
            {
                Input = turn.Prompt,
                ExtraEnvironment = turn.ExtraEnvironment
            };
            var builder = new ReplyBuilder();
            CommandResult result = await CommandRunner.Run(
                request, line => Read(line, builder, onActivity), cancellationToken);
            if (!turn.IsQuickQuestion)
            {
                builder.ReadCodexUsage(turn.ExtraEnvironment);
            }
            return builder.MakeReply(HarnessKind.Codex.Name(), result);
        }
        finally
        {
            DeleteTemporaryFile(schemaFile);
        }
    }

    private static void DeleteTemporaryFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Windows cleans up its folder for temporary files itself.
        }
    }

    internal static void Read(string line, ReplyBuilder builder, Action<string> onActivity)
    {
        if (Json.ReadObject(line) is not { } message)
        {
            return;
        }
        JsonObject? item = message.Object("item");
        switch (message.Text("type"))
        {
            case "thread.started":
                builder.SessionId = message.Text("thread_id");
                break;

            case "turn.failed":
                string problem = PlainMessage(message.Object("error").Text("message") ?? "it did not say why");
                builder.Problem = problem;
                if (IsAboutSigningIn(problem))
                {
                    builder.HarnessToSignIn = HarnessKind.Codex;
                }
                break;

            case "item.started":
                if (Describe(item) is { } activity)
                {
                    onActivity(activity);
                }
                break;

            case "item.completed":
                // Codex sends progress messages in the same shape as the answer.
                // The last one is the real answer, so each new one replaces the one before.
                if (item.Text("type") == "agent_message" && item.Text("text") is { } text)
                {
                    builder.Answer = Encoding.UTF8.GetBytes(text);
                    if (Json.ReadObject(text).Text("summary") is { } summary)
                    {
                        onActivity(TextTools.Shorten(summary));
                    }
                }
                break;

            default:
                // Other types carry details that Crosscode does not show.
                break;
        }
    }

    /// <summary>Null for an item that says nothing about what the agent is doing.</summary>
    private static string? Describe(JsonObject? item) => item.Text("type") switch
    {
        "command_execution" => "Running " + TextTools.Shorten(item.Text("command") ?? "a command", limit: 90),
        "file_change" => "Editing " + NamesOfChangedFiles(item),
        _ => null
    };

    private static string NamesOfChangedFiles(JsonObject? item)
    {
        List<string> names = [];
        foreach (JsonObject change in item.Objects("changes"))
        {
            if (change.Text("path") is { } path)
            {
                names.Add(PathTools.LastPart(path));
            }
        }
        return string.Join(", ", names);
    }

    /// <summary>
    /// Codex has no error name for this, so only its text tells. The first one is what the
    /// server answers when nobody is signed in. The others are about a sign-in that has expired.
    /// </summary>
    private static bool IsAboutSigningIn(string problem)
    {
        string[] phrases =
            ["401 Unauthorized", "sign in again", "log in again", HarnessKind.Codex.LoginCommand()];
        return phrases.Any(phrase => problem.Contains(phrase, StringComparison.Ordinal));
    }

    /// <summary>Codex sometimes puts a whole JSON error inside the message text.</summary>
    private static string PlainMessage(string message)
    {
        return Json.ReadObject(message).Object("error").Text("message") ?? message;
    }
}

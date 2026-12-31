using System.Text;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// Runs the user's own agy program, signed in the way they already are.
///
/// The program can be used in two ways, and Crosscode needs both. As a server it can ask for
/// permission, but it can't promise an answer in a fixed form. When it runs a single message
/// it is the other way around. Both can continue the same conversation.
/// </summary>
public sealed class AntigravityAgent : ICodingAgent
{
    private const string RequestForAnswer =
        "Give your final answer to my last request now, in the required form. "
        + "Base it on what you have done so far. Do not use any tools.";

    /// <summary>What the program says when nobody is signed in: "authentication failed or timed out".</summary>
    private const string SignInErrorText = "authentication failed";

    // Conversations

    public async Task<ChatReply> Chat(
        ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        PermissionMode mode = turn.PermissionModeFor(HarnessKind.Antigravity);
        var builder = new ReplyBuilder();
        CommandResult result = await AcpConversation.Run(
            turn, mode, new AntigravityRules(), FindProgram(), ServerArguments(mode), builder, onEvent,
            cancellationToken);
        return builder.MakeChatReply(HarnessKind.Antigravity.Name(), result);
    }

    internal static IReadOnlyList<string> ServerArguments(PermissionMode mode)
    {
        // "acp" stands for Agent Client Protocol, a common way for apps to talk to coding agents.
        if (mode == PermissionMode.BypassPermissions)
        {
            return ["acp", "--dangerously-skip-permissions"];
        }
        return ["acp"];
    }

    // Answers in a fixed form

    public async Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        if (turn.IsQuickQuestion)
        {
            return await AskForAnswer(turn, turn.Prompt, sessionId: null, contextUsage: null, cancellationToken);
        }

        ChatReply work = await Chat(MakeChatTurn(turn), chatEvent =>
        {
            if (chatEvent.Activity is { } activity)
            {
                onActivity(activity);
            }
        }, cancellationToken);

        onActivity("Writing the answer");
        return await AskForAnswer(turn, RequestForAnswer, work.SessionId, work.ContextUsage, cancellationToken);
    }

    internal static ChatTurn MakeChatTurn(AgentTurn turn)
    {
        // Its plan mode would write a document, and Crosscode wants the plan as the answer.
        PermissionMode mode = PermissionMode.Manual;
        if (turn.CanEditFiles)
        {
            mode = turn.Permissions.Mode.Adjusted(HarnessKind.Antigravity, SessionMode.Steps);
        }
        return new ChatTurn(turn.Prompt, turn.CanEditFiles, turn.Folder, turn.ModelId, turn.SessionId)
        {
            Effort = turn.Effort,
            ExtraEnvironment = turn.ExtraEnvironment,
            ImagePaths = turn.ImagePaths,
            Permissions = turn.Permissions with { Mode = mode }
        };
    }

    private static async Task<AgentReply> AskForAnswer(
        AgentTurn turn, string prompt, string? sessionId, ContextUsage? contextUsage,
        CancellationToken cancellationToken)
    {
        var request = new CommandRequest(FindProgram(), AnswerArguments(turn, sessionId), turn.Folder)
        {
            Input = prompt,
            ExtraEnvironment = turn.ExtraEnvironment
        };
        var builder = new ReplyBuilder { ContextUsage = contextUsage };
        CommandResult result = await CommandRunner.Run(request, line => ReadAnswer(line, builder), cancellationToken);
        return builder.MakeReply(HarnessKind.Antigravity.Name(), result);
    }

    /// <summary>In this form, the program refuses everything that needs permission.</summary>
    internal static IReadOnlyList<string> AnswerArguments(AgentTurn turn, string? sessionId)
    {
        List<string> arguments =
        [
            "--output-format", "stream-json", "--json-schema", turn.AnswerSchema,
            // A message that starts with "/" is still a message.
            "--disable-slash-commands"
        ];
        if (turn.ModelId is not null)
        {
            arguments.AddRange(["--model", turn.ModelId]);
        }
        if (turn.IsQuickQuestion)
        {
            arguments.AddRange(["--effort", "low"]);
        }
        else if (turn.Effort is not null)
        {
            arguments.AddRange(["--effort", turn.Effort.Id]);
        }
        if (sessionId is not null)
        {
            arguments.AddRange(["--conversation", sessionId]);
        }
        return arguments;
    }

    internal static void ReadAnswer(string line, ReplyBuilder builder)
    {
        JsonObject? message = Json.ReadObject(line);
        JsonObject? result = message.Object("result");
        if (message.Text("event") != "result" || result is null)
        {
            return;
        }
        builder.SessionId = result.Text("conversation_id");
        if (result.Text("status") != "SUCCESS")
        {
            string problem = result.Text("error") ?? "it did not say why";
            builder.Problem = problem;
            if (problem.Contains(SignInErrorText, StringComparison.Ordinal))
            {
                builder.HarnessToSignIn = HarnessKind.Antigravity;
            }
            return;
        }
        if (result["structured_output"] is { } answer)
        {
            builder.Answer = Encoding.UTF8.GetBytes(answer.ToLine());
        }
    }

    private static string FindProgram()
    {
        string? program = ToolFinder.Shared.PathOf(HarnessKind.Antigravity.CommandName());
        if (program is null)
        {
            throw new CrosscodeError("Antigravity is not installed. Install it from the model menu.");
        }
        return program;
    }
}

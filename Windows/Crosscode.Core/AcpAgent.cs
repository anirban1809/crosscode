using System.Text;
using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// How to start an agent that speaks ACP and nothing else, besides what is special about it.
/// </summary>
internal interface IAcpProgram : IAcpRules
{
    HarnessKind Harness { get; }

    string IAcpRules.AgentName => Harness.Name();

    /// <param name="turn">What the agent has to do.</param>
    /// <param name="mode">The one that really counts for this agent, not always the one that the user chose.</param>
    IReadOnlyList<string> Arguments(ChatTurn turn, PermissionMode mode);

    /// <summary>
    /// Settings that the program reads when it starts. These replace the ones in the session's environment.
    /// </summary>
    IReadOnlyDictionary<string, string> Environment(PermissionMode mode) => new Dictionary<string, string>();
}

/// <summary>
/// Runs an agent that speaks ACP, signed in the way the user already is.
///
/// ACP has no way to promise an answer in a fixed form. For those answers, this describes the form in a
/// message, checks what comes back, and asks again when it does not fit.
/// </summary>
internal sealed class AcpAgent(IAcpProgram program) : ICodingAgent
{
    private const int MaxTriesForAnswer = 3;
    private const string RequestForAnswer =
        "Give your final answer to my last request now. Base it on what you have done so far. Do not use any tools.";
    private const string RequestForOtherForm =
        "I could not read that answer. Give the same answer again in the required form.";

    // Conversations

    public async Task<ChatReply> Chat(
        ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        HarnessKind harness = program.Harness;
        string? path = ToolFinder.Shared.PathOf(harness.CommandName());
        if (path is null)
        {
            throw new CrosscodeError($"{harness.Name()} is not installed. Install it from the model menu.");
        }
        PermissionMode mode = turn.PermissionModeFor(harness);
        foreach ((string name, string value) in program.Environment(mode))
        {
            turn = turn with { ExtraEnvironment = turn.ExtraEnvironment.Setting(name, value) };
        }
        var builder = new ReplyBuilder();
        CommandResult result = await AcpConversation.Run(
            turn, mode, program, path, program.Arguments(turn, mode), builder, onEvent, cancellationToken);
        return builder.MakeChatReply(harness.Name(), result);
    }

    // Answers in a fixed form

    public async Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        if (turn.IsQuickQuestion)
        {
            return await AskForAnswer(turn, turn.Prompt, sessionId: null, cancellationToken);
        }
        ChatReply work = await Chat(MakeWorkTurn(turn), chatEvent =>
        {
            if (chatEvent.Activity is { } activity)
            {
                onActivity(activity);
            }
        }, cancellationToken);
        onActivity("Writing the answer");
        return await AskForAnswer(turn, RequestForAnswer, work.SessionId, cancellationToken);
    }

    internal ChatTurn MakeWorkTurn(AgentTurn turn)
    {
        // A plan mode would write a document, and Crosscode wants the plan as the answer.
        PermissionMode mode = PermissionMode.Manual;
        if (turn.CanEditFiles)
        {
            mode = turn.Permissions.Mode.Adjusted(program.Harness, SessionMode.Steps);
        }
        return new ChatTurn(turn.Prompt, turn.CanEditFiles, turn.Folder, turn.ModelId, turn.SessionId)
        {
            Effort = turn.Effort,
            ExtraEnvironment = turn.ExtraEnvironment,
            ImagePaths = turn.ImagePaths,
            Permissions = turn.Permissions with { Mode = mode }
        };
    }

    /// <summary>The work is done by now, so the agent gets no permission for anything here.</summary>
    private async Task<AgentReply> AskForAnswer(
        AgentTurn turn, string request, string? sessionId, CancellationToken cancellationToken)
    {
        string message = DescribeForm(request, turn.AnswerSchema);
        var answerTurn = new ChatTurn(message, CanEditFiles: false, turn.Folder, turn.ModelId, sessionId)
        {
            Effort = turn.IsQuickQuestion ? new EffortLevel("low") : turn.Effort,
            ExtraEnvironment = turn.ExtraEnvironment,
            Permissions = new TurnPermissions { Mode = PermissionMode.DontAsk }
        };

        for (int i = 0; i < MaxTriesForAnswer; i++)
        {
            var messages = new FinishedMessages();
            ChatReply reply = await Chat(answerTurn, chatEvent =>
            {
                if (chatEvent is ChatEvent.TextFinished finished)
                {
                    messages.Add(finished.Text);
                }
            }, cancellationToken);
            if (FindAnswer(messages.All, turn.AnswerSchema) is { } answer)
            {
                return new AgentReply(answer, reply.SessionId) { ContextUsage = reply.ContextUsage };
            }
            answerTurn = answerTurn with
            {
                SessionId = reply.SessionId,
                Message = DescribeForm(RequestForOtherForm, turn.AnswerSchema)
            };
        }
        throw new CrosscodeError($"{program.Harness.Name()} answered in a form Crosscode could not read. Try again.");
    }

    internal static string DescribeForm(string request, string schema)
    {
        return $"{request}\n\n"
            + "Reply with one JSON object and nothing else: no other text before or after it. "
            + $"It has to follow this JSON Schema:\n{schema}";
    }

    /// <summary>
    /// Agents sometimes write a sentence around the object, or put it in a code block.
    /// The last message comes first, because earlier ones can be about something else.
    /// Null when no message has a fitting object.
    /// </summary>
    internal static byte[]? FindAnswer(IReadOnlyList<string> messages, string schema)
    {
        List<string> requiredNames = Json.ReadObject(schema).Texts("required");
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            string message = messages[i];
            int start = message.IndexOf('{');
            int end = message.LastIndexOf('}');
            if (start < 0 || end < start)
            {
                continue;
            }
            string text = message[start..(end + 1)];
            JsonObject? answer = Json.ReadObject(text);
            if (answer is not null && requiredNames.All(answer.ContainsKey))
            {
                return Encoding.UTF8.GetBytes(text);
            }
        }
        return null;
    }
}

/// <summary>Keeps the messages of an agent. They arrive on a background thread, so a lock protects them.</summary>
internal sealed class FinishedMessages
{
    private readonly Lock changeLock = new();
    private readonly List<string> messages = [];

    public void Add(string message)
    {
        lock (changeLock)
        {
            messages.Add(message);
        }
    }

    public IReadOnlyList<string> All
    {
        get
        {
            lock (changeLock)
            {
                return messages.ToArray();
            }
        }
    }
}

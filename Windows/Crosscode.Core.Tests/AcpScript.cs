using System.Text.Json;
using System.Text.Json.Nodes;
using Crosscode.AcpTestHelper;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>What happened in a conversation with the script.</summary>
internal sealed record AcpScriptOutcome(IReadOnlyList<ChatEvent> Events, List<JsonObject> Sent, ReplyBuilder Builder)
{
    /// <summary>AcpConversation.Run reports a problem when the program ends too early.</summary>
    public bool IsFinished => Builder.Problem is null;

    public List<string> Methods => Sent.Select(message => message.Text("method")).OfType<string>().ToList();

    public List<JsonObject> ParametersOf(string method)
    {
        IEnumerable<JsonObject> requests = Sent.Where(message => message.Text("method") == method);
        return requests.Select(request => request.Object("params")!).ToList();
    }

    /// <summary>What Crosscode answered to the permission questions.</summary>
    public List<string> Decisions
    {
        get
        {
            List<string> decisions = [];
            foreach (JsonObject message in Sent)
            {
                if (message.Object("result").Object("outcome").Text("optionId") is { } decision)
                {
                    decisions.Add(decision);
                }
            }
            return decisions;
        }
    }
}

/// <summary>Plays the part of an agent that speaks ACP, with a small program.</summary>
/// <param name="Abilities">What the agent says it can do, as JSON.</param>
/// <param name="Session">The answer to the request that opens the conversation, as JSON.</param>
internal sealed record AcpScript(string Abilities, string Session)
{
    /// <summary>What the agent prints before the conversation opens, such as the earlier messages.</summary>
    public string[] LinesBeforeSession { get; init; } = [];
    /// <summary>What the agent prints right after the conversation opens, without being asked.</summary>
    public string[] LinesAfterSession { get; init; } = [];
    /// <summary>The ids of the ways to sign in that the agent offers.</summary>
    public string[] SignInMethods { get; init; } = [];
    /// <summary>Why each turn ends. "end_turn" for turns that are not in this list.</summary>
    public string[] StopReasons { get; init; } = [];
    /// <summary>After this line, the agent waits for an answer or for the request to stop.</summary>
    public string? LineThatWaits { get; init; }

    /// <summary>
    /// Each entry of the prompts is what the agent prints after one message, before it says that it
    /// is done. Lines that ask for permission wait for the answer.
    /// </summary>
    public async Task<AcpScriptOutcome> Talk(ChatTurn turn, PermissionMode mode, IAcpRules rules, string[][] prompts)
    {
        using var folder = new TestFolder();
        string sentFile = Path.Combine(folder.Path, "sent.txt");
        string scenarioFile = HelperProgram.WriteScenario(folder, new AcpScenario(
            Abilities, Session, LinesBeforeSession, LinesAfterSession, SignInMethods, StopReasons, prompts, sentFile,
            LineThatWaits));

        var eventLock = new Lock();
        List<ChatEvent> events = [];
        var builder = new ReplyBuilder();
        // A mistake in a test could make both sides wait for each other.
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        CommandResult result = await AcpConversation.Run(
            turn, mode, rules, HelperProgram.DotNet, HelperProgram.AcpArguments(scenarioFile), builder, chatEvent =>
            {
                lock (eventLock)
                {
                    events.Add(chatEvent);
                }
            }, stop.Token);
        if (builder.Problem is null)
        {
            Assert.True(result.ExitCode == 0, result.ErrorOutput);
        }

        List<JsonObject> sent = [];
        foreach (string line in File.ReadAllLines(sentFile))
        {
            sent.Add(Json.ReadObject(line)!);
        }
        return new AcpScriptOutcome(events, sent, builder);
    }

    // Lines that the agent prints

    public static string Update(string details)
    {
        const string start = """{"method":"session/update","params":{"sessionId":"s1","update":{""";
        return start + details + "}}}";
    }

    /// <summary>Without a message id, the agent does not say which message the text belongs to.</summary>
    public static string Text(string text, string? message = null)
    {
        string messageId = message is null ? "" : $"\"messageId\":\"{message}\",";
        return Update(
            $$"""
            "sessionUpdate":"agent_message_chunk",{{messageId}}"content":{"type":"text","text":"{{text}}"}
            """);
    }

    /// <summary>A text as it looks inside JSON, with its quotes. The paths of Windows need this.</summary>
    public static string Quoted(string text) => JsonSerializer.Serialize(text);
}

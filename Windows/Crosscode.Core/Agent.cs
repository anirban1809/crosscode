using System.Collections.Concurrent;
namespace Crosscode.Core;

/// <summary>One message to an agent.</summary>
/// <param name="AnswerSchema">
/// Describes the shape of the answer, written as JSON Schema (a standard way to describe JSON data).
/// </param>
/// <param name="SessionId">Continues an earlier conversation when set.</param>
public sealed record AgentTurn(
    string Prompt, string AnswerSchema, bool CanEditFiles, string Folder, string? ModelId, string? SessionId)
{
    /// <summary>Null means that the agent uses its own setting.</summary>
    public EffortLevel? Effort { get; init; }

    public ValueMap<string, string> ExtraEnvironment { get; init; } = ValueMap<string, string>.Empty;

    /// <summary>Pictures that go with the prompt.</summary>
    public ValueList<string> ImagePaths { get; init; } = [];

    /// <summary>
    /// True for a small question that needs no files, no tools and no follow-up.
    /// The agent then skips everything that would make the answer slower.
    /// </summary>
    public bool IsQuickQuestion { get; init; }

    public TurnPermissions Permissions { get; init; } = new();
}

/// <param name="Answer">JSON text that follows the schema in the turn.</param>
public sealed record AgentReply(byte[] Answer, string? SessionId)
{
    public ValueList<UsageLimit> Limits { get; init; } = [];

    /// <summary>Null when the agent did not report it.</summary>
    public ContextUsage? ContextUsage { get; init; }
}

public interface IAgent
{
    /// <summary>
    /// onActivity receives short descriptions of what the agent is doing. It can be called on any thread.
    /// </summary>
    Task<AgentReply> Run(AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default);
}

/// <summary>An agent that can do both: answer in a fixed form, and have a conversation.</summary>
public interface ICodingAgent : IAgent, IChatAgent;

public static class AgentFactory
{
    public static ICodingAgent MakeAgent(HarnessKind harness) => harness switch
    {
        HarnessKind.ClaudeCode => new ClaudeCodeAgent(),
        HarnessKind.Codex => new CodexAgent(),
        HarnessKind.Antigravity => new AntigravityAgent(),
        HarnessKind.OpenCode => new AcpAgent(new OpenCodeRules()),
        HarnessKind.GrokBuild => new AcpAgent(new GrokRules()),
        HarnessKind.MuseCode => new AcpAgent(new MuseRules()),
        HarnessKind.Kiro => new AcpAgent(new KiroRules()),
        HarnessKind.OpenRouter => new OpenRouterAgent(),
        _ => throw new ArgumentOutOfRangeException(nameof(harness))
    };
}

/// <summary>
/// Keeps the parts of an agent's output that Crosscode needs.
/// Output arrives on a background thread, so a lock protects the values.
/// </summary>
internal sealed class ReplyBuilder
{
    private readonly Lock changeLock = new();
    private byte[]? answer;
    private string? sessionId;
    private ValueList<UsageLimit> limits = [];
    private ContextUsage? contextUsage;
    private string? problem;
    private HarnessKind? harnessToSignIn;

    /// <summary>The text of files that Codex is editing now, by the id of the edit.</summary>
    public ConcurrentDictionary<string, string> TextBeforeEdit { get; } = new();

    public byte[]? Answer
    {
        get { lock (changeLock) { return answer; } }
        set { lock (changeLock) { answer = value; } }
    }

    public string? SessionId
    {
        get { lock (changeLock) { return sessionId; } }
        set { lock (changeLock) { sessionId = value; } }
    }

    public ValueList<UsageLimit> Limits
    {
        get { lock (changeLock) { return limits; } }
        set { lock (changeLock) { limits = value; } }
    }

    public ContextUsage? ContextUsage
    {
        get { lock (changeLock) { return contextUsage; } }
        set { lock (changeLock) { contextUsage = value; } }
    }

    public string? Problem
    {
        get { lock (changeLock) { return problem; } }
        set { lock (changeLock) { problem = value; } }
    }

    /// <summary>The agent to sign in to, when that would solve the problem. Null for other problems.</summary>
    public HarnessKind? HarnessToSignIn
    {
        get { lock (changeLock) { return harnessToSignIn; } }
        set { lock (changeLock) { harnessToSignIn = value; } }
    }

    public AgentReply MakeReply(string agentName, CommandResult result)
    {
        CheckForProblem(agentName, result);
        if (Answer is not { } finishedAnswer)
        {
            throw new CrosscodeError($"{agentName} finished without an answer. Try again.");
        }
        return new AgentReply(finishedAnswer, SessionId) { Limits = Limits, ContextUsage = ContextUsage };
    }

    public ChatReply MakeChatReply(string agentName, CommandResult result)
    {
        CheckForProblem(agentName, result);
        return new ChatReply(SessionId, Limits, ContextUsage);
    }

    /// <summary>Throws an error when the agent did not finish its work.</summary>
    public void CheckForProblem(string agentName, CommandResult result)
    {
        if (Problem is { } reportedProblem)
        {
            string message = $"{agentName} stopped: {reportedProblem}";
            if (HarnessToSignIn is { } harness)
            {
                throw new SignInNeededError(harness, message);
            }
            throw new CrosscodeError(message);
        }
        if (result.ExitCode != 0)
        {
            string reason = result.ErrorOutput.Trim();
            throw new CrosscodeError($"{agentName} stopped with an error. {reason}");
        }
    }

    public void ReadCodexUsage(IReadOnlyDictionary<string, string> extraEnvironment)
    {
        if (SessionId is not { } codexSession)
        {
            return;
        }
        var environment = new Dictionary<string, string>(ToolFinder.Shared.Environment);
        foreach ((string name, string value) in extraEnvironment)
        {
            environment[name] = value;
        }
        ContextUsage = Core.ContextUsage.ReadCodex(codexSession, environment);
    }
}

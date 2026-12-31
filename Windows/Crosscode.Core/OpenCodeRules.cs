using System.Text.Json;

namespace Crosscode.Core;

/// <summary>
/// How to start OpenCode, and what is special about it.
///
/// OpenCode allows everything unless its settings say otherwise. So Crosscode gives it settings that
/// make it ask, and then answers the questions that the user's mode already answers.
/// </summary>
internal sealed class OpenCodeRules : IAcpProgram
{
    public HarnessKind Harness => HarnessKind.OpenCode;
    /// <summary>OpenCode signs in to other companies one by one, and only in the terminal.</summary>
    public HarnessKind? HarnessToSignIn => null;
    public bool HasModesForFewerQuestions => false;
    public string CommandField => "command";
    public string SummaryField => "description";

    /// <summary>One rule of OpenCode. When several fit, the last one counts.</summary>
    /// <param name="Action">The kind of tool, or "*" for all of them.</param>
    /// <param name="Effect">"allow", "ask" or "deny".</param>
    private sealed record Rule(string Action, string Effect)
    {
        /// <summary>The files or commands that this is about.</summary>
        public string Resource { get; init; } = "*";
    }

    private sealed record AgentSettings(List<Rule> Permissions);

    private sealed record Settings(List<Rule> Permissions, Dictionary<string, AgentSettings> Agents);

    /// <summary>The two modes of OpenCode, and the helpers that it can start.</summary>
    private static readonly string[] BuiltInAgents = ["build", "plan", "general", "explore"];

    public string? ModeId(PermissionMode mode)
    {
        return mode == PermissionMode.Plan ? "plan" : "build";
    }

    public IReadOnlyList<string> Arguments(ChatTurn turn, PermissionMode mode) => ["acp"];

    public IReadOnlyDictionary<string, string> Environment(PermissionMode mode)
    {
        List<Rule> rules = MakeRules(mode);
        // A project can have its own rules for one of these agents, and those would count more than the
        // general ones. Setting the rules for each agent too makes sure that these come last.
        var agents = new Dictionary<string, AgentSettings>();
        foreach (string name in BuiltInAgents)
        {
            agents[name] = new AgentSettings(rules);
        }
        string settings = JsonSerializer.Serialize(new Settings(rules, agents), JsonSerializerOptions.Web);
        return new Dictionary<string, string> { ["OPENCODE_CONFIG_CONTENT"] = settings };
    }

    private static List<Rule> MakeRules(PermissionMode mode)
    {
        List<Rule> rules = [new Rule("*", "ask")];
        foreach (string harmlessAction in new[] { "read", "glob", "grep", "skill", "todowrite" })
        {
            rules.Add(new Rule(harmlessAction, "allow"));
        }
        // These files often have passwords in them.
        rules.Add(new Rule("read", "ask") { Resource = "*.env" });
        rules.Add(new Rule("read", "ask") { Resource = "*.env.*" });
        // Crosscode can't show the questions of this tool. Without it, the agent asks in its answer.
        rules.Add(new Rule("question", "deny"));
        if (mode == PermissionMode.Plan)
        {
            // The rule at the top would otherwise weaken OpenCode's own plan mode, which refuses edits.
            rules.Add(new Rule("edit", "deny"));
        }
        return rules;
    }
}

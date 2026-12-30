import Foundation

/// How to start OpenCode, and what is special about it.
///
/// OpenCode allows everything unless its settings say otherwise. So Crosscode gives it settings that
/// make it ask, and then answers the questions that the user's mode already answers.
struct OpenCodeRules: ACPProgram {
    let harness = HarnessKind.openCode
    /// OpenCode signs in to other companies one by one, and only in the terminal.
    let harnessToSignIn: HarnessKind? = nil
    let hasModesForFewerQuestions = false
    let commandField = "command"
    let summaryField = "description"

    /// One rule of OpenCode. When several fit, the last one counts.
    private struct Rule: Encodable {
        /// The kind of tool, or "*" for all of them.
        var action: String
        /// The files or commands that this is about.
        var resource = "*"
        /// "allow", "ask" or "deny".
        var effect: String
    }

    private struct AgentSettings: Encodable {
        var permissions: [Rule]
    }

    private struct Settings: Encodable {
        var permissions: [Rule]
        var agents: [String: AgentSettings]
    }

    /// The two modes of OpenCode, and the helpers that it can start.
    private static let builtInAgents = ["build", "plan", "general", "explore"]

    func modeID(for mode: PermissionMode) -> String? {
        return mode == .plan ? "plan" : "build"
    }

    func arguments(for turn: ChatTurn, mode: PermissionMode) -> [String] {
        return ["acp"]
    }

    func environment(for mode: PermissionMode) -> [String: String] {
        let rules = Self.makeRules(for: mode)
        // A project can have its own rules for one of these agents, and those would count more than the
        // general ones. Setting the rules for each agent too makes sure that these come last.
        var agents: [String: AgentSettings] = [:]
        for name in Self.builtInAgents {
            agents[name] = AgentSettings(permissions: rules)
        }
        let settings = Settings(permissions: rules, agents: agents)
        // These are only names and texts, so turning them into JSON can't fail.
        let data = try! JSONEncoder().encode(settings)
        return ["OPENCODE_CONFIG_CONTENT": String(decoding: data, as: UTF8.self)]
    }

    private static func makeRules(for mode: PermissionMode) -> [Rule] {
        var rules = [Rule(action: "*", effect: "ask")]
        for harmlessAction in ["read", "glob", "grep", "skill", "todowrite"] {
            rules.append(Rule(action: harmlessAction, effect: "allow"))
        }
        // These files often have passwords in them.
        rules.append(Rule(action: "read", resource: "*.env", effect: "ask"))
        rules.append(Rule(action: "read", resource: "*.env.*", effect: "ask"))
        // Crosscode can't show the questions of this tool. Without it, the agent asks in its answer.
        rules.append(Rule(action: "question", effect: "deny"))
        if mode == .plan {
            // The rule at the top would otherwise weaken OpenCode's own plan mode, which refuses edits.
            rules.append(Rule(action: "edit", effect: "deny"))
        }
        return rules
    }
}

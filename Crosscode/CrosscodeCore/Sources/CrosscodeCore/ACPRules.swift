import Foundation

/// What is special about one agent that speaks ACP. This stands for Agent Client Protocol,
/// a common way for apps to talk to coding agents.
///
/// `ACPConversation` does everything that these agents have in common. To support another agent,
/// write its rules, start its program, and pass both to `ACPConversation.run`.
protocol ACPRules: Sendable {
    /// For messages to the user.
    var agentName: String { get }

    /// The agent to sign in to when the program says that nobody is. Nil when Crosscode can't help with that.
    var harnessToSignIn: HarnessKind? { get }

    /// True when the program itself knows "Accept edits" and "Bypass permissions".
    /// When false, it asks about everything, and Crosscode gives the answers that the mode promises.
    var hasModesForFewerQuestions: Bool { get }

    /// Where the details of a tool have the command. The protocol leaves this name to each agent.
    var commandField: String { get }

    /// Where the details of a tool have a short description of it.
    var summaryField: String { get }

    /// The agent's own name for a mode. Nil leaves the agent in the mode it starts in.
    func modeID(for mode: PermissionMode) -> String?

    /// The text of the plan, when the agent uses this tool to hand one over. Nil for all other tools.
    func readPlan(_ toolCall: ACPToolCall) -> String?

    /// The text of the plan, for agents that hand it over with a request of their own.
    /// Empty when the agent wrote no plan. Nil for all other requests.
    func readPlan(fromRequest method: String, parameters: [String: Any]) -> String?

    /// True for a tool that only hands over the plan, which the user sees in another way.
    func isPlanTool(_ toolCall: ACPToolCall) -> Bool

    /// What to tell the agent before the user's message. Nil when the mode itself says enough.
    func instruction(for mode: PermissionMode) -> String?

    /// The ways to sign in that use what the program has already saved, with the best one first.
    /// Crosscode uses one of these when the agent offers it. The others would ask the user for something.
    var savedSignInMethods: [String] { get }

    /// True when the agent can change its mode, but does not say so.
    var hidesItsModes: Bool { get }
}

/// Most agents have nothing special in these places.
extension ACPRules {
    var savedSignInMethods: [String] { return [] }
    var hidesItsModes: Bool { return false }

    func readPlan(_ toolCall: ACPToolCall) -> String? {
        return nil
    }

    func readPlan(fromRequest method: String, parameters: [String: Any]) -> String? {
        return nil
    }

    func isPlanTool(_ toolCall: ACPToolCall) -> Bool {
        return false
    }

    func instruction(for mode: PermissionMode) -> String? {
        return nil
    }
}

import Foundation

/// A setting that only one agent has.
struct ACPSetting: Equatable {
    var id: String
    var value: String
}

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

    /// A way to sign in that the agent only offers when nobody is signed in.
    /// Nil when the agent says that in another way.
    var signInMethodWhenSignedOut: String? { get }

    /// True when the agent starts with the work right after it hands over its plan.
    /// Crosscode then stops it, and asks the user first.
    var startsWithoutAskingAboutPlan: Bool { get }

    /// How long to wait for the models of an agent that can open a conversation before it knows them.
    var secondsToWaitForModels: Double { get }

    /// False when the agent still has to load its models. It then sends its settings again later.
    func hasLoadedModels(_ settings: [[String: Any]]) -> Bool

    /// More settings to change before the message, besides the model, the effort and the mode.
    func settings(for mode: PermissionMode, canEditFiles: Bool) -> [ACPSetting]

    /// True for a question about files that the agent has already changed, instead of about a tool.
    func isAboutChangedFiles(_ question: [String: Any]) -> Bool

    /// The change that the agent asks about. Nil when it is not exactly one, or not known.
    func readFileChange(_ toolCall: ACPToolCall) -> ACPToolCall.FileChange?
}

/// Most agents have nothing special in these places.
extension ACPRules {
    var savedSignInMethods: [String] { return [] }
    var hidesItsModes: Bool { return false }
    var signInMethodWhenSignedOut: String? { return nil }
    var startsWithoutAskingAboutPlan: Bool { return false }
    var secondsToWaitForModels: Double { return 0 }

    func hasLoadedModels(_ settings: [[String: Any]]) -> Bool {
        return true
    }

    func settings(for mode: PermissionMode, canEditFiles: Bool) -> [ACPSetting] {
        return []
    }

    func isAboutChangedFiles(_ question: [String: Any]) -> Bool {
        return false
    }

    func readFileChange(_ toolCall: ACPToolCall) -> ACPToolCall.FileChange? {
        let changes = toolCall.fileChanges
        return changes.count == 1 ? changes[0] : nil
    }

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

/// How to start Grok Build, and what is special about it.
struct GrokRules: ACPProgram {
    let harness = HarnessKind.grokBuild
    let harnessToSignIn: HarnessKind? = .grokBuild
    /// Grok has these modes, but not when it runs as a server.
    let hasModesForFewerQuestions = false
    let commandField = "command"
    let summaryField = "description"
    /// The sign-in of the user, or else the key in the session's environment.
    let savedSignInMethods = ["cached_token", "xai.api_key"]
    let hidesItsModes = true

    private static let planRequest = "_x.ai/exit_plan_mode"
    private static let planTool = "exit_plan_mode"

    func modeID(for mode: PermissionMode) -> String? {
        switch mode {
        case .plan: return "plan"
        // Only the program's own option starts this one.
        case .auto: return nil
        // Grok then asks about everything, and Crosscode gives the answers that the mode promises.
        case .manual, .acceptEdits, .dontAsk, .bypassPermissions: return "default"
        }
    }

    func arguments(for turn: ChatTurn, mode: PermissionMode) -> [String] {
        // Without this option, the mode in the user's own settings would count.
        var arguments = ["--permission-mode", Self.permissionModeName(for: mode), "agent"]
        // Other windows of Grok can share one program, which keeps its own mode.
        arguments += ["--no-leader", "stdio"]
        return arguments
    }

    private static func permissionModeName(for mode: PermissionMode) -> String {
        switch mode {
        case .plan: return "plan"
        case .auto: return "auto"
        case .manual, .acceptEdits, .dontAsk, .bypassPermissions: return "default"
        }
    }

    func readPlan(fromRequest method: String, parameters: [String: Any]) -> String? {
        if method != Self.planRequest {
            return nil
        }
        return parameters["planContent"] as? String ?? ""
    }

    func isPlanTool(_ toolCall: ACPToolCall) -> Bool {
        let details = toolCall.input["variant"] as? String
        return toolCall.title == Self.planTool || details == "ExitPlanMode"
    }
}

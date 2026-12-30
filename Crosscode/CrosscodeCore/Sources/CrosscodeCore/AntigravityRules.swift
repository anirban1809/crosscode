/// What is special about Antigravity when Crosscode talks to it as a server.
struct AntigravityRules: ACPRules {
    let agentName = HarnessKind.antigravity.name
    let harnessToSignIn: HarnessKind? = .antigravity
    let hasModesForFewerQuestions = true
    let commandField = "CommandLine"
    let summaryField = "toolSummary"

    func modeID(for mode: PermissionMode) -> String? {
        switch mode {
        case .plan: return "plan"
        case .acceptEdits: return "accept-edits"
        case .auto: return "auto"
        // For "Don't ask", the server asks and Crosscode refuses.
        // "Bypass permissions" is an option of the program, and this mode does not change that.
        case .manual, .dontAsk, .bypassPermissions: return "default"
        }
    }

    /// Documents for the user, such as a plan, come with a description. Files of the project do not.
    func readPlan(_ toolCall: ACPToolCall) -> String? {
        let description = toolCall.input["ArtifactMetadata"] as? [String: Any]
        guard description?["UserFacing"] as? Bool == true, let plan = toolCall.input["Content"] as? String else {
            return nil
        }
        return plan.isEmpty ? nil : plan
    }
}

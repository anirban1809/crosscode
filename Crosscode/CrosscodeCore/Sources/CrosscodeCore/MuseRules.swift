/// How to start Muse Code, and what is special about it.
///
/// Muse Code edits files in its folder without asking, in every mode. So Crosscode turns editing off
/// when the user's mode does not allow it.
struct MuseRules: ACPProgram {
    let harness = HarnessKind.museCode
    let harnessToSignIn: HarnessKind? = .museCode
    let hasModesForFewerQuestions = true
    let commandField = "command"
    let summaryField = "description"

    func modeID(for mode: PermissionMode) -> String? {
        switch mode {
        case .plan, .manual, .acceptEdits: return "promptUnmatched"
        case .auto: return "onRequest"
        case .dontAsk: return "denyUnmatched"
        case .bypassPermissions: return "allowAll"
        }
    }

    func arguments(for turn: ChatTurn, mode: PermissionMode) -> [String] {
        // Crosscode can't show the questions of the tool that this leaves out.
        var arguments = ["acp", "--disable-request-user-input"]
        if let modelID = turn.modelID {
            arguments += ["--model", modelID]
        }
        let canOnlyRead = mode == .plan || mode == .dontAsk
        if canOnlyRead || !turn.canEditFiles {
            arguments.append("--disable-write")
        }
        if mode == .bypassPermissions {
            arguments.append("--disable-sandbox")
        }
        return arguments
    }

    func environment(for mode: PermissionMode) -> [String: String] {
        if mode == .auto {
            return [:]
        }
        // By default, a model answers the questions about permission. This lets the user answer them.
        return ["MUSE_DISABLE_APPROVAL_JUDGE": "1"]
    }

    /// Muse Code has no plan mode of its own.
    func instruction(for mode: PermissionMode) -> String? {
        return mode == .plan ? CodexAgent.requestToPlan : nil
    }
}

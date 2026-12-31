/// How to start Kiro, and what is special about it.
struct KiroRules: ACPProgram {
    let harness = HarnessKind.kiro
    let harnessToSignIn: HarnessKind? = .kiro
    let hasModesForFewerQuestions = false
    let commandField = "command"
    let summaryField = "description"
    let startsWithoutAskingAboutPlan = true
    let signInMethodWhenSignedOut: String? = "kiro-login"
    /// Usually less than a second, but the models come from the internet.
    var secondsToWaitForModels = 20.0

    private static let planTool = "Switch to Execution"

    func modeID(for mode: PermissionMode) -> String? {
        switch mode {
        case .plan: return "plan"
        // Kiro then asks about everything, and Crosscode gives the answers that the mode promises.
        case .manual, .acceptEdits, .auto, .dontAsk, .bypassPermissions: return "vibe"
        }
    }

    func arguments(for turn: ChatTurn, mode: PermissionMode) -> [String] {
        // The user's own settings can name an older engine, which has other modes.
        return ["acp", "--agent-engine", "v3"]
    }

    /// Until its models are loaded, Kiro offers none, or only the one that an earlier conversation used.
    /// Only loaded models have details, such as their price.
    func hasLoadedModels(_ settings: [[String: Any]]) -> Bool {
        let modelSetting = settings.first { $0["category"] as? String == "model" }
        let models = modelSetting?["options"] as? [[String: Any]] ?? []
        return models.contains { $0["_meta"] != nil }
    }

    /// The user may have told Kiro earlier to always allow edits, and then it does not ask about them.
    /// Without its autopilot, it still asks Crosscode about the changed files, and takes them back when refused.
    func settings(for mode: PermissionMode, canEditFiles: Bool) -> [ACPSetting] {
        let mayEdit = canEditFiles && mode != .plan
        return [ACPSetting(id: "autopilot", value: mayEdit ? "on" : "off")]
    }

    func isAboutChangedFiles(_ question: [String: Any]) -> Bool {
        let details = question["_meta"] as? [String: Any]
        let kiroDetails = details?["kiro"] as? [String: Any]
        return kiroDetails?["type"] as? String == "turn_approval"
    }

    func readPlan(_ toolCall: ACPToolCall) -> String? {
        if toolCall.title != Self.planTool {
            return nil
        }
        return toolCall.input["plan"] as? String
    }

    /// Kiro only describes the change itself after it has made it. Before that, the text is in the input of the tool.
    func readFileChange(_ toolCall: ACPToolCall) -> ACPToolCall.FileChange? {
        let input = toolCall.input
        if toolCall.title == "Write File", let newText = input["text"] as? String {
            return ACPToolCall.FileChange(path: toolCall.filePath, oldText: "", newText: newText)
        }
        let replacesAll = input["replace_all"] as? Bool ?? false
        guard let oldText = input["oldStr"] as? String, let newText = input["newStr"] as? String,
              !oldText.isEmpty, !replacesAll else {
            // Crosscode then shows everything that is in the input.
            return nil
        }
        return ACPToolCall.FileChange(path: toolCall.filePath, oldText: oldText, newText: newText)
    }
}

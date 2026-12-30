import Foundation

/// Answers the permission questions that Claude Code asks while it works.
///
/// Claude Code prints each question as a line of JSON, and waits until it reads the
/// answer from its input. That input must stay open until the agent is done.
final class ClaudePermissions: @unchecked Sendable {
    private let lock = NSLock()
    private var openQuestions: [String: Task<Void, Never>] = [:]
    private let input: LiveInput
    private let askUser: PermissionHandler
    /// False when Crosscode wants the plan as the answer, and starts the work itself.
    private let canApprovePlans: Bool
    private var hasAskedForUsage = false
    /// Claude Code answers right away. Older versions may not answer at all.
    private static let secondsToWaitForUsage = 3.0

    static let planTool = "ExitPlanMode"

    init(input: LiveInput, canApprovePlans: Bool, askUser: @escaping PermissionHandler) {
        self.input = input
        self.canApprovePlans = canApprovePlans
        self.askUser = askUser
    }

    static func arguments(canAsk: Bool) -> [String] {
        if canAsk {
            // "stdio" means: ask in the output, and read the answer from the input.
            return ["--permission-prompts", "host", "--permission-prompt-tool", "stdio"]
        }
        // Nobody is there to answer, so refuse instead of waiting forever.
        return ["--permission-prompts", "none"]
    }

    /// Looks at one line of output. Ignores lines that have nothing to do with permissions.
    func read(_ line: String) {
        guard let event = readJSONObject(line) else {
            return
        }
        let id = event["request_id"] as? String ?? ""
        switch event["type"] as? String {
        case "control_request":
            answer(event["request"] as? [String: Any] ?? [:], id: id)
        case "control_cancel_request":
            let question = lock.withLock { openQuestions.removeValue(forKey: id) }
            question?.cancel()
        case "result":
            askForUsage()
        case "control_response":
            let response = event["response"] as? [String: Any]
            if response?["request_id"] as? String == ContextUsage.claudeRequestID {
                input.close()
            }
        default:
            break
        }
    }

    /// The agent is done, and ends when its input closes. First ask how full its context is now.
    private func askForUsage() {
        let isFirstTime = lock.withLock {
            defer { hasAskedForUsage = true }
            return !hasAskedForUsage
        }
        if !isFirstTime {
            return
        }
        sendLine(ContextUsage.claudeRequest)
        let input = input
        DispatchQueue.global().asyncAfter(deadline: .now() + Self.secondsToWaitForUsage) {
            input.close()
        }
    }

    private func answer(_ request: [String: Any], id: String) {
        guard request["subtype"] as? String == "can_use_tool" else {
            // Without an answer, Claude Code would wait forever.
            send(["subtype": "error", "request_id": id, "error": "Crosscode does not support this request."])
            return
        }
        let question = ClaudePermissions.makeRequest(request, id: id)
        if question.kind == .plan && !canApprovePlans {
            sendDecision(["behavior": "deny", "message": "Do not start yet. Give the plan as your answer."], id: id)
            return
        }

        let allowDecision = ClaudePermissions.makeAllowDecision(request, isPlan: question.kind == .plan)
        let denyDecision = ClaudePermissions.makeDenyDecision(isPlan: question.kind == .plan)
        lock.withLock {
            openQuestions[id] = Task {
                let answer = await askUser(question)
                if Task.isCancelled {
                    // Claude Code took the question back.
                    return
                }
                sendDecision(answer == .allow ? allowDecision : denyDecision, id: id)
                _ = lock.withLock { openQuestions.removeValue(forKey: id) }
            }
        }
    }

    private func sendDecision(_ decision: [String: Any], id: String) {
        send(["subtype": "success", "request_id": id, "response": decision])
    }

    private func send(_ response: [String: Any]) {
        sendLine(["type": "control_response", "response": response])
    }

    private func sendLine(_ message: [String: Any]) {
        if let line = try? JSONSerialization.data(withJSONObject: message) {
            input.send(String(decoding: line, as: UTF8.self) + "\n")
        }
    }

    static func makeAllowDecision(_ request: [String: Any], isPlan: Bool) -> [String: Any] {
        var decision: [String: Any] = ["behavior": "allow", "updatedInput": request["input"] ?? [String: Any]()]
        if isPlan {
            // The user has agreed to the whole plan, so do not ask again for each edit.
            decision["updatedPermissions"] = [
                ["type": "setMode", "mode": PermissionMode.acceptEdits.rawValue, "destination": "session"]
            ]
        }
        return decision
    }

    static func makeDenyDecision(isPlan: Bool) -> [String: Any] {
        var message = "The user did not allow this. Do not try to do the same thing in another way."
        if isPlan {
            message = "The user does not want to start yet. Stop here and wait for their next message."
        }
        return ["behavior": "deny", "message": message]
    }

    /// Turns a question from Claude Code into one for the user.
    /// The details are never cut short, because the user decides based on them.
    static func makeRequest(_ request: [String: Any], id: String) -> PermissionRequest {
        let tool = request["tool_name"] as? String ?? "a tool"
        let input = request["input"] as? [String: Any] ?? [:]
        let filePath = input["file_path"] as? String ?? input["notebook_path"] as? String ?? ""
        let fileName = URL(fileURLWithPath: filePath).lastPathComponent
        let description = input["description"] as? String ?? ""

        switch tool {
        case planTool:
            return PermissionRequest(
                id: id, kind: .plan, title: "Start with this plan?", note: "It can then edit files without asking.")
        case "Bash":
            return PermissionRequest(
                id: id, kind: .command, title: "Run this command?", note: description,
                details: input["command"] as? String ?? "")
        case "Edit":
            let oldLines = markLines(input["old_string"], with: "-")
            let newLines = markLines(input["new_string"], with: "+")
            return PermissionRequest(
                id: id, kind: .edit, title: "Edit \(fileName)?", note: filePath,
                details: (oldLines + newLines).joined(separator: "\n"))
        case "Write":
            return PermissionRequest(
                id: id, kind: .edit, title: "Write \(fileName)?", note: filePath,
                details: input["content"] as? String ?? "")
        case "Read":
            return PermissionRequest(id: id, kind: .other, title: "Read \(fileName)?", note: filePath)
        case "WebFetch":
            return PermissionRequest(
                id: id, kind: .other, title: "Open this page?", details: input["url"] as? String ?? "")
        default:
            return PermissionRequest(
                id: id, kind: .other, title: "Use \(tool)?", note: description, details: plainText(of: input))
        }
    }

    static func markLines(_ text: Any?, with mark: String) -> [String] {
        guard let text = text as? String, !text.isEmpty else {
            return []
        }
        return text.components(separatedBy: "\n").map { "\(mark) \($0)" }
    }

    static func plainText(of input: [String: Any]) -> String {
        if input.isEmpty {
            return ""
        }
        let options: JSONSerialization.WritingOptions = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        guard let data = try? JSONSerialization.data(withJSONObject: input, options: options) else {
            return ""
        }
        return String(decoding: data, as: UTF8.self)
    }
}

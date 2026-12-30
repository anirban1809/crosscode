import Foundation

/// Runs the user's own `codex` program, signed in the way they already are.
public struct CodexAgent: Agent {
    public init() {}

    static func arguments(for turn: AgentTurn, schemaFile: String) -> [String] {
        var sandbox = "read-only"
        if turn.canEditFiles {
            sandbox = sandboxName(for: turn.permissions.mode.adjusted(for: .codex, in: .steps))
        }

        var arguments = ["exec"]
        if turn.sessionID != nil {
            arguments.append("resume")
        }
        // Codex refuses folders without git, unless told that the user chose one.
        arguments.append("--skip-git-repo-check")
        arguments += imageArguments(turn.imagePaths)
        // The "resume" command has no --sandbox option, so set it as a config value.
        arguments += ["--json", "--config", "sandbox_mode=\"\(sandbox)\"", "--output-schema", schemaFile]
        if let modelID = turn.modelID {
            arguments += ["--model", modelID]
        }
        arguments += effortArguments(turn.effort)
        if turn.isQuickQuestion {
            // Think only a little, and do not save the conversation.
            arguments += ["--config", "model_reasoning_effort=\"low\"", "--ephemeral"]
        }
        if let sessionID = turn.sessionID {
            arguments.append(sessionID)
        }
        // "-" means: read the message from standard input.
        arguments.append("-")
        return arguments
    }

    /// Codex can't ask for permission in this kind of session. Its sandbox decides what it can reach.
    static func sandboxName(for mode: PermissionMode) -> String {
        switch mode {
        case .plan, .manual, .dontAsk: return "read-only"
        case .acceptEdits, .auto: return "workspace-write"
        case .bypassPermissions: return "danger-full-access"
        }
    }

    /// Codex takes everything after "--image" as a picture until the next option,
    /// so these must come before another option.
    static func imageArguments(_ paths: [String]) -> [String] {
        var arguments: [String] = []
        for path in paths {
            arguments += ["--image", path]
        }
        return arguments
    }

    static func effortArguments(_ effort: EffortLevel?) -> [String] {
        guard let effort else {
            return []
        }
        return ["--config", "model_reasoning_effort=\"\(effort.id)\""]
    }

    public func run(
        _ turn: AgentTurn,
        onActivity: @escaping @Sendable (String) -> Void
    ) async throws -> AgentReply {
        guard let program = ToolFinder.shared.path(of: HarnessKind.codex.commandName) else {
            throw CrosscodeError("Codex is not installed. Install it, then try again.")
        }

        let schemaFile = FileManager.default.temporaryDirectory
            .appendingPathComponent("crosscode-\(UUID().uuidString).json")
        try Data(turn.answerSchema.utf8).write(to: schemaFile)
        defer { try? FileManager.default.removeItem(at: schemaFile) }

        let request = CommandRequest(
            program: program,
            arguments: CodexAgent.arguments(for: turn, schemaFile: schemaFile.path),
            folder: turn.folder,
            input: turn.prompt,
            extraEnvironment: turn.extraEnvironment
        )
        let builder = ReplyBuilder()
        let result = try await CommandRunner.run(request) { line in
            CodexAgent.read(line, into: builder, onActivity: onActivity)
        }
        if !turn.isQuickQuestion {
            builder.readCodexUsage(extraEnvironment: turn.extraEnvironment)
        }
        return try builder.makeReply(agentName: HarnessKind.codex.name, result: result)
    }

    static func read(_ line: String, into builder: ReplyBuilder, onActivity: (String) -> Void) {
        guard let event = readJSONObject(line), let type = event["type"] as? String else {
            return
        }

        switch type {
        case "thread.started":
            builder.sessionID = event["thread_id"] as? String

        case "turn.failed":
            let error = event["error"] as? [String: Any]
            let message = error?["message"] as? String ?? "it did not say why"
            let problem = plainMessage(message)
            builder.problem = problem
            if isAboutSigningIn(problem) {
                builder.harnessToSignIn = .codex
            }

        case "item.started":
            if let item = event["item"] as? [String: Any], let activity = describe(item) {
                onActivity(activity)
            }

        case "item.completed":
            guard let item = event["item"] as? [String: Any], item["type"] as? String == "agent_message" else {
                return
            }
            // Codex sends progress messages in the same shape as the answer.
            // The last one is the real answer, so each new one replaces the one before.
            if let text = item["text"] as? String {
                builder.answer = Data(text.utf8)
                if let summary = readJSONObject(text)?["summary"] as? String {
                    onActivity(shorten(summary))
                }
            }

        default:
            // Other event types carry details that Crosscode does not show.
            break
        }
    }

    private static func describe(_ item: [String: Any]) -> String? {
        switch item["type"] as? String {
        case "command_execution":
            let command = item["command"] as? String ?? "a command"
            return "Running " + shorten(command, to: 90)
        case "file_change":
            let changes = item["changes"] as? [[String: Any]] ?? []
            let names = changes.compactMap { change -> String? in
                guard let path = change["path"] as? String else {
                    return nil
                }
                return URL(fileURLWithPath: path).lastPathComponent
            }
            return "Editing " + names.joined(separator: ", ")
        default:
            return nil
        }
    }

    /// Codex has no error name for this, so only its text tells. The first one is what the
    /// server answers when nobody is signed in. The others are about a sign-in that has expired.
    private static func isAboutSigningIn(_ problem: String) -> Bool {
        let phrases = ["401 Unauthorized", "sign in again", "log in again", HarnessKind.codex.loginCommand]
        return phrases.contains { problem.contains($0) }
    }

    /// Codex sometimes puts a whole JSON error inside the message text.
    private static func plainMessage(_ message: String) -> String {
        let details = readJSONObject(message)
        let error = details?["error"] as? [String: Any]
        if let innerMessage = error?["message"] as? String {
            return innerMessage
        }
        return message
    }
}

extension ReplyBuilder {
    func readCodexUsage(extraEnvironment: [String: String]) {
        guard let sessionID else {
            return
        }
        let environment = ToolFinder.shared.environment.merging(extraEnvironment) { _, extra in extra }
        contextUsage = ContextUsage.readCodex(sessionID: sessionID, environment: environment)
    }
}

import CrosscodeCore
import Foundation
import Observation

/// An agent that writes or changes one skill in the form. The user checks the result and saves it.
@MainActor
@Observable
final class SkillAssistant {
    /// What the user wants, in their own words.
    var request = ""
    /// What the agent is doing right now. Nil when it is not working.
    private(set) var activity: String?
    private(set) var problem: String?
    /// The text before the agent changed it, so that the user can go back.
    private(set) var textBefore: SkillText?
    /// Goes up with each result.
    private(set) var resultCount = 0
    private var work: Task<Void, Never>?

    var isWorking: Bool { return activity != nil }

    var canStart: Bool {
        return !isWorking && !request.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    /// `write` asks the agent, and `onFinish` gets the new text.
    func start(
        current: SkillText,
        write: @escaping (_ request: String, _ onActivity: @escaping @Sendable (String) -> Void) async throws -> SkillText,
        onFinish: @escaping (SkillText) -> Void
    ) {
        guard canStart else {
            return
        }
        activity = "Thinking"
        problem = nil
        textBefore = nil
        work = Task {
            do {
                let newText = try await write(request) { line in
                    Task { @MainActor in self.showActivity(line) }
                }
                try Task.checkCancellation()
                textBefore = current
                resultCount += 1
                // The next request is about the new text.
                request = ""
                onFinish(newText)
            } catch {
                // The user knows that they stopped it.
                if !Task.isCancelled {
                    problem = error.localizedDescription
                }
            }
            activity = nil
        }
    }

    private func showActivity(_ line: String) {
        // Late lines must not make it look busy again.
        if isWorking {
            activity = line
        }
    }

    func stop() {
        work?.cancel()
    }

    /// Returns the text from before the last change.
    func undo() -> SkillText? {
        let text = textBefore
        textBefore = nil
        resultCount += 1
        return text
    }
}

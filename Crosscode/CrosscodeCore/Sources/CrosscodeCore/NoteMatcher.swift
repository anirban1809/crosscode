import Foundation

/// Everything to show beside one hunk.
public struct HunkNotes: Equatable, Sendable {
    public var explanations: [Explanation] = []
    public var reviewNotes: [ReviewNote] = []

    public init() {}
}

/// Decides which explanation belongs next to which hunk.
public enum NoteMatcher {
    /// Returns the notes for each hunk, stored under the hunk's id.
    /// A hunk with no explanation is one the agent did not account for.
    public static func match(step: Step, files: [FileDiff]) -> [String: HunkNotes] {
        var notes: [String: HunkNotes] = [:]
        for file in files {
            for hunk in file.hunks {
                notes[hunk.id] = HunkNotes()
            }
        }

        for explanation in step.explanations {
            if let hunk = nearestHunk(file: explanation.file, line: explanation.line, files: files) {
                notes[hunk.id]?.explanations.append(explanation)
            }
        }
        for note in step.reviewNotes {
            if let hunk = nearestHunk(file: note.file, line: note.line, files: files) {
                notes[hunk.id]?.reviewNotes.append(note)
            }
        }
        return notes
    }

    public static func hasUnexplainedChange(step: Step, files: [FileDiff]) -> Bool {
        let notes = match(step: step, files: files)
        return notes.values.contains { $0.explanations.isEmpty }
    }

    /// Agents often give a line number that is slightly off, so this picks the
    /// closest hunk in the right file instead of needing an exact match.
    private static func nearestHunk(file: String, line: Int, files: [FileDiff]) -> Hunk? {
        guard let matchingFile = files.first(where: { isSamePath(file, $0.path) }) else {
            return nil
        }
        return matchingFile.hunks.min { first, second in
            first.distance(toLine: line) < second.distance(toLine: line)
        }
    }

    /// Agents may write "./a.go" or a full path instead of "a.go".
    private static func isSamePath(_ agentPath: String, _ diffPath: String) -> Bool {
        return agentPath == diffPath || agentPath.hasSuffix("/" + diffPath)
    }
}

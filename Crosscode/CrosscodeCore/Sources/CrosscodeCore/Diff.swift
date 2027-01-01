import Foundation

public struct FileDiff: Identifiable, Equatable, Sendable {
    public var path: String
    public var hunks: [Hunk]
    public var isBinary: Bool

    public var id: String { return path }

    public var addedCount: Int { return count(of: .added) }
    public var removedCount: Int { return count(of: .removed) }

    private func count(of kind: DiffLine.Kind) -> Int {
        var total = 0
        for hunk in hunks {
            for line in hunk.lines where line.kind == kind {
                total += 1
            }
        }
        return total
    }
}

/// One group of neighbouring changed lines.
public struct Hunk: Identifiable, Equatable, Sendable {
    public var id: String
    public var newStart: Int
    public var newCount: Int
    public var lines: [DiffLine]

    /// How many lines that did not change are between another hunk and this one, which comes after it.
    public func unchangedLineCount(after previous: Hunk) -> Int {
        // When a hunk only removes lines, git gives the number of the line before them.
        let previousEnd = previous.newCount == 0 ? previous.newStart : previous.newStart + previous.newCount - 1
        let firstLine = newCount == 0 ? newStart + 1 : newStart
        return max(firstLine - previousEnd - 1, 0)
    }

    /// How many lines away a line number is. Zero means it is inside this hunk.
    func distance(toLine line: Int) -> Int {
        let lastLine = newStart + max(newCount, 1) - 1
        if line < newStart {
            return newStart - line
        }
        if line > lastLine {
            return line - lastLine
        }
        return 0
    }
}

public struct DiffLine: Identifiable, Equatable, Sendable {
    public enum Kind: Sendable {
        case same
        case added
        case removed
    }

    public var id: Int
    public var kind: Kind
    public var number: Int
    public var text: String
}

/// Reads the text that `git diff` prints.
public enum DiffParser {
    public static func parse(_ text: String) -> [FileDiff] {
        var files: [FileDiff] = []
        var oldNumber = 0
        var newNumber = 0
        var oldLinesLeft = 0
        var newLinesLeft = 0

        for line in text.components(separatedBy: "\n") {
            let isInsideHunk = oldLinesLeft > 0 || newLinesLeft > 0

            if !isInsideHunk {
                if line.hasPrefix("diff --git ") {
                    files.append(FileDiff(path: pathFromHeader(line), hunks: [], isBinary: false))
                } else if line.hasPrefix("Binary files "), !files.isEmpty {
                    files[files.count - 1].isBinary = true
                } else if line.hasPrefix("+++ b/"), !files.isEmpty {
                    files[files.count - 1].path = cleanPath(String(line.dropFirst("+++ b/".count)))
                } else if line.hasPrefix("--- a/"), !files.isEmpty {
                    files[files.count - 1].path = cleanPath(String(line.dropFirst("--- a/".count)))
                } else if line.hasPrefix("@@ "), !files.isEmpty, let ranges = parseRanges(line) {
                    oldNumber = ranges.oldStart
                    newNumber = ranges.newStart
                    oldLinesLeft = ranges.oldCount
                    newLinesLeft = ranges.newCount
                    let fileIndex = files.count - 1
                    let hunkID = "\(files[fileIndex].path)#\(files[fileIndex].hunks.count)"
                    let hunk = Hunk(id: hunkID, newStart: ranges.newStart, newCount: ranges.newCount, lines: [])
                    files[fileIndex].hunks.append(hunk)
                }
                continue
            }

            let fileIndex = files.count - 1
            let hunkIndex = files[fileIndex].hunks.count - 1
            let lineID = files[fileIndex].hunks[hunkIndex].lines.count
            let content = String(line.dropFirst())

            if line.hasPrefix("+") {
                files[fileIndex].hunks[hunkIndex].lines.append(
                    DiffLine(id: lineID, kind: .added, number: newNumber, text: content))
                newNumber += 1
                newLinesLeft -= 1
            } else if line.hasPrefix("-") {
                files[fileIndex].hunks[hunkIndex].lines.append(
                    DiffLine(id: lineID, kind: .removed, number: oldNumber, text: content))
                oldNumber += 1
                oldLinesLeft -= 1
            } else if line.hasPrefix("\\") {
                // "\ No newline at end of file" is a remark from git, not a line of code.
                continue
            } else {
                files[fileIndex].hunks[hunkIndex].lines.append(
                    DiffLine(id: lineID, kind: .same, number: newNumber, text: content))
                oldNumber += 1
                newNumber += 1
                oldLinesLeft -= 1
                newLinesLeft -= 1
            }
        }
        return files
    }

    /// Git adds a tab after a path that contains spaces.
    private static func cleanPath(_ path: String) -> String {
        if path.hasSuffix("\t") {
            return String(path.dropLast())
        }
        return path
    }

    /// Used for files with no "+++" line, such as pictures and empty files.
    /// Example: "diff --git a/logo.png b/logo.png"
    private static func pathFromHeader(_ line: String) -> String {
        guard let range = line.range(of: " b/", options: .backwards) else {
            return line
        }
        return String(line[range.upperBound...])
    }

    /// Example: "@@ -48,3 +48,18 @@ func Track" gives 48, 3, 48 and 18.
    private static func parseRanges(_ line: String) -> (oldStart: Int, oldCount: Int, newStart: Int, newCount: Int)? {
        let parts = line.components(separatedBy: " ")
        guard parts.count >= 3 else {
            return nil
        }
        guard let old = parseRange(parts[1]), let new = parseRange(parts[2]) else {
            return nil
        }
        return (old.start, old.count, new.start, new.count)
    }

    /// Example: "+48,18" gives 48 and 18. "+48" means a single line.
    private static func parseRange(_ text: String) -> (start: Int, count: Int)? {
        let numbers = text.dropFirst().components(separatedBy: ",")
        guard let start = Int(numbers[0]) else {
            return nil
        }
        if numbers.count == 1 {
            return (start, 1)
        }
        guard let count = Int(numbers[1]) else {
            return nil
        }
        return (start, count)
    }
}

import Foundation

/// Reads the text of a skill file. It starts with a block of fields, and the instructions come after it.
/// The text of a field can go on in the lines below its name:
///
///     ---
///     name: release-notes
///     description: >-
///       Writes the release notes.
///       Use it before a release.
///     ---
///     Read the commits since the last release.
enum SkillFile {
    private static let edge = "---"

    /// The number of lines in the block of fields, with both edges. 0 when there is no such block.
    private static func fieldLineCount(in lines: [String]) -> Int {
        guard let firstLine = lines.first, isEdge(firstLine) else {
            return 0
        }
        guard let endIndex = lines.dropFirst().firstIndex(where: { isEdge($0) }) else {
            return 0
        }
        return endIndex + 1
    }

    private static func isEdge(_ line: String) -> Bool {
        return line.trimmingCharacters(in: .whitespaces) == edge
    }

    static func instructions(in text: String) -> String {
        let lines = text.components(separatedBy: .newlines)
        let instructionLines = lines.dropFirst(fieldLineCount(in: lines))
        return instructionLines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// The text after the fields, without the empty line that comes first.
    static func textBelowFields(in text: String) -> String {
        let lines = text.components(separatedBy: "\n")
        let fieldLineCount = fieldLineCount(in: lines)
        if fieldLineCount == 0 {
            return text
        }
        var linesBelow = lines.dropFirst(fieldLineCount)
        if linesBelow.first == "" {
            linesBelow = linesBelow.dropFirst()
        }
        return linesBelow.joined(separator: "\n")
    }

    static func replacingTextBelowFields(in text: String, with newText: String) -> String {
        let lines = text.components(separatedBy: "\n")
        let fieldLines = lines.prefix(fieldLineCount(in: lines))
        if fieldLines.isEmpty {
            return newText
        }
        return (fieldLines + ["", newText]).joined(separator: "\n")
    }

    static func fields(in text: String) -> [String: String] {
        let lines = text.components(separatedBy: .newlines)
        var valueLines: [String: [String]] = [:]
        var currentName: String?
        for line in lines.prefix(fieldLineCount(in: lines)) {
            if isIndented(line) {
                if let currentName {
                    valueLines[currentName]?.append(line.trimmingCharacters(in: .whitespaces))
                }
                continue
            }
            guard let colon = line.firstIndex(of: ":") else {
                continue
            }
            let name = String(line[..<colon])
            currentName = name
            valueLines[name] = [line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)]
        }

        var fields: [String: String] = [:]
        for (name, lines) in valueLines {
            fields[name] = readValue(lines)
        }
        return fields
    }

    private static func isIndented(_ line: String) -> Bool {
        return line.hasPrefix(" ") || line.hasPrefix("\t")
    }

    private static func readValue(_ lines: [String]) -> String {
        // These marks say that the text is in the lines below.
        let marksForLongText = [">", ">-", ">+", "|", "|-", "|+"]
        if marksForLongText.contains(lines[0]) {
            return lines.dropFirst().joined(separator: " ")
        }
        let value = lines.filter { !$0.isEmpty }.joined(separator: " ")
        guard value.count >= 2 else {
            return value
        }
        let textInside = String(value.dropFirst().dropLast())
        if value.hasPrefix("'") && value.hasSuffix("'") {
            return textInside.replacingOccurrences(of: "''", with: "'")
        }
        if value.hasPrefix("\"") && value.hasSuffix("\"") {
            return removeBackslashes(from: textInside)
        }
        return value
    }

    // MARK: Changing a field

    /// Adds the field when the file does not have it yet.
    static func replacingField(_ name: String, in text: String, with value: String) -> String {
        let newLine = name + ": " + writeValue(value)
        var lines = text.components(separatedBy: "\n")
        let fieldLineCount = fieldLineCount(in: lines)
        if fieldLineCount == 0 {
            return [edge, newLine, edge, "", text].joined(separator: "\n")
        }

        let endIndex = fieldLineCount - 1
        guard let firstIndex = lines[..<endIndex].firstIndex(where: { $0.hasPrefix(name + ":") }) else {
            lines.insert(newLine, at: endIndex)
            return lines.joined(separator: "\n")
        }
        // The old text can go on in the lines below.
        var nextIndex = firstIndex + 1
        while nextIndex < endIndex && (isIndented(lines[nextIndex]) || lines[nextIndex].isEmpty) {
            nextIndex += 1
        }
        lines.replaceSubrange(firstIndex..<nextIndex, with: [newLine])
        return lines.joined(separator: "\n")
    }

    /// Puts quotes around the text when it could mean something else without them, such as "true" or "a: b".
    private static func writeValue(_ value: String) -> String {
        let wordsWithMeaning = ["true", "false", "yes", "no", "on", "off", "null", "y", "n"]
        let safeCharacters = CharacterSet.letters.union(.decimalDigits).union(CharacterSet(charactersIn: " -_.,()/"))
        let hasOnlySafeCharacters = value.unicodeScalars.allSatisfy { safeCharacters.contains($0) }
        let startsWithLetter = value.first?.isLetter == true
        let hasSpaceAtEnd = value.hasSuffix(" ")
        let hasMeaning = wordsWithMeaning.contains(value.lowercased())
        if hasOnlySafeCharacters && startsWithLetter && !hasSpaceAtEnd && !hasMeaning {
            return value
        }
        let markedValue = value
            .replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
            .replacingOccurrences(of: "\n", with: "\\n")
        return "\"" + markedValue + "\""
    }

    /// Between double quotes, a backslash gives the next character another meaning: \n is a new line, and \" is a quote.
    private static func removeBackslashes(from text: String) -> String {
        var result = ""
        var isAfterBackslash = false
        for character in text {
            if isAfterBackslash {
                switch character {
                case "n": result.append("\n")
                case "t": result.append("\t")
                default: result.append(character)
                }
                isAfterBackslash = false
            } else if character == "\\" {
                isAfterBackslash = true
            } else {
                result.append(character)
            }
        }
        return result
    }
}

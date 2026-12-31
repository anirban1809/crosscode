import Foundation

/// Says in one line what an edit did, such as "Added loadTasks to main.js".
/// It only looks at the text before and after, so no agent has to be asked.
enum EditSummary {
    private static let maxLineCharacters = 80

    static func describe(fileName: String, oldText: String, newText: String) -> String {
        // These files hold passwords and keys, which should not show up in the conversation.
        let hasSecrets = fileName.hasPrefix(".env")
        if hasSecrets || oldText == newText {
            return "Edited \(fileName)"
        }
        let newLines = splitLines(newText)
        if oldText.isEmpty {
            // Agents don't say if the file was there before, so this can't say "Created".
            return "Wrote \(fileName), " + (newLines.count == 1 ? "1 line" : "\(newLines.count) lines")
        }

        let oldLines = splitLines(oldText)
        let changedLines = ChangedLines(oldLines: oldLines, newLines: newLines)
        if changedLines.added.isEmpty && changedLines.removed.isEmpty {
            return describeSameLines(fileName: fileName, oldLines: oldLines, newLines: newLines)
        }
        let nameChange = describeChangedNames(
            fileName: fileName, oldLines: oldLines, newLines: newLines, changedLines: changedLines)
        if let nameChange {
            return nameChange
        }
        return describeFirstLine(
            fileName: fileName, oldLines: oldLines, newLines: newLines, changedLines: changedLines)
    }

    /// "a", "a and b" or "a and 2 more".
    static func join(_ names: [String]) -> String {
        switch names.count {
        case 0: return ""
        case 1: return names[0]
        case 2: return "\(names[0]) and \(names[1])"
        default: return "\(names[0]) and \(names.count - 1) more"
        }
    }

    private static func splitLines(_ text: String) -> [String] {
        var lines = text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        // The line break at the end of a file does not start another line.
        if lines.count > 1 && lines.last == "" {
            lines.removeLast()
        }
        return lines
    }

    /// For an edit after which every line is still there.
    private static func describeSameLines(fileName: String, oldLines: [String], newLines: [String]) -> String {
        let oldOrder = oldLines.map { trim($0) }.filter { !$0.isEmpty }
        let newOrder = newLines.map { trim($0) }.filter { !$0.isEmpty }
        return oldOrder == newOrder ? "Changed the spacing in \(fileName)" : "Moved lines in \(fileName)"
    }

    /// For an edit that adds or removes whole functions or types. Nil for other edits.
    private static func describeChangedNames(
        fileName: String, oldLines: [String], newLines: [String], changedLines: ChangedLines
    ) -> String? {
        let added = names(on: changedLines.added, of: newLines, missingIn: oldLines, fileName: fileName)
        let removed = names(on: changedLines.removed, of: oldLines, missingIn: newLines, fileName: fileName)
        if added.isEmpty && removed.isEmpty {
            return nil
        }
        if removed.isEmpty {
            return "Added \(join(added)) to \(fileName)"
        }
        if added.isEmpty {
            return "Removed \(join(removed)) from \(fileName)"
        }
        return "Replaced \(join(removed)) with \(join(added)) in \(fileName)"
    }

    /// The functions and types that start on these lines, and that the other text does not have.
    /// Leaves out the ones inside another one: for a new class, its name says enough.
    private static func names(
        on lineIndexes: [Int], of lines: [String], missingIn otherLines: [String], fileName: String
    ) -> [String] {
        let otherNames = Set(otherLines.compactMap { CodeNames.name(declaredOn: $0, fileName: fileName) })
        var foundNames: [String] = []
        var smallestIndentation = Int.max
        for lineIndex in lineIndexes {
            let line = lines[lineIndex]
            guard let name = CodeNames.name(declaredOn: line, fileName: fileName), !otherNames.contains(name) else {
                continue
            }
            let indentation = Indentation.leading(line).count
            if indentation < smallestIndentation {
                smallestIndentation = indentation
                foundNames = []
            }
            if indentation == smallestIndentation && !foundNames.contains(name) {
                foundNames.append(name)
            }
        }
        return foundNames
    }

    /// Shows the first line that is new, or that is gone, and says which function it is in when that is known.
    private static func describeFirstLine(
        fileName: String, oldLines: [String], newLines: [String], changedLines: ChangedLines
    ) -> String {
        let onlyRemoves = changedLines.added.isEmpty
        let lines = onlyRemoves ? oldLines : newLines
        let lineIndexes = onlyRemoves ? changedLines.removed : changedLines.added
        // A line with only a bracket says nothing.
        let firstTellingLine = lineIndexes.first { lineIndex in
            lines[lineIndex].contains { $0.isLetter || $0.isNumber }
        }
        let shownIndex = firstTellingLine ?? lineIndexes[0]
        let shownLine = shorten(trim(lines[shownIndex]), to: maxLineCharacters)

        if let place = CodeNames.name(around: shownIndex, in: lines, fileName: fileName) {
            let action = onlyRemoves ? "Removed from" : "Changed"
            return "\(action) \(place) in \(fileName): \(shownLine)"
        }
        if onlyRemoves {
            return "Removed from \(fileName): \(shownLine)"
        }
        let action = changedLines.removed.isEmpty ? "Added to" : "Changed"
        return "\(action) \(fileName): \(shownLine)"
    }

    fileprivate static func trim(_ line: String) -> String {
        return line.trimmingCharacters(in: .whitespaces)
    }
}

/// Which lines an edit added and removed, as places in the new and in the old lines.
/// Lines that only moved to the left or right don't count, and neither do empty ones.
private struct ChangedLines {
    var added: [Int]
    var removed: [Int]

    init(oldLines: [String], newLines: [String]) {
        let oldTexts = oldLines.map { EditSummary.trim($0) }
        let newTexts = newLines.map { EditSummary.trim($0) }

        // Agents often send the whole file, so first skip what is the same at the start and at the end.
        var start = 0
        while start < oldTexts.count && start < newTexts.count && oldTexts[start] == newTexts[start] {
            start += 1
        }
        var oldEnd = oldTexts.count
        var newEnd = newTexts.count
        while oldEnd > start && newEnd > start && oldTexts[oldEnd - 1] == newTexts[newEnd - 1] {
            oldEnd -= 1
            newEnd -= 1
        }

        added = Self.findLines(of: newTexts, from: start, to: newEnd, missingIn: oldTexts[start..<oldEnd])
        removed = Self.findLines(of: oldTexts, from: start, to: oldEnd, missingIn: newTexts[start..<newEnd])
    }

    private static func findLines(
        of texts: [String], from start: Int, to end: Int, missingIn otherTexts: ArraySlice<String>
    ) -> [Int] {
        // A line can be there several times, so count how many of them the other text has.
        var countsLeft: [String: Int] = [:]
        for text in otherTexts {
            countsLeft[text, default: 0] += 1
        }
        var foundLines: [Int] = []
        for index in start..<end {
            let text = texts[index]
            let countLeft = countsLeft[text] ?? 0
            if countLeft > 0 {
                countsLeft[text] = countLeft - 1
            } else if !text.isEmpty {
                foundLines.append(index)
            }
        }
        return foundLines
    }
}

/// Finds the names of functions and types in code, by the words that such lines start with.
/// It knows the usual forms of many languages, but not every form. A name that it misses only makes a summary plainer.
enum CodeNames {
    /// Words that can stand before the word that says what is declared.
    private static let modifiers: Set<String> = [
        "export", "default", "public", "private", "internal", "fileprivate", "protected", "static", "async",
        "final", "override", "open", "abstract", "sealed", "partial", "mutating", "virtual", "pub", "unsafe",
        "inline", "suspend", "data", "declare", "indirect", "nonisolated"
    ]
    private static let declaringWords: Set<String> = [
        "function", "function*", "func", "fn", "fun", "def", "class", "struct", "enum", "interface", "protocol",
        "extension", "trait", "impl", "type", "record", "namespace", "module", "actor"
    ]
    private static let variableWords: Set<String> = ["const", "let", "var"]
    /// These also stand before a bracket, but don't name a function.
    private static let controlWords: Set<String> = [
        "if", "else", "for", "foreach", "while", "switch", "catch", "return", "await", "new", "throw", "using",
        "lock", "do", "try", "case", "function", "super", "this", "base"
    ]
    /// Languages where a function can start with only its name, such as "render(items) {".
    private static let languagesWithBareFunctions: Set<String> = [
        "js", "jsx", "mjs", "cjs", "ts", "tsx", "java", "cs", "dart", "c", "h", "cpp", "hpp", "cc", "php"
    ]
    /// In these files, a line that starts with "type" or "class" is an ordinary sentence or a setting.
    private static let filesWithoutCode: Set<String> = [
        "", "md", "markdown", "txt", "rst", "json", "yaml", "yml", "toml", "html", "xml", "css", "csv"
    ]

    /// The function or type that starts on this line. Nil when there is none.
    static func name(declaredOn line: String, fileName: String) -> String? {
        let fileExtension = (fileName as NSString).pathExtension.lowercased()
        if filesWithoutCode.contains(fileExtension) {
            return nil
        }
        let trimmedLine = line.trimmingCharacters(in: .whitespaces)
        var words = trimmedLine.split(separator: " ").map { String($0) }
        let wordCount = words.count
        while let word = words.first, modifiers.contains(word) || word.hasPrefix("@") || word.hasPrefix("pub(") {
            words.removeFirst()
        }
        guard words.count > 1, let firstWord = words.first else {
            return nil
        }
        let rest = words.dropFirst().joined(separator: " ")

        if declaringWords.contains(firstWord) {
            return firstName(in: withoutReceiver(rest))
        }
        if variableWords.contains(firstWord) {
            // Such as: const loadTasks = async () => {
            let holdsFunction = rest.contains("=>") || rest.contains("= function") || rest.contains("= async function")
            return holdsFunction ? firstName(in: rest) : nil
        }
        if languagesWithBareFunctions.contains(fileExtension) {
            return nameOfBareFunction(words.joined(separator: " "), hasModifier: words.count < wordCount)
        }
        return nil
    }

    /// The function or type that this line belongs to. Nil when the lines don't show it.
    static func name(around lineIndex: Int, in lines: [String], fileName: String) -> String? {
        if let name = name(declaredOn: lines[lineIndex], fileName: fileName) {
            return name
        }
        // What a line belongs to starts above it, and further to the left.
        var indentation = Indentation.leading(lines[lineIndex]).count
        for line in lines[..<lineIndex].reversed() {
            let lineIndentation = Indentation.leading(line).count
            let isEmpty = lineIndentation == line.count
            if isEmpty || lineIndentation >= indentation {
                continue
            }
            if let name = name(declaredOn: line, fileName: fileName) {
                return name
            }
            indentation = lineIndentation
        }
        return nil
    }

    /// Go puts the type of a method first: "(c *Client) Track(id string)" becomes "Track(id string)".
    private static func withoutReceiver(_ text: String) -> String {
        guard text.hasPrefix("("), let end = text.firstIndex(of: ")") else {
            return text
        }
        return text[text.index(after: end)...].trimmingCharacters(in: .whitespaces)
    }

    private static func firstName(in text: String) -> String? {
        let name = String(text.prefix { isPartOfName($0) })
        return name.isEmpty ? nil : name
    }

    private static func isPartOfName(_ character: Character) -> Bool {
        return character.isLetter || character.isNumber || character == "_" || character == "$"
    }

    /// Such as "render(items) {" or "void Save(string path) {".
    /// C# has the "{" on the next line. A word such as "public" then shows that this is not a call.
    private static func nameOfBareFunction(_ line: String, hasModifier: Bool) -> String? {
        let startsFunction = line.hasSuffix("{") || (hasModifier && line.hasSuffix(")"))
        guard startsFunction, let bracket = line.firstIndex(of: "(") else {
            return nil
        }
        // A call that gets a function, such as "test('x', () => {", still has an open bracket at the end.
        let openCount = line.filter { $0 == "(" }.count
        let closeCount = line.filter { $0 == ")" }.count
        let textBefore = line[..<bracket]
        let hasOnlyNames = textBefore.allSatisfy { isPartOfName($0) || " <>[]*&?,".contains($0) }
        let words = textBefore.split(separator: " ").map { String($0) }
        if openCount != closeCount || !hasOnlyNames || words.contains(where: { controlWords.contains($0) }) {
            return nil
        }
        guard let lastWord = words.last, lastWord.allSatisfy({ isPartOfName($0) }) else {
            return nil
        }
        return lastWord
    }
}

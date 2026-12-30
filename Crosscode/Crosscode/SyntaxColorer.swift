import SwiftUI

/// Colors one line of code. It knows words that are common to many languages,
/// which is enough to make a diff easy to scan.
enum SyntaxColorer {
    private static let keywords: Set<String> = [
        "as", "async", "await", "bool", "break", "case", "catch", "class", "const", "continue", "def", "default",
        "defer", "do", "elif", "else", "enum", "error", "export", "extends", "extension", "False", "false", "final",
        "fn", "for", "from", "func", "function", "go", "guard", "if", "impl", "implements", "import", "in", "int",
        "interface", "is", "let", "map", "match", "mut", "new", "nil", "None", "not", "null", "or", "package",
        "pass", "private", "protocol", "public", "raise", "range", "return", "select", "self", "static", "string",
        "struct", "super", "switch", "this", "throw", "throws", "True", "true", "try", "type", "undefined", "use",
        "var", "void", "while", "with", "yield"
    ]
    private static let quotes: Set<Character> = ["\"", "'", "`"]
    private static let tabAsSpaces = "    "

    /// A few characters that have the same color.
    struct Piece {
        var text: String
        var color: Color
    }

    static func color(_ line: String, fileName: String) -> AttributedString {
        var isInComment = false
        var result = AttributedString()
        for piece in pieces(of: line, fileName: fileName, isInComment: &isInComment) {
            var text = AttributedString(piece.text.replacingOccurrences(of: "\t", with: tabAsSpaces))
            text.foregroundColor = piece.color
            result += text
        }
        return result
    }

    /// `isInComment` says whether the line starts inside a comment that began on an earlier line.
    /// Afterwards it says the same about the next line.
    static func pieces(of line: String, fileName: String, isInComment: inout Bool) -> [Piece] {
        let characters = Array(line)
        let usesHashComments = [".py", ".rb", ".sh", ".yml", ".yaml", ".toml"].contains { fileName.hasSuffix($0) }
        var result: [Piece] = []
        var position = 0

        while position < characters.count {
            let start = position
            let color: Color

            if isInComment || (!usesHashComments && hasPair("/", "*", in: characters, at: position)) {
                position = endOfLongComment(characters, from: position, isInComment: &isInComment)
                color = Theme.soft
            } else if startsComment(characters, at: position, usesHashComments: usesHashComments) {
                position = characters.count
                color = Theme.soft
            } else if quotes.contains(characters[position]) {
                position = min(endOfString(characters, from: position), characters.count)
                color = Theme.string
            } else if isWordCharacter(characters[position]) {
                while position < characters.count && isWordCharacter(characters[position]) {
                    position += 1
                }
                let isCalled = position < characters.count && characters[position] == "("
                color = wordColor(String(characters[start..<position]), isCalled: isCalled)
            } else {
                position += 1
                color = Theme.ink
            }
            result.append(Piece(text: String(characters[start..<position]), color: color))
        }
        return result
    }

    /// Returns the position after the comment, or the end of the line when it goes on.
    private static func endOfLongComment(
        _ characters: [Character], from start: Int, isInComment: inout Bool
    ) -> Int {
        // The star of the opening mark is not part of the closing mark.
        var position = isInComment ? start : start + 2
        while position < characters.count {
            if hasPair("*", "/", in: characters, at: position) {
                isInComment = false
                return position + 2
            }
            position += 1
        }
        isInComment = true
        return characters.count
    }

    private static func hasPair(
        _ first: Character, _ second: Character, in characters: [Character], at position: Int
    ) -> Bool {
        guard position + 1 < characters.count else {
            return false
        }
        return characters[position] == first && characters[position + 1] == second
    }

    private static func wordColor(_ word: String, isCalled: Bool) -> Color {
        if keywords.contains(word) {
            return Theme.keyword
        }
        if isCalled {
            return Theme.function
        }
        return Theme.ink
    }

    private static func isWordCharacter(_ character: Character) -> Bool {
        return character.isLetter || character.isNumber || character == "_"
    }

    private static func startsComment(_ characters: [Character], at position: Int, usesHashComments: Bool) -> Bool {
        if usesHashComments {
            return characters[position] == "#"
        }
        return hasPair("/", "/", in: characters, at: position)
    }

    /// Returns the position just after the closing quote. An apostrophe with no
    /// partner on the line is treated as a single character.
    private static func endOfString(_ characters: [Character], from start: Int) -> Int {
        let quote = characters[start]
        var position = start + 1
        while position < characters.count {
            if characters[position] == "\\" {
                position += 2
                continue
            }
            if characters[position] == quote {
                return position + 1
            }
            position += 1
        }
        return start + 1
    }
}

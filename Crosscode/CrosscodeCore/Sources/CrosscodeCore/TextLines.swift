import Foundation

/// A place in a text, the way language servers count it: lines and characters start at 0.
/// Characters are counted the way NSString counts them, so an emoji counts as two.
public struct TextPosition: Equatable, Sendable {
    public var line: Int
    public var character: Int

    public init(line: Int, character: Int) {
        self.line = line
        self.character = character
    }
}

public struct TextRange: Equatable, Sendable {
    public var start: TextPosition
    /// The first place that is not part of the range.
    public var end: TextPosition

    public init(start: TextPosition, end: TextPosition) {
        self.start = start
        self.end = end
    }
}

/// Knows where each line of a text starts, to go from a place in the whole text to a line and back.
public struct TextLines: Equatable, Sendable {
    /// Where each line starts in the whole text. There is always at least one line.
    private var starts: [Int]
    private var textLength: Int

    public init(_ text: String) {
        let newline = UInt16(UInt8(ascii: "\n"))
        starts = [0]
        textLength = 0
        // Text from a text view is slow to read one character at a time. A copy in Swift's own form is not.
        var fastText = text
        fastText.makeContiguousUTF8()
        for character in fastText.utf16 {
            textLength += 1
            if character == newline {
                starts.append(textLength)
            }
        }
    }

    public var count: Int { return starts.count }

    /// Line numbers start at 1.
    public func start(ofLine lineNumber: Int) -> Int {
        return starts[lineNumber - 1]
    }

    /// Where the line ends, without its line break.
    public func end(ofLine lineNumber: Int) -> Int {
        return lineNumber == starts.count ? textLength : starts[lineNumber] - 1
    }

    /// The line with its line break. The last line has none.
    public func range(ofLine lineNumber: Int) -> NSRange {
        let start = starts[lineNumber - 1]
        let end = lineNumber == starts.count ? textLength : starts[lineNumber]
        return NSRange(location: start, length: end - start)
    }

    /// Finds the last line that starts at or before this place, by halving the list each time.
    public func lineNumber(at place: Int) -> Int {
        var low = 0
        var high = starts.count - 1
        while low < high {
            let middle = (low + high + 1) / 2
            if starts[middle] <= place {
                low = middle
            } else {
                high = middle - 1
            }
        }
        return low + 1
    }

    public func position(at place: Int) -> TextPosition {
        let lineNumber = lineNumber(at: place)
        return TextPosition(line: lineNumber - 1, character: place - starts[lineNumber - 1])
    }

    /// A position after the end of its line, or after the end of the text, moves back to that end.
    /// A language server may answer about a version of the text that was a little longer.
    public func place(of position: TextPosition) -> Int {
        if position.line < 0 {
            return 0
        }
        if position.line >= starts.count {
            return textLength
        }
        let lineNumber = position.line + 1
        let place = start(ofLine: lineNumber) + max(position.character, 0)
        return min(place, end(ofLine: lineNumber))
    }

    public func range(of range: TextRange) -> NSRange {
        let start = place(of: range.start)
        let end = max(place(of: range.end), start)
        return NSRange(location: start, length: end - start)
    }
}

/// The spaces or tabs at the start of lines.
public enum Indentation {
    private static let standard = "    "
    private static let openingBrackets: Set<Character> = ["{", "(", "["]

    /// The spaces or tabs at the start of this line.
    public static func leading(_ line: String) -> String {
        return String(line.prefix { $0 == " " || $0 == "\t" })
    }

    /// One level of indentation, the way this file already does it.
    public static func unit(in lines: [String], path: String) -> String {
        for line in lines {
            if line.hasPrefix("\t") {
                return "\t"
            }
            let spaceCount = leading(line).count
            let isComment = line.dropFirst(spaceCount).hasPrefix("*")
            // One space is most often a detail of the text, such as in a long comment.
            if spaceCount >= 2 && !isComment {
                return String(repeating: " ", count: min(spaceCount, standard.count))
            }
        }
        // Go code and makefiles are always written with tabs.
        let usesTabs = path.hasSuffix(".go") || FileTree.name(of: path) == "Makefile"
        return usesTabs ? "\t" : standard
    }

    /// What the next line starts with when the user presses Return after `textBeforeCursor`.
    public static func afterReturn(textBeforeCursor: String, unit: String) -> String {
        let current = leading(textBeforeCursor)
        guard let lastCharacter = textBeforeCursor.last(where: { $0 != " " }) else {
            return current
        }
        return openingBrackets.contains(lastCharacter) ? current + unit : current
    }

    /// Moves a line one level to the left.
    public static func removingOneLevel(from line: String, unit: String) -> String {
        if line.hasPrefix("\t") {
            return String(line.dropFirst())
        }
        let spaceCount = line.prefix { $0 == " " }.count
        let spacesPerLevel = unit == "\t" ? standard.count : unit.count
        return String(line.dropFirst(min(spaceCount, spacesPerLevel)))
    }
}

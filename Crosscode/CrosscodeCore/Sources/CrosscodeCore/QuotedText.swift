import Foundation

/// Part of the conversation that the user selected. Their next message is about it.
public struct QuotedText: Codable, Equatable, Sendable {
    public var text: String
    /// The title of the session that the text comes from. Nil when it is from the same conversation.
    public var sourceTitle: String?

    public init(_ text: String, sourceTitle: String? = nil) {
        self.text = text
        self.sourceTitle = sourceTitle
    }

    /// What the agent gets in front of the user's message.
    public var explanationForAgent: String {
        var quotedLines: [String] = []
        for line in text.components(separatedBy: "\n") {
            quotedLines.append(line.isEmpty ? ">" : "> " + line)
        }
        var introduction = "The user selected this part of the conversation:"
        if let sourceTitle {
            introduction = "The user selected this part of another conversation, called \"\(sourceTitle)\". "
                + "You can't see the rest of that conversation:"
        }
        return introduction + "\n\n" + quotedLines.joined(separator: "\n")
    }

    /// The start of the text on one line, for places with little room.
    public func excerpt(maxCharacters: Int) -> String {
        let words = text.split(whereSeparator: { $0.isWhitespace })
        let oneLine = words.joined(separator: " ")
        if oneLine.count <= maxCharacters {
            return oneLine
        }
        let start = oneLine.prefix(maxCharacters).trimmingCharacters(in: .whitespaces)
        return start + "\u{2026}"
    }
}

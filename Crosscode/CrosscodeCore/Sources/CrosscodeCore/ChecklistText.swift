import Foundation

/// A message with a checklist in it. Agents without a tool for checklists write them like this:
///
///     ```checklist
///     - [x] Read the code
///     - [>] Change the client
///     - [ ] Run the tests
///     ```
///
/// The word after the marks is what makes it a checklist of the agent. A list with the same
/// boxes in an ordinary answer, such as one that the user asked for, stays part of the text.
public struct ChecklistText: Equatable, Sendable {
    static let blockStart = "```checklist"
    static let blockEnd = "```"
    static let waitingMark = "- [ ] "
    static let inProgressMark = "- [>] "
    static let doneMark = "- [x] "

    /// The message without its checklists. Empty when there is nothing else in it.
    public var otherText: String
    /// The last checklist in the message, because it is the newest. Nil when there is none.
    public var checklist: Checklist?

    /// Also works for a message that is still being written.
    public init(_ message: String) {
        if !message.contains(Self.blockStart) {
            otherText = message
            return
        }
        var otherLines: [String] = []
        var items: [Checklist.Item] = []
        var isInBlock = false
        for line in message.components(separatedBy: "\n") {
            let trimmedLine = line.trimmingCharacters(in: .whitespaces)
            if !isInBlock && trimmedLine == Self.blockStart {
                isInBlock = true
                items = []
            } else if isInBlock && trimmedLine == Self.blockEnd {
                isInBlock = false
            } else if isInBlock {
                if let item = Self.readItem(trimmedLine) {
                    items.append(item)
                }
            } else {
                otherLines.append(line)
            }
        }
        otherText = otherLines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        if !items.isEmpty {
            checklist = Checklist(items: items)
        }
    }

    private static func readItem(_ line: String) -> Checklist.Item? {
        let statuses: [(mark: String, status: Checklist.Item.Status)] = [
            (waitingMark, .waiting), (inProgressMark, .inProgress), (doneMark, .done)
        ]
        for (mark, status) in statuses where line.lowercased().hasPrefix(mark) {
            return Checklist.Item(title: String(line.dropFirst(mark.count)), status: status)
        }
        return nil
    }
}

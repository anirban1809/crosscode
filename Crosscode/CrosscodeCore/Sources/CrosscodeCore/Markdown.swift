import Foundation

/// One part of a message, such as a paragraph, a heading or a table.
public struct MarkdownBlock: Equatable, Sendable {
    public enum Kind: Equatable, Sendable {
        case paragraph
        /// Level 1 is the largest heading, and level 6 the smallest.
        case heading(level: Int)
        case code(language: String)
        case table(MarkdownTable)
        /// A line across the page, written as "---".
        case line
    }

    public var kind: Kind
    /// Still says which characters are bold, a link and so on. Empty for tables and lines.
    public var text: AttributedString
    /// 0 outside lists, 1 in a list, 2 in a list inside a list, and so on.
    public var listDepth = 0
    /// Such as "2." or a dot. Only the first block of a list item has one.
    public var listMarker: String?
    /// The quotes around this block, from the outside in. Blocks in the same quote share a number.
    public var quoteIDs: [Int] = []

    public init(kind: Kind, text: AttributedString) {
        self.kind = kind
        self.text = text
    }
}

public struct MarkdownTable: Equatable, Sendable {
    public enum Alignment: Equatable, Sendable {
        case left
        case center
        case right
    }

    /// One for each column.
    public var alignments: [Alignment]
    /// The first row has the names of the columns. Every row has a cell for each column.
    public var rows: [[AttributedString]]
}

/// Splits a message into blocks. macOS reads the markdown itself.
public enum MarkdownReader {
    /// Starts a new line without starting a new paragraph.
    public static let lineBreak = "\u{2028}"
    private static let dot = "\u{2022}"
    private static let emptyCheckbox = "\u{2610}"
    private static let checkedCheckbox = "\u{2611}"

    public static func blocks(in text: String) -> [MarkdownBlock] {
        let options = AttributedString.MarkdownParsingOptions(
            interpretedSyntax: .full, failurePolicy: .returnPartiallyParsedIfPossible)
        guard let parsedText = try? AttributedString(markdown: text, options: options) else {
            // Text that can't be read as markdown is still worth showing.
            return [MarkdownBlock(kind: .paragraph, text: AttributedString(text))]
        }

        var blocks: [MarkdownBlock] = []
        var lastTableID: Int?
        var startedListItems: Set<Int> = []

        for (intent, range) in parsedText.runs[\.presentationIntent] {
            let content = AttributedString(parsedText[range])
            // These say where the text is, from the inside out: a paragraph, in a list item, in a list.
            let containers = intent?.components ?? []

            if let tableID = tableID(in: containers) {
                if tableID != lastTableID {
                    var block = MarkdownBlock(kind: .table(emptyTable(in: containers)), text: AttributedString())
                    addPlace(containers, to: &block, startedListItems: &startedListItems)
                    blocks.append(block)
                    lastTableID = tableID
                }
                if let last = blocks.indices.last, case .table(var table) = blocks[last].kind {
                    addCell(withLineBreaks(content), at: containers, to: &table)
                    blocks[last].kind = .table(table)
                }
                continue
            }

            var block = makeBlock(content, in: containers)
            addPlace(containers, to: &block, startedListItems: &startedListItems)
            readCheckbox(of: &block)
            blocks.append(block)
        }
        return blocks
    }

    private static func makeBlock(
        _ content: AttributedString, in containers: [PresentationIntent.IntentType]
    ) -> MarkdownBlock {
        switch containers.first?.kind {
        case .header(let level):
            return MarkdownBlock(kind: .heading(level: level), text: withLineBreaks(content))
        case .codeBlock(let language):
            var code = content
            if code.characters.last == "\n" {
                code.characters.removeLast()
            }
            return MarkdownBlock(kind: .code(language: language ?? ""), text: code)
        case .thematicBreak:
            return MarkdownBlock(kind: .line, text: AttributedString())
        default:
            return MarkdownBlock(kind: .paragraph, text: withLineBreaks(content))
        }
    }

    // MARK: Lists and quotes

    /// Notes which lists and quotes the block is in.
    private static func addPlace(
        _ containers: [PresentationIntent.IntentType], to block: inout MarkdownBlock, startedListItems: inout Set<Int>
    ) {
        for (index, container) in containers.enumerated() {
            switch container.kind {
            case .blockQuote:
                block.quoteIDs.insert(container.identity, at: 0)
            case .listItem(let number):
                block.listDepth += 1
                let isInnermostItem = block.listDepth == 1
                let isNewItem = startedListItems.insert(container.identity).inserted
                if isInnermostItem && isNewItem {
                    // The list itself comes right after its item.
                    let isNumbered = index + 1 < containers.count && containers[index + 1].kind == .orderedList
                    block.listMarker = isNumbered ? "\(number)." : dot
                }
            default:
                continue
            }
        }
    }

    /// Shows "[ ] Write tests" as a list item with a checkbox.
    private static func readCheckbox(of block: inout MarkdownBlock) {
        guard block.listMarker == dot, block.kind == .paragraph else {
            return
        }
        let checkboxes = ["[ ] ": emptyCheckbox, "[x] ": checkedCheckbox, "[X] ": checkedCheckbox]
        let start = String(block.text.characters.prefix(4))
        if let checkbox = checkboxes[start] {
            block.listMarker = checkbox
            block.text.characters.removeFirst(start.count)
        }
    }

    // MARK: Tables

    private static func tableID(in containers: [PresentationIntent.IntentType]) -> Int? {
        for container in containers {
            if case .table = container.kind {
                return container.identity
            }
        }
        return nil
    }

    private static func emptyTable(in containers: [PresentationIntent.IntentType]) -> MarkdownTable {
        var alignments: [MarkdownTable.Alignment] = []
        for container in containers {
            guard case .table(let columns) = container.kind else {
                continue
            }
            for column in columns {
                switch column.alignment {
                case .center: alignments.append(.center)
                case .right: alignments.append(.right)
                default: alignments.append(.left)
                }
            }
        }
        return MarkdownTable(alignments: alignments, rows: [])
    }

    /// Empty cells are never reported, so the rows are filled with empty cells first.
    private static func addCell(
        _ content: AttributedString, at containers: [PresentationIntent.IntentType], to table: inout MarkdownTable
    ) {
        var rowIndex = 0
        var columnIndex = 0
        for container in containers {
            switch container.kind {
            case .tableRow(let index): rowIndex = index
            case .tableCell(let index): columnIndex = index
            default: continue
            }
        }
        let emptyRow = Array(repeating: AttributedString(), count: table.alignments.count)
        while table.rows.count <= rowIndex {
            table.rows.append(emptyRow)
        }
        if columnIndex < emptyRow.count {
            table.rows[rowIndex][columnIndex] += content
        }
    }

    // MARK: Line breaks

    /// Agents and users mean something by a new line, so it stays one. By the rules of
    /// markdown it would turn into a space.
    private static func withLineBreaks(_ content: AttributedString) -> AttributedString {
        var result = AttributedString()
        for run in content.runs {
            let piece = AttributedString(content[run.range])
            let intent = run.inlinePresentationIntent ?? []
            let isLineBreak = intent.contains(.softBreak) || intent.contains(.lineBreak)
            // The only way to write a new line inside a table is with this HTML tag.
            let tag = String(piece.characters).lowercased().filter { $0 != " " && $0 != "/" }
            let isLineBreakTag = intent.contains(.inlineHTML) && tag == "<br>"
            result += isLineBreak || isLineBreakTag ? AttributedString(lineBreak) : piece
        }
        return result
    }
}

import AppKit
import CrosscodeCore
import SwiftUI

extension NSAttributedString.Key {
    /// Marks `code` inside a line, which gets a rounded background.
    static let inlineCode = NSAttributedString.Key("CrosscodeInlineCode")
    /// What to copy instead of the characters on screen, such as "- " for the dot of a list.
    static let copiedText = NSAttributedString.Key("CrosscodeCopiedText")
    /// The file that a click on the text opens.
    static let fileLink = NSAttributedString.Key("CrosscodeFileLink")
}

/// Turns a message into one long text with fonts, colors and spacing.
/// Because it is one text, the user can select across paragraphs, lists, tables and code.
struct MarkdownFormatter {
    private let textSize: Double
    /// The files that the message can link to. Nil when it should not link to any.
    private let fileNames: FileNames?
    private let result = NSMutableAttributedString()
    /// The frames of the quotes that were made so far. Blocks in the same quote share one frame.
    private var quoteFrames: [Int: NSTextBlock] = [:]
    /// How far the text starts from the left, outside lists and then for each level of the current list.
    private var textIndents: [CGFloat] = [0]

    private let lineSpacing: CGFloat = 5
    private let codeLineSpacing: CGFloat = 4
    private let dotWidth: CGFloat = 22
    /// Leaves room for numbers with two digits.
    private let numberWidth: CGFloat = 30
    private let spaceAfterMarker: CGFloat = 8

    static func format(_ text: String, textSize: Double, fileNames: FileNames? = nil) -> NSAttributedString {
        var formatter = MarkdownFormatter(textSize: textSize, fileNames: fileNames)
        formatter.add(MarkdownReader.blocks(in: text))
        return formatter.result
    }

    private init(textSize: Double, fileNames: FileNames?) {
        self.textSize = textSize
        self.fileNames = fileNames
    }

    private mutating func add(_ blocks: [MarkdownBlock]) {
        for (index, block) in blocks.enumerated() {
            let previous = index > 0 ? blocks[index - 1] : nil
            if let previous {
                endParagraph(copiedAs: isSameList(previous, block) ? "\n" : "\n\n")
            }
            let place = makePlace(for: block, after: previous)
            switch block.kind {
            case .paragraph:
                addParagraph(block, font: .systemFont(ofSize: textSize), at: place)
            case .heading(let level):
                addParagraph(block, font: headingFont(level), at: place)
            case .code(let language):
                addCode(String(block.text.characters), language: language, at: place)
            case .table(let table):
                addTable(table, at: place)
            case .line:
                addLine(at: place)
            }
        }
    }

    // MARK: Where a block goes

    private struct Place {
        /// The frames of the quotes around the block.
        var frames: [NSTextBlock] = []
        /// The space above the block. It is zero when a new quote already has that space.
        var spaceAbove: CGFloat = 0
        /// How far the block starts from the left.
        var indent: CGFloat = 0
    }

    private mutating func makePlace(for block: MarkdownBlock, after previous: MarkdownBlock?) -> Place {
        var place = Place()
        place.spaceAbove = spaceAbove(block, after: previous)
        place.indent = textIndents[min(block.listDepth, textIndents.count - 1)]
        for quoteID in block.quoteIDs {
            if let frame = quoteFrames[quoteID] {
                place.frames.append(frame)
                continue
            }
            let frame = QuoteFrame()
            frame.setWidth(place.spaceAbove, type: .absoluteValueType, for: .margin, edge: .minY)
            quoteFrames[quoteID] = frame
            place.frames.append(frame)
            place.spaceAbove = 0
        }
        return place
    }

    /// The lines of a list stay close together. Everything else gets more room.
    private func spaceAbove(_ block: MarkdownBlock, after previous: MarkdownBlock?) -> CGFloat {
        guard let previous else {
            return 0
        }
        if case .heading = block.kind {
            return 24
        }
        return isSameList(previous, block) ? 9 : 16
    }

    private func isSameList(_ first: MarkdownBlock, _ second: MarkdownBlock) -> Bool {
        return first.listDepth > 0 && second.listDepth > 0
    }

    private func makeStyle(at place: Place) -> NSMutableParagraphStyle {
        let style = NSMutableParagraphStyle()
        style.lineSpacing = lineSpacing
        style.paragraphSpacingBefore = place.spaceAbove
        style.firstLineHeadIndent = place.indent
        style.headIndent = place.indent
        style.textBlocks = place.frames
        return style
    }

    // MARK: Paragraphs

    private mutating func addParagraph(_ block: MarkdownBlock, font: NSFont, at place: Place) {
        let style = makeStyle(at: place)
        let paragraph = NSMutableAttributedString()
        if let marker = block.listMarker {
            paragraph.append(makeMarker(marker, depth: block.listDepth, font: font, style: style))
        }
        paragraph.append(makeText(block.text, font: font))
        paragraph.addAttribute(.paragraphStyle, value: style, range: wholeRange(of: paragraph))
        result.append(paragraph)
    }

    /// Puts the marker of a list item in front of its text. Markers line up on their right side.
    private mutating func makeMarker(
        _ marker: String, depth: Int, font: NSFont, style: NSMutableParagraphStyle
    ) -> NSAttributedString {
        let isNumber = marker.hasSuffix(".")
        let markerWidth = (marker as NSString).size(withAttributes: [.font: font]).width
        let standardWidth = isNumber ? numberWidth : dotWidth
        let width = max(standardWidth, markerWidth.rounded(.up) + spaceAfterMarker)

        // A list inside a list starts where the text of the outer one starts.
        textIndents = Array(textIndents.prefix(depth))
        let listStart = textIndents[textIndents.count - 1]
        textIndents.append(listStart + width)
        style.firstLineHeadIndent = listStart
        style.headIndent = listStart + width
        style.tabStops = [
            NSTextTab(textAlignment: .right, location: listStart + width - spaceAfterMarker),
            NSTextTab(textAlignment: .left, location: listStart + width)
        ]

        // Copied text uses the characters that people type.
        let typedMarkers = ["\u{2022}": "-", "\u{2610}": "- [ ]", "\u{2611}": "- [x]"]
        let typedMarker = typedMarkers[marker] ?? marker
        let indentation = String(repeating: "  ", count: depth - 1)
        return NSAttributedString(string: "\t\(marker)\t", attributes: [
            .font: font,
            .foregroundColor: NSColor(Theme.soft),
            .copiedText: indentation + typedMarker + " "
        ])
    }

    private func headingFont(_ level: Int) -> NSFont {
        let extraSize: Double
        switch level {
        case 1: extraSize = 6
        case 2: extraSize = 3.5
        case 3: extraSize = 1.5
        default: extraSize = 0
        }
        return .systemFont(ofSize: textSize + extraSize, weight: .semibold)
    }

    /// Bold, italics, links and `code` inside a line.
    private func makeText(_ text: AttributedString, font: NSFont) -> NSAttributedString {
        let formatted = NSMutableAttributedString()
        for run in text.runs {
            let intent = run.inlinePresentationIntent ?? []
            var attributes: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: NSColor(Theme.ink)]
            if intent.contains(.code) {
                attributes[.font] = Theme.codeFont(font.pointSize - 1.5)
                attributes[.inlineCode] = true
                // Room for the background, which is a bit wider than the code.
                addSpaceAfterLastCharacter(of: formatted)
            } else {
                attributes[.font] = styledFont(font, intent: intent)
            }
            if intent.contains(.strikethrough) {
                attributes[.strikethroughStyle] = NSUnderlineStyle.single.rawValue
            }
            let piece = NSMutableAttributedString(
                string: String(text[run.range].characters), attributes: attributes)
            if let address = run.link {
                addLink(to: address, on: piece)
            } else {
                addFileLinks(to: piece, isCode: intent.contains(.code))
            }
            formatted.append(piece)
            if intent.contains(.code) {
                addSpaceAfterLastCharacter(of: formatted)
            }
        }
        return formatted
    }

    /// For links that the agent made itself. They can go to a website or to a file.
    private func addLink(to address: URL, on text: NSMutableAttributedString) {
        if let fileLink = fileNames?.link(for: address) {
            add(fileLink, to: text, in: wholeRange(of: text))
        } else {
            // Only links that leave the app are underlined. Names of files look the same everywhere in a chat.
            text.addAttributes(
                [.link: address, .underlineStyle: NSUnderlineStyle.single.rawValue], range: wholeRange(of: text))
        }
    }

    /// Turns the names of files into links.
    private func addFileLinks(to text: NSMutableAttributedString, isCode: Bool) {
        guard let fileNames else {
            return
        }
        let string = text.string
        // Code is often just the name of a file, which may have spaces in it.
        if isCode, let fileLink = fileNames.link(for: string) {
            add(fileLink, to: text, in: wholeRange(of: text))
            return
        }
        for match in fileNames.links(in: string) {
            add(match.link, to: text, in: NSRange(match.range, in: string))
        }
    }

    private func add(_ fileLink: FileLink, to text: NSMutableAttributedString, in range: NSRange) {
        let paths = fileLink.paths.joined(separator: "\n")
        // The link attribute gives the text its color, and the pointer its hand.
        text.addAttributes([.fileLink: fileLink, .link: paths, .toolTip: paths], range: range)
    }

    private func addSpaceAfterLastCharacter(of text: NSMutableAttributedString) {
        if text.length > 0 {
            let lastCharacter = NSRange(location: text.length - 1, length: 1)
            text.addAttribute(.kern, value: MarkdownLayoutManager.spaceBesideCode, range: lastCharacter)
        }
    }

    private func styledFont(_ font: NSFont, intent: InlinePresentationIntent) -> NSFont {
        var styledFont = font
        if intent.contains(.stronglyEmphasized) {
            styledFont = .systemFont(ofSize: font.pointSize, weight: .semibold)
        }
        if intent.contains(.emphasized) {
            styledFont = NSFontManager.shared.convert(styledFont, toHaveTrait: .italicFontMask)
        }
        return styledFont
    }

    // MARK: Code

    private func addCode(_ code: String, language: String, at place: Place) {
        let frame = CodeFrame()
        frame.setWidth(place.spaceAbove, type: .absoluteValueType, for: .margin, edge: .minY)
        frame.setWidth(place.indent, type: .absoluteValueType, for: .margin, edge: .minX)

        let style = NSMutableParagraphStyle()
        style.lineSpacing = codeLineSpacing
        style.textBlocks = place.frames + [frame]

        let formatted = NSMutableAttributedString()
        let fileName = "." + fileEnding(for: language)
        var isInComment = false
        for (index, line) in code.components(separatedBy: "\n").enumerated() {
            if index > 0 {
                formatted.append(NSAttributedString(string: "\n"))
            }
            if language.isEmpty {
                formatted.append(colored(line, Theme.ink))
                continue
            }
            for piece in SyntaxColorer.pieces(of: line, fileName: fileName, isInComment: &isInComment) {
                formatted.append(colored(piece.text, piece.color))
            }
        }
        formatted.addAttributes(
            [.font: Theme.codeFont(textSize - 2), .paragraphStyle: style], range: wholeRange(of: formatted))
        result.append(formatted)
    }

    private func colored(_ text: String, _ color: Color) -> NSAttributedString {
        return NSAttributedString(string: text, attributes: [.foregroundColor: NSColor(color)])
    }

    /// Agents write the full name of some languages, but the colors depend on how a file name ends.
    private func fileEnding(for language: String) -> String {
        switch language.lowercased() {
        case "python": return "py"
        case "ruby": return "rb"
        case "bash", "shell", "zsh", "console": return "sh"
        default: return language.lowercased()
        }
    }

    // MARK: Tables

    private func addTable(_ table: MarkdownTable, at place: Place) {
        let textTable = FittedTable(columnCount: table.alignments.count, indent: place.indent)
        for (rowIndex, row) in table.rows.enumerated() {
            for (columnIndex, cell) in row.enumerated() {
                let isFirstCell = rowIndex == 0 && columnIndex == 0
                if !isFirstCell {
                    endParagraph(copiedAs: columnIndex == 0 ? "\n" : "\t")
                }
                let frame = makeCellFrame(textTable, row: rowIndex, column: columnIndex)
                if rowIndex == 0 {
                    frame.setWidth(place.spaceAbove, type: .absoluteValueType, for: .margin, edge: .minY)
                }
                let style = NSMutableParagraphStyle()
                style.lineSpacing = lineSpacing
                style.alignment = textAlignment(table.alignments[columnIndex])
                style.textBlocks = place.frames + [frame]

                let content = makeCell(cell, isHeader: rowIndex == 0)
                textTable.makeRoom(for: content, inColumn: columnIndex)
                content.addAttribute(.paragraphStyle, value: style, range: wholeRange(of: content))
                result.append(content)
            }
        }
    }

    private func makeCellFrame(_ table: NSTextTable, row: Int, column: Int) -> NSTextTableBlock {
        let frame = NSTextTableBlock(table: table, startingRow: row, rowSpan: 1, startingColumn: column, columnSpan: 1)
        frame.setWidth(8, type: .absoluteValueType, for: .padding, edge: .minY)
        // The space between lines also comes after the last line, so less is needed here.
        frame.setWidth(8 - lineSpacing, type: .absoluteValueType, for: .padding, edge: .maxY)
        frame.setWidth(FittedTable.spaceBeforeText, type: .absoluteValueType, for: .padding, edge: .minX)
        frame.setWidth(FittedTable.spaceAfterText, type: .absoluteValueType, for: .padding, edge: .maxX)
        frame.setWidth(1, type: .absoluteValueType, for: .border, edge: .maxY)
        frame.setBorderColor(NSColor(row == 0 ? Theme.border : Theme.line), for: .maxY)
        return frame
    }

    private func makeCell(_ cell: AttributedString, isHeader: Bool) -> NSMutableAttributedString {
        let font = NSFont.systemFont(ofSize: textSize - 0.5, weight: isHeader ? .semibold : .regular)
        let content = NSMutableAttributedString(attributedString: makeText(cell, font: font))
        if content.length == 0 {
            content.append(makeInvisibleCharacter(font: font, copiedAs: ""))
        }
        return content
    }

    private func textAlignment(_ alignment: MarkdownTable.Alignment) -> NSTextAlignment {
        switch alignment {
        case .left: return .left
        case .center: return .center
        case .right: return .right
        }
    }

    // MARK: Lines and spaces

    private func addLine(at place: Place) {
        let frame = NSTextBlock()
        frame.setWidth(place.spaceAbove, type: .absoluteValueType, for: .margin, edge: .minY)
        frame.setWidth(1, type: .absoluteValueType, for: .border, edge: .maxY)
        frame.setBorderColor(NSColor(Theme.line))
        frame.setContentWidth(100, type: .percentageValueType)
        let style = NSMutableParagraphStyle()
        style.textBlocks = place.frames + [frame]

        let line = NSMutableAttributedString(
            attributedString: makeInvisibleCharacter(font: .systemFont(ofSize: 1), copiedAs: "---"))
        line.addAttribute(.paragraphStyle, value: style, range: wholeRange(of: line))
        result.append(line)
    }

    /// Empty cells and lines need at least one character to appear at all.
    private func makeInvisibleCharacter(font: NSFont, copiedAs copiedText: String) -> NSAttributedString {
        return NSAttributedString(string: "\u{200B}", attributes: [.font: font, .copiedText: copiedText])
    }

    /// The character that ends a paragraph belongs to it, so it needs the same style.
    private func endParagraph(copiedAs copiedText: String) {
        guard result.length > 0 else {
            return
        }
        var attributes = result.attributes(at: result.length - 1, effectiveRange: nil)
        attributes[.copiedText] = copiedText
        attributes[.inlineCode] = nil
        attributes[.link] = nil
        attributes[.underlineStyle] = nil
        attributes[.fileLink] = nil
        attributes[.toolTip] = nil
        result.append(NSAttributedString(string: "\n", attributes: attributes))
    }

    private func wholeRange(of text: NSAttributedString) -> NSRange {
        return NSRange(location: 0, length: text.length)
    }
}

/// A table that gives each column the width that its text needs.
/// The tables of macOS make all columns equally wide, even when that breaks the text of one of them.
private final class FittedTable: NSTextTable {
    static let spaceBeforeText: CGFloat = 4
    static let spaceAfterText: CGFloat = 20

    /// Longer words, such as web addresses, may be broken.
    private let longestUnbrokenWord: CGFloat = 160
    private let indent: CGFloat
    /// What each column needs to show its text without starting new lines.
    private var fullWidths: [CGFloat]
    /// What each column needs to show its longest word.
    private var smallestWidths: [CGFloat]

    init(columnCount: Int, indent: CGFloat) {
        self.indent = indent
        fullWidths = Array(repeating: 0, count: columnCount)
        smallestWidths = Array(repeating: 0, count: columnCount)
        super.init()
        numberOfColumns = columnCount
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("This table is only made in code.")
    }

    func makeRoom(for text: NSAttributedString, inColumn column: Int) {
        let spaceAround = Self.spaceBeforeText + Self.spaceAfterText
        // One extra point, because rounding could otherwise push the last word to a new line.
        let fullWidth = text.size().width.rounded(.up) + 1 + spaceAround
        fullWidths[column] = max(fullWidths[column], fullWidth)

        var longestWord: CGFloat = 0
        var wordStart = 0
        for word in text.string.components(separatedBy: .whitespacesAndNewlines) {
            let wordRange = NSRange(location: wordStart, length: word.utf16.count)
            longestWord = max(longestWord, text.attributedSubstring(from: wordRange).size().width)
            // Goes to the next word, past the space.
            wordStart = NSMaxRange(wordRange) + 1
        }
        let smallestWidth = min(longestWord, longestUnbrokenWord).rounded(.up) + 1 + spaceAround
        smallestWidths[column] = max(smallestWidths[column], min(smallestWidth, fullWidth))
    }

    /// When the table is too wide, each column gives up a part of what it has above its smallest width.
    private func columnWidths(in availableWidth: CGFloat) -> [CGFloat] {
        let fullWidth = fullWidths.reduce(0, +)
        let smallestWidth = smallestWidths.reduce(0, +)
        if fullWidth <= availableWidth {
            return fullWidths
        }
        if smallestWidth >= availableWidth {
            return smallestWidths.map { $0 * availableWidth / smallestWidth }
        }
        let share = (availableWidth - smallestWidth) / (fullWidth - smallestWidth)
        var widths: [CGFloat] = []
        for column in fullWidths.indices {
            let extraWidth = fullWidths[column] - smallestWidths[column]
            widths.append(smallestWidths[column] + extraWidth * share)
        }
        return widths
    }

    override func rect(
        for block: NSTextTableBlock, layoutAt startingPoint: NSPoint, in rect: NSRect,
        textContainer: NSTextContainer, characterRange: NSRange
    ) -> NSRect {
        var textArea = super.rect(
            for: block, layoutAt: startingPoint, in: rect, textContainer: textContainer, characterRange: characterRange)
        let widths = columnWidths(in: rect.width - indent)
        let columnStart = widths.prefix(block.startingColumn).reduce(0, +)
        textArea.origin.x = rect.minX + indent + columnStart + Self.spaceBeforeText
        textArea.size.width = max(widths[block.startingColumn] - Self.spaceBeforeText - Self.spaceAfterText, 1)
        return textArea
    }
}

private extension NSTextBlock {
    /// The frame that macOS asks to fill, without the space around it.
    func withoutMargins(_ frame: NSRect) -> NSRect {
        let left = width(for: .margin, edge: .minX)
        let top = width(for: .margin, edge: .minY)
        return NSRect(x: frame.minX + left, y: frame.minY + top, width: frame.width - left, height: frame.height - top)
    }
}

/// The rounded box behind a block of code.
private final class CodeFrame: NSTextBlock {
    override init() {
        super.init()
        setWidth(12, type: .absoluteValueType, for: .padding)
        setWidth(Layout.cardMargin, type: .absoluteValueType, for: .padding, edge: .minX)
        setWidth(Layout.cardMargin, type: .absoluteValueType, for: .padding, edge: .maxX)
        setContentWidth(100, type: .percentageValueType)
    }

    required init?(coder: NSCoder) {
        super.init(coder: coder)
    }

    override func drawBackground(
        withFrame frame: NSRect, in view: NSView, characterRange: NSRange, layoutManager: NSLayoutManager
    ) {
        // A border is drawn half inside and half outside its path.
        let path = NSBezierPath(
            roundedRect: withoutMargins(frame).insetBy(dx: 0.5, dy: 0.5),
            xRadius: Layout.cardCorner, yRadius: Layout.cardCorner)
        NSColor(Theme.codeBlock).setFill()
        path.fill()
        NSColor(Theme.line).setStroke()
        path.stroke()
    }
}

/// The bar on the left of a quote.
private final class QuoteFrame: NSTextBlock {
    private let barWidth: CGFloat = 3

    override init() {
        super.init()
        setWidth(16, type: .absoluteValueType, for: .padding, edge: .minX)
        setContentWidth(100, type: .percentageValueType)
    }

    required init?(coder: NSCoder) {
        super.init(coder: coder)
    }

    override func drawBackground(
        withFrame frame: NSRect, in view: NSView, characterRange: NSRange, layoutManager: NSLayoutManager
    ) {
        let quoteArea = withoutMargins(frame)
        let bar = NSRect(x: quoteArea.minX, y: quoteArea.minY, width: barWidth, height: quoteArea.height)
        NSColor(Theme.border).setFill()
        NSBezierPath(roundedRect: bar, xRadius: barWidth / 2, yRadius: barWidth / 2).fill()
    }
}

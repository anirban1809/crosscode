import AppKit
import CrosscodeCore

/// The four versions of the terminal's font, and the size of one letter.
struct TerminalFonts {
    let regular: NSFont
    let bold: NSFont
    let italic: NSFont
    let boldItalic: NSFont
    let cellSize: NSSize
    /// How far the bottom of the letters is from the top of the row.
    let baseline: CGFloat

    /// Sizes are rounded to this, so that every row starts at a whole pixel on a sharp screen.
    static let unitsPerPoint: CGFloat = 2

    init(size: CGFloat) {
        regular = Theme.codeFont(size)
        bold = TerminalFonts.version(of: regular, traits: .bold)
        italic = TerminalFonts.version(of: regular, traits: .italic)
        boldItalic = TerminalFonts.version(of: regular, traits: [.bold, .italic])

        // All letters are equally wide in a code font.
        let letterWidth = ("M" as NSString).size(withAttributes: [.font: regular]).width
        let lineHeight = regular.ascender - regular.descender + regular.leading
        cellSize = NSSize(width: TerminalFonts.rounded(letterWidth), height: TerminalFonts.rounded(lineHeight))
        baseline = TerminalFonts.rounded(regular.ascender + regular.leading / 2)
    }

    func font(for style: TerminalTextStyle) -> NSFont {
        if style.isBold {
            return style.isItalic ? boldItalic : bold
        }
        return style.isItalic ? italic : regular
    }

    private static func rounded(_ length: CGFloat) -> CGFloat {
        return (length * unitsPerPoint).rounded() / unitsPerPoint
    }

    private static func version(of font: NSFont, traits: NSFontDescriptor.SymbolicTraits) -> NSFont {
        let descriptor = font.fontDescriptor.withSymbolicTraits(traits)
        return NSFont(descriptor: descriptor, size: font.pointSize) ?? font
    }
}

/// Draws the terminal's screen in a view that counts from the top left.
struct TerminalDrawing {
    var screen: TerminalScreen
    var fonts: TerminalFonts
    /// Where the first letter goes.
    var origin: NSPoint
    var background: NSColor
    var cursorColor: NSColor
    var selectionColor: NSColor
    var hasKeyboard: Bool

    private static let faintOpacity = 0.55
    private static let lineThickness: CGFloat = 1
    private static let barWidth: CGFloat = 2

    func draw(in context: CGContext) {
        // Text is drawn upside down in a view that counts from the top, unless it is flipped back.
        context.textMatrix = CGAffineTransform(scaleX: 1, y: -1)
        for (rowNumber, row) in screen.rows.enumerated() {
            drawBackgrounds(of: row, rowNumber: rowNumber, in: context)
        }
        for (rowNumber, row) in screen.rows.enumerated() {
            drawText(of: row, rowNumber: rowNumber, in: context)
        }
        if let cursor = screen.cursor {
            draw(cursor, in: context)
        }
    }

    func place(column: Int, row: Int, columnCount: Int = 1) -> NSRect {
        return NSRect(
            x: origin.x + CGFloat(column) * fonts.cellSize.width,
            y: origin.y + CGFloat(row) * fonts.cellSize.height,
            width: CGFloat(columnCount) * fonts.cellSize.width,
            height: fonts.cellSize.height
        )
    }

    private func drawBackgrounds(of row: TerminalRow, rowNumber: Int, in context: CGContext) {
        for cell in row.cells {
            if let color = cell.style.background {
                context.setFillColor(TerminalTheme.color(color).cgColor)
                context.fill(place(column: cell.column, row: rowNumber, columnCount: cell.columnCount))
            }
        }
        if let columns = row.selectedColumns {
            context.setFillColor(selectionColor.cgColor)
            context.fill(place(column: columns.lowerBound, row: rowNumber, columnCount: columns.count))
        }
    }

    /// Neighbors with the same style are drawn together, which is much faster than one by one.
    private func drawText(of row: TerminalRow, rowNumber: Int, in context: CGContext) {
        var start = 0
        while start < row.cells.count {
            let style = row.cells[start].style
            var end = start + 1
            while end < row.cells.count && row.cells[end].style == style {
                end += 1
            }
            drawCells(row.cells[start..<end], style: style, rowNumber: rowNumber, in: context)
            start = end
        }
    }

    private func drawCells(_ cells: ArraySlice<TerminalCell>, style: TerminalTextStyle, rowNumber: Int, in context: CGContext) {
        var color = TerminalTheme.color(style.color)
        if style.isFaint {
            color = color.withAlphaComponent(TerminalDrawing.faintOpacity)
        }
        context.setFillColor(color.cgColor)

        let font = fonts.font(for: style)
        var glyphs: [CGGlyph] = []
        var positions: [CGPoint] = []
        for cell in cells where !cell.text.isEmpty {
            let cellPlace = place(column: cell.column, row: rowNumber, columnCount: cell.columnCount)
            if BlockShapes.draw(cell.text, in: cellPlace, context: context) {
                continue
            }
            let position = CGPoint(x: cellPlace.minX, y: cellPlace.minY + fonts.baseline)
            if let glyph = TerminalDrawing.glyph(for: cell.text, in: font) {
                glyphs.append(glyph)
                positions.append(position)
            } else {
                // The font does not have this character, such as an emoji. macOS finds another one.
                drawWithOtherFont(cell.text, font: font, color: color, at: position, in: context)
            }
        }
        if !glyphs.isEmpty {
            // Positions are read through the text's own coordinates, which are upside down.
            let flipped = positions.map { CGPoint(x: $0.x, y: -$0.y) }
            context.textPosition = .zero
            CTFontDrawGlyphs(font, glyphs, flipped, glyphs.count, context)
        }
        drawLines(on: cells, style: style, rowNumber: rowNumber, in: context)
    }

    /// Returns nothing when the font can't draw this text with one shape.
    private static func glyph(for text: String, in font: NSFont) -> CGGlyph? {
        let letters = Array(text.utf16)
        if letters.count != 1 {
            return nil
        }
        var glyph = CGGlyph()
        if CTFontGetGlyphsForCharacters(font, letters, &glyph, 1) {
            return glyph
        }
        return nil
    }

    private func drawWithOtherFont(_ text: String, font: NSFont, color: NSColor, at position: CGPoint, in context: CGContext) {
        let line = CTLineCreateWithAttributedString(NSAttributedString(
            string: text, attributes: [.font: font, .foregroundColor: color]
        ))
        context.textPosition = position
        CTLineDraw(line, context)
    }

    private func drawLines(on cells: ArraySlice<TerminalCell>, style: TerminalTextStyle, rowNumber: Int, in context: CGContext) {
        if !style.isUnderlined && !style.isStruckThrough {
            return
        }
        for cell in cells {
            let cellPlace = place(column: cell.column, row: rowNumber, columnCount: cell.columnCount)
            var line = NSRect(x: cellPlace.minX, y: 0, width: cellPlace.width, height: TerminalDrawing.lineThickness)
            if style.isUnderlined {
                line.origin.y = cellPlace.minY + fonts.baseline + TerminalDrawing.lineThickness
                context.fill(line)
            }
            if style.isStruckThrough {
                line.origin.y = cellPlace.minY + fonts.baseline - fonts.regular.xHeight / 2
                context.fill(line)
            }
        }
    }

    private func draw(_ cursor: TerminalCursor, in context: CGContext) {
        let row = cursor.row < screen.rows.count ? screen.rows[cursor.row] : TerminalRow()
        let cell = row.cells.first { $0.column == cursor.column }
        let cellPlace = place(column: cursor.column, row: cursor.row, columnCount: cell?.columnCount ?? 1)
        context.setFillColor(cursorColor.cgColor)

        if !hasKeyboard {
            // An empty box shows that typing goes somewhere else.
            context.setStrokeColor(cursorColor.cgColor)
            context.setLineWidth(TerminalDrawing.lineThickness)
            context.stroke(cellPlace.insetBy(dx: 0.5, dy: 0.5))
            return
        }
        switch cursor.shape {
        case .bar:
            context.fill(NSRect(x: cellPlace.minX, y: cellPlace.minY, width: TerminalDrawing.barWidth, height: cellPlace.height))
        case .underline:
            let height = TerminalDrawing.barWidth
            context.fill(NSRect(x: cellPlace.minX, y: cellPlace.maxY - height, width: cellPlace.width, height: height))
        case .block:
            context.fill(cellPlace)
            if var cell {
                // The letter under the cursor has to stay readable.
                cell.style.color = TerminalTheme.color(background)
                cell.style.isFaint = false
                drawCells([cell], style: cell.style, rowNumber: cursor.row, in: context)
            }
        }
    }
}

/// Draws the characters that programs use to build bars and boxes out of filled blocks.
/// Fonts leave small gaps between them, so progress bars would look striped.
private enum BlockShapes {
    /// Returns false when the text is not one of these characters.
    static func draw(_ text: String, in place: NSRect, context: CGContext) -> Bool {
        guard let scalar = text.unicodeScalars.first, text.unicodeScalars.count == 1 else {
            return false
        }
        let upperHalf: UInt32 = 0x2580
        let fullBlock: UInt32 = 0x2588
        let leftEighth: UInt32 = 0x258F
        let rightHalf: UInt32 = 0x2590
        let eighths: CGFloat = 8

        var block = place
        switch scalar.value {
        case upperHalf:
            block.size.height = place.height / 2
        case (upperHalf + 1)...fullBlock:
            // One eighth of the height up to all of it, from the bottom.
            block.size.height = place.height * CGFloat(scalar.value - upperHalf) / eighths
            block.origin.y = place.maxY - block.height
        case (fullBlock + 1)...leftEighth:
            // Seven eighths of the width down to one, from the left.
            block.size.width = place.width * (eighths - CGFloat(scalar.value - fullBlock)) / eighths
        case rightHalf:
            block.size.width = place.width / 2
            block.origin.x = place.midX
        default:
            return false
        }
        context.fill(block)
        return true
    }
}

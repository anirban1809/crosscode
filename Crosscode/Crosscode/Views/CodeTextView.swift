import AppKit
import CrosscodeCore
import SwiftUI

/// Shows one file with line numbers. The user can edit it, and select lines.
///
/// SwiftUI can't select text over several lines, or draw a long file quickly.
/// The Mac's own text view can, so this wraps it.
struct CodeTextView: NSViewRepresentable {
    var code: CodeBrowser
    var file: CodeFile
    var canEdit: Bool
    var textSize: Double
    var colorScheme: AppColorScheme

    func makeCoordinator() -> Coordinator {
        return Coordinator(code: code)
    }

    func makeNSView(context: Context) -> CodeScrollView {
        let textView = CodeEditorView.make(code: code)
        textView.delegate = context.coordinator

        let scrollView = CodeScrollView()
        scrollView.documentView = textView
        scrollView.drawsBackground = false
        scrollView.hasVerticalScroller = true
        scrollView.hasHorizontalScroller = true
        scrollView.autohidesScrollers = true
        scrollView.automaticallyAdjustsContentInsets = false
        scrollView.verticalRulerView = LineNumberView(textView: textView, scrollView: scrollView)
        scrollView.hasVerticalRuler = true
        scrollView.rulersVisible = true
        context.coordinator.watchScrolling(of: scrollView)
        return scrollView
    }

    func updateNSView(_ scrollView: CodeScrollView, context: Context) {
        guard let textView = scrollView.documentView as? CodeEditorView else {
            return
        }
        // Changes made here are not the user's, so don't report them back.
        context.coordinator.isUpdating = true
        defer { context.coordinator.isUpdating = false }

        textView.isEditable = canEdit
        let isOtherFile = textView.path != file.path
        let isOtherText = isOtherFile || context.coordinator.shownVersion != code.textVersion
        let isOtherLook = textView.textSize != textSize || context.coordinator.shownColorScheme != colorScheme
        if isOtherText || isOtherLook {
            textView.show(file.text, path: file.path, textSize: textSize)
            context.coordinator.shownVersion = code.textVersion
            context.coordinator.shownColorScheme = colorScheme
            // Before scrolling, because the code starts to the right of the line numbers.
            context.coordinator.fitLineNumbers(in: scrollView)
            if isOtherText {
                // The steps to undo belong to the text that was here before.
                context.coordinator.undoSteps.removeAllActions()
            }
            if isOtherFile {
                scrollView.show(height: code.scrollHeights[file.path] ?? 0)
            }
            scrollView.verticalRulerView?.needsDisplay = true
        }
        if let suggestion = code.chosenSuggestion {
            // This is an edit by the user, so it has to be reported. That can't happen while the view updates.
            Task {
                code.chosenSuggestion = nil
                textView.window?.makeFirstResponder(textView)
                textView.insert(suggestion)
            }
        }
        textView.mark(code.help.problems)
        if textView.selectedLines != code.selectedLines {
            textView.pointOut(code.selectedLines)
            if let selectedLines = code.selectedLines {
                scrollView.show(selectedLines)
            }
        }
    }

    @MainActor
    final class Coordinator: NSObject, NSTextViewDelegate {
        private let code: CodeBrowser
        let undoSteps = UndoManager()
        var isUpdating = false
        /// The version of the text that was last put into the view.
        var shownVersion = 0
        var shownColorScheme = AppColorScheme.crosscode

        init(code: CodeBrowser) {
            self.code = code
        }

        func watchScrolling(of scrollView: NSScrollView) {
            scrollView.contentView.postsBoundsChangedNotifications = true
            NotificationCenter.default.addObserver(
                self, selector: #selector(didScroll(_:)), name: NSView.boundsDidChangeNotification, object: scrollView.contentView)
        }

        @objc private func didScroll(_ notification: Notification) {
            if isUpdating {
                return
            }
            code.help.closePopups()
            if let scrollArea = notification.object as? NSClipView, let textView = scrollArea.documentView as? LinesTextView {
                code.scrollHeights[textView.path] = scrollArea.bounds.minY
            }
        }

        func fitLineNumbers(in scrollView: NSScrollView?) {
            (scrollView?.verticalRulerView as? LineNumberView)?.fitToLineCount()
        }

        func linesSelected(in textView: LinesTextView) {
            code.select(textView.selectedLines)
        }

        func undoManager(for view: NSTextView) -> UndoManager? {
            return undoSteps
        }

        func textDidChange(_ notification: Notification) {
            guard let textView = notification.object as? LinesTextView, !isUpdating else {
                return
            }
            code.edit(textView.string)
            fitLineNumbers(in: textView.enclosingScrollView)
            textView.enclosingScrollView?.verticalRulerView?.needsDisplay = true
        }

        func textViewDidChangeSelection(_ notification: Notification) {
            guard let textView = notification.object as? LinesTextView else {
                return
            }
            textView.selectionChanged()
            code.cursor = textView.textLines.position(at: textView.selectedRange().location)
            if !isUpdating {
                code.select(textView.selectedLines)
            }
        }
    }
}

/// Scrolls to the right place once it has its size. A new view starts without one.
final class CodeScrollView: NSScrollView {
    private var needsScrolling = false
    /// Nil means that `heightToShow` says where to go.
    private var linesToShow: ClosedRange<Int>?
    private var heightToShow = 0.0

    func show(_ lines: ClosedRange<Int>) {
        linesToShow = lines
        needsScrolling = true
        needsLayout = true
    }

    /// Goes back to where the user was. Zero is the top of the file.
    func show(height: Double) {
        linesToShow = nil
        heightToShow = height
        needsScrolling = true
        needsLayout = true
    }

    override func layout() {
        super.layout()
        guard needsScrolling, !bounds.isEmpty, let textView = documentView as? LinesTextView else {
            return
        }
        needsScrolling = false
        if let linesToShow {
            textView.showInMiddle(linesToShow)
        } else {
            textView.show(height: heightToShow)
        }
    }
}

/// Draws selected text in the green of the color scheme. The text view itself would turn it gray
/// as soon as the user clicks somewhere else, such as in the message box.
private final class CodeLayoutManager: NSLayoutManager {
    private let selectionStrength = 0.1

    override func fillBackgroundRectArray(
        _ areas: UnsafePointer<NSRect>, count: Int, forCharacterRange range: NSRange, color: NSColor
    ) {
        NSColor(Theme.tint).withAlphaComponent(selectionStrength).setFill()
        super.fillBackgroundRectArray(areas, count: count, forCharacterRange: range, color: color)
    }
}

/// A text view in which all lines have the same height, so a line's place is easy to work out.
class LinesTextView: NSTextView, NSTextStorageDelegate {
    private(set) var path = ""
    private(set) var textLines = TextLines("")
    private(set) var textSize = 0.0
    private(set) var selectedLines: ClosedRange<Int>?
    private(set) var problems: [CodeProblem] = []
    /// Says for each line whether it starts inside a comment that began on an earlier line.
    private var startsInComment = [false]
    /// The lines that were edited and still have to get their colors.
    private var linesToColor: ClosedRange<Int>?
    /// True while the whole text is replaced, which does its own coloring.
    private var isReplacingText = false

    private let extraLineHeight = 8.0
    private let spacesInTab = 4.0
    let spaceAround = NSSize(width: 6, height: 14)

    var lineHeight: Double { return (textSize + extraLineHeight).rounded() }

    /// Prepares the area that the text goes into. The storage has to stay alive until a
    /// text view uses the area, because nothing else holds on to it.
    static func makeContainer(for storage: NSTextStorage) -> NSTextContainer {
        let layoutManager = CodeLayoutManager()
        // Only lays out the part on screen, so long files open quickly.
        layoutManager.allowsNonContiguousLayout = true
        storage.addLayoutManager(layoutManager)
        let endless = CGFloat.greatestFiniteMagnitude
        let container = NSTextContainer(size: NSSize(width: endless, height: endless))
        container.widthTracksTextView = false
        layoutManager.addTextContainer(container)
        return container
    }

    // MARK: Text

    func show(_ newText: String, path newPath: String, textSize newTextSize: Double) {
        let isOtherFile = path != newPath
        let cursor = isOtherFile ? 0 : selectedRange().location
        path = newPath
        textSize = newTextSize
        textLines = TextLines(newText)
        startsInComment = Array(repeating: false, count: textLines.count)
        linesToColor = nil

        let attributes = textAttributes
        typingAttributes = attributes
        // Without a text color here, selected text keeps its own colors.
        selectedTextAttributes = [.backgroundColor: NSColor(Theme.selectedCode)]
        insertionPointColor = NSColor(Theme.ink)
        let text = NSMutableAttributedString(string: newText, attributes: attributes)
        colorLines(1...textLines.count, in: text)
        isReplacingText = true
        textStorage?.setAttributedString(text)
        isReplacingText = false

        setSelectedRange(NSRange(location: min(cursor, text.length), length: 0))
        selectedLines = nil
        // The marks were part of the old text.
        problems = []
    }

    private var textAttributes: [NSAttributedString.Key: Any] {
        let font = Theme.codeFont(textSize)
        let paragraph = NSMutableParagraphStyle()
        paragraph.minimumLineHeight = lineHeight
        paragraph.maximumLineHeight = lineHeight
        paragraph.tabStops = []
        paragraph.defaultTabInterval = (" " as NSString).size(withAttributes: [.font: font]).width * spacesInTab
        let naturalHeight = NSLayoutManager().defaultLineHeight(for: font)
        return [
            .font: font,
            .foregroundColor: NSColor(Theme.ink),
            .paragraphStyle: paragraph,
            // Text sits at the bottom of a tall line. This moves it to the middle.
            .baselineOffset: (lineHeight - naturalHeight) / 2
        ]
    }

    /// Runs during each edit. It must not change anything outside the edited text, because
    /// then macOS would take the whole line for new text, and put the cursor at its end.
    func textStorage(
        _ textStorage: NSTextStorage, willProcessEditing editedMask: NSTextStorageEditActions,
        range editedRange: NSRange, changeInLength delta: Int
    ) {
        if isReplacingText || !editedMask.contains(.editedCharacters) {
            return
        }
        let oldLineCount = textLines.count
        textLines = TextLines(textStorage.string)
        let firstLine = textLines.lineNumber(at: editedRange.location)
        let lastLine = textLines.lineNumber(at: editedRange.location + editedRange.length)
        // What is known about the lines above and below the edit still counts.
        let linesBelow = textLines.count - lastLine
        startsInComment = Array(startsInComment.prefix(firstLine))
            + Array(repeating: false, count: lastLine - firstLine)
            + Array(startsInComment.suffix(linesBelow))
        // Pasted text can have a style of its own.
        textStorage.addAttributes(textAttributes, range: editedRange)

        // One change by the user, such as an undo, can be several edits.
        let addedLineCount = max(textLines.count - oldLineCount, 0)
        let earlier = linesToColor ?? firstLine...lastLine
        let lowest = min(earlier.lowerBound, firstLine)
        let highest = max(earlier.upperBound + addedLineCount, lastLine)
        linesToColor = lowest...min(highest, textLines.count)
    }

    /// Runs after each change by the user, also after an undo.
    override func didChangeText() {
        if let linesToColor, let textStorage {
            textStorage.beginEditing()
            colorLines(linesToColor, in: textStorage)
            textStorage.endEditing()
        }
        linesToColor = nil
        super.didChangeText()
    }

    /// Colors these lines. When an edit started or ended a long comment, it goes on with the lines below.
    private func colorLines(_ range: ClosedRange<Int>, in text: NSMutableAttributedString) {
        let characters = text.string as NSString
        var isInComment = startsInComment[range.lowerBound - 1]
        var lineNumber = range.lowerBound
        while lineNumber <= textLines.count {
            let isBelow = lineNumber > range.upperBound
            if isBelow && startsInComment[lineNumber - 1] == isInComment {
                break
            }
            startsInComment[lineNumber - 1] = isInComment
            var place = textLines.start(ofLine: lineNumber)
            let length = textLines.end(ofLine: lineNumber) - place
            let line = characters.substring(with: NSRange(location: place, length: length))
            for piece in SyntaxColorer.pieces(of: line, fileName: path, isInComment: &isInComment) {
                let pieceRange = NSRange(location: place, length: piece.text.utf16.count)
                text.addAttribute(.foregroundColor, value: NSColor(piece.color), range: pieceRange)
                place += pieceRange.length
            }
            lineNumber += 1
        }
    }

    // MARK: Problems

    /// Underlines what is wrong.
    func mark(_ newProblems: [CodeProblem]) {
        guard newProblems != problems, let layoutManager else {
            return
        }
        problems = newProblems
        let textLength = (string as NSString).length
        let everything = NSRange(location: 0, length: textLength)
        layoutManager.removeTemporaryAttribute(.underlineStyle, forCharacterRange: everything)
        layoutManager.removeTemporaryAttribute(.underlineColor, forCharacterRange: everything)

        let underline = NSUnderlineStyle.thick.rawValue | NSUnderlineStyle.patternDot.rawValue
        // The worst ones last, so that their color stays visible.
        for problem in problems.sorted(by: { $0.severity.rawValue > $1.severity.rawValue }) {
            layoutManager.addTemporaryAttributes(
                [.underlineStyle: underline, .underlineColor: NSColor(problem.severity.color)],
                forCharacterRange: visibleRange(of: problem, textLength: textLength))
        }
        enclosingScrollView?.verticalRulerView?.needsDisplay = true
    }

    /// Some problems are between two characters, such as a missing bracket. Those get one character to underline.
    private func visibleRange(of problem: CodeProblem, textLength: Int) -> NSRange {
        var range = textLines.range(of: problem.range)
        if range.length == 0 && textLength > 0 {
            let lineStart = textLines.start(ofLine: textLines.lineNumber(at: range.location))
            // At the end of a line there is nothing to the right.
            range.location = max(range.location - 1, lineStart)
            range.length = min(1, textLength - range.location)
        }
        return range
    }

    func problems(at place: Int) -> [CodeProblem] {
        let textLength = (string as NSString).length
        return problems.filter { NSLocationInRange(place, visibleRange(of: $0, textLength: textLength)) }
    }

    // MARK: Selecting

    /// Selects whole lines.
    func select(_ lines: ClosedRange<Int>) {
        let start = textLines.start(ofLine: lines.lowerBound)
        let lastLine = textLines.range(ofLine: lines.upperBound)
        setSelectedRange(NSRange(location: start, length: lastLine.location + lastLine.length - start))
        // An empty line at the end has no characters to select, but the line itself is selected.
        showSelected(lines)
    }

    /// Marks lines, such as a search result. Their text is not selected, because then the
    /// next typed letter would replace all of it.
    func pointOut(_ lines: ClosedRange<Int>?) {
        guard let lines, lines.upperBound <= textLines.count else {
            setSelectedRange(NSRange(location: selectedRange().location, length: 0))
            showSelected(nil)
            return
        }
        setSelectedRange(NSRange(location: textLines.start(ofLine: lines.lowerBound), length: 0))
        showSelected(lines)
    }

    private func showSelected(_ lines: ClosedRange<Int>?) {
        selectedLines = lines
        needsDisplay = true
        enclosingScrollView?.verticalRulerView?.needsDisplay = true
    }

    /// Works out which lines the selected text is in.
    func selectionChanged() {
        let range = selectedRange()
        if range.length == 0 {
            showSelected(nil)
        } else {
            // A selection that ends at the very start of a line does not include that line.
            let lastCharacter = range.location + range.length - 1
            showSelected(textLines.lineNumber(at: range.location)...textLines.lineNumber(at: lastCharacter))
        }
    }

    // MARK: Places

    func top(ofLine lineNumber: Int) -> Double {
        return textContainerOrigin.y + Double(lineNumber - 1) * lineHeight
    }

    func lineNumber(atHeight height: Double) -> Int {
        let index = Int((height - textContainerOrigin.y) / lineHeight)
        return max(1, min(index + 1, textLines.count))
    }

    func showInMiddle(_ range: ClosedRange<Int>) {
        guard let scrollView = enclosingScrollView else {
            return
        }
        let visibleHeight = scrollView.contentView.bounds.height
        let selectionHeight = Double(range.count) * lineHeight
        // A selection that is taller than the window starts near its top.
        let spaceAbove = max((visibleHeight - selectionHeight) / 2, lineHeight * 2)
        show(height: max(top(ofLine: range.lowerBound) - spaceAbove, 0))
    }

    /// Scrolls to this height, or to the end when the text is shorter than that.
    func show(height: Double) {
        guard let scrollView = enclosingScrollView else {
            return
        }
        // With partial layout, the view may not know its full height yet.
        if height > 0, let textContainer {
            layoutManager?.ensureLayout(for: textContainer)
        }
        let furthest = max(frame.height - scrollView.contentView.bounds.height, 0)
        scrollToLeft(height: min(height, furthest))
    }

    func scrollToLeft(height: Double) {
        // The line numbers lie on top of the scroll area, so the code starts to the right of them.
        let widthOfLineNumbers = enclosingScrollView?.contentView.contentInsets.left ?? 0
        scroll(NSPoint(x: -widthOfLineNumbers, y: height))
    }

    override func drawBackground(in dirtyArea: NSRect) {
        super.drawBackground(in: dirtyArea)
        guard let selectedLines else {
            return
        }
        NSColor(Theme.selectedCode).setFill()
        let height = Double(selectedLines.count) * lineHeight
        let rows = NSRect(x: bounds.minX, y: top(ofLine: selectedLines.lowerBound), width: bounds.width, height: height)
        rows.intersection(dirtyArea).fill()
    }

    /// Crosscode shows its own menu for a right-click.
    override func menu(for event: NSEvent) -> NSMenu? {
        return nil
    }
}

/// The line numbers. Clicking one selects its line, and dragging selects more lines.
private final class LineNumberView: NSRulerView {
    private weak var textView: LinesTextView?
    /// Where a drag started.
    private var firstLine = 1

    private let marginLeft = 18.0
    private let marginRight = 14.0
    private let smallestDigitCount = 3

    init(textView: LinesTextView, scrollView: NSScrollView) {
        self.textView = textView
        super.init(scrollView: scrollView, orientation: .verticalRuler)
        clientView = textView
        // Otherwise it can draw over the code next to it.
        clipsToBounds = true
        setAccessibilityElement(false)
    }

    @available(*, unavailable)
    required init(coder: NSCoder) {
        fatalError("Only made in code")
    }

    override var requiredThickness: CGFloat {
        guard let textView else {
            return 0
        }
        let digitCount = max(String(textView.textLines.count).count, smallestDigitCount)
        let digitWidth = ("0" as NSString).size(withAttributes: [.font: Theme.codeFont(textView.textSize)]).width
        return (marginLeft + Double(digitCount) * digitWidth + marginRight).rounded(.up)
    }

    /// Longer files need more room for their line numbers.
    func fitToLineCount() {
        if ruleThickness != requiredThickness {
            ruleThickness = requiredThickness
            scrollView?.tile()
        }
    }

    /// Replaces all drawing of the normal ruler, which has marks and a gray background.
    override func draw(_ dirtyArea: NSRect) {
        guard let textView else {
            return
        }
        // Covers code that is scrolled to the left.
        NSColor(Theme.window).setFill()
        bounds.fill()

        let font = Theme.codeFont(textView.textSize)
        let topOfText = convert(NSPoint.zero, from: textView).y
        let firstVisible = textView.lineNumber(atHeight: dirtyArea.minY - topOfText)
        let lastVisible = textView.lineNumber(atHeight: dirtyArea.maxY - topOfText)

        let linesWithErrors = Set(textView.problems.filter { $0.severity == .error }.map(\.lineNumber))

        for lineNumber in firstVisible...lastVisible {
            let isSelected = textView.selectedLines?.contains(lineNumber) == true
            let top = topOfText + textView.top(ofLine: lineNumber)
            if isSelected {
                NSColor(Theme.selectedCode).setFill()
                NSRect(x: 0, y: top, width: bounds.width, height: textView.lineHeight).fill()
            }
            var color = NSColor(isSelected ? Theme.ink : Theme.lineNumber)
            if linesWithErrors.contains(lineNumber) {
                color = NSColor(Theme.bad)
            }
            let text = NSAttributedString(string: "\(lineNumber)", attributes: [.font: font, .foregroundColor: color])
            let size = text.size()
            text.draw(at: NSPoint(
                x: bounds.width - marginRight - size.width,
                y: top + (textView.lineHeight - size.height) / 2))
        }
    }

    private func lineNumber(at event: NSEvent) -> Int? {
        guard let textView else {
            return nil
        }
        return textView.lineNumber(atHeight: textView.convert(event.locationInWindow, from: nil).y)
    }

    override func mouseDown(with event: NSEvent) {
        guard let textView, let line = lineNumber(at: event) else {
            return
        }
        window?.makeFirstResponder(textView)
        firstLine = line
        if event.modifierFlags.contains(.shift), let selectedLines = textView.selectedLines {
            // Makes the selection longer, from the end that is further away.
            firstLine = line < selectedLines.lowerBound ? selectedLines.upperBound : selectedLines.lowerBound
        }
        select(to: line)
    }

    override func mouseDragged(with event: NSEvent) {
        textView?.autoscroll(with: event)
        if let line = lineNumber(at: event) {
            select(to: line)
        }
    }

    private func select(to line: Int) {
        guard let textView else {
            return
        }
        textView.select(min(firstLine, line)...max(firstLine, line))
        let coordinator = textView.delegate as? CodeTextView.Coordinator
        coordinator?.linesSelected(in: textView)
    }
}

extension CodeProblem.Severity {
    var color: Color {
        switch self {
        case .error: return Theme.bad
        case .warning: return Theme.orangeIcon
        case .information: return Theme.blueIcon
        }
    }
}

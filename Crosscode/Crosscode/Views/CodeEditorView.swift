import AppKit
import CrosscodeCore
import SwiftUI

extension NSTextView {
    /// macOS corrects letters and emails while people type. In code, that breaks things.
    func turnOffHelpForLetters() {
        isAutomaticQuoteSubstitutionEnabled = false
        isAutomaticDashSubstitutionEnabled = false
        isAutomaticTextReplacementEnabled = false
        isAutomaticSpellingCorrectionEnabled = false
        isAutomaticTextCompletionEnabled = false
        isAutomaticLinkDetectionEnabled = false
        isAutomaticDataDetectionEnabled = false
        isContinuousSpellCheckingEnabled = false
        isGrammarCheckingEnabled = false
        smartInsertDeleteEnabled = false
        inlinePredictionType = .no
    }
}

/// The part of the code view that handles typing, and that asks for help while the user types or points.
final class CodeEditorView: LinesTextView {
    private var code: CodeBrowser?
    /// True while the editor itself changes the text, such as when it moves lines to the right.
    private var isReplacing = false
    /// Goes up with every change of the text.
    private var changeCount = 0
    private var waitingToExplain: Task<Void, Never>?
    /// The character that the pointer is on.
    private var pointedPlace: Int?

    private let explanationDelay = Duration.milliseconds(450)
    private let closingBrackets = ["}", ")", "]"]

    static func make(code: CodeBrowser) -> CodeEditorView {
        let storage = NSTextStorage()
        let textView = CodeEditorView(frame: .zero, textContainer: makeContainer(for: storage))
        storage.delegate = textView
        textView.code = code
        textView.isSelectable = true
        textView.isRichText = false
        textView.allowsUndo = true
        textView.usesFindBar = true
        textView.drawsBackground = false
        textView.isHorizontallyResizable = true
        textView.isVerticallyResizable = true
        let endless = CGFloat.greatestFiniteMagnitude
        textView.maxSize = NSSize(width: endless, height: endless)
        textView.textContainerInset = textView.spaceAround
        textView.turnOffHelpForLetters()
        textView.setAccessibilityLabel("Code")
        return textView
    }

    private var help: CodeHelp? { return code?.help }
    private var cursor: Int { return selectedRange().location }

    // MARK: Typing

    override func didChangeText() {
        super.didChangeText()
        changeCount += 1
        if undoManager?.isUndoing == true || undoManager?.isRedoing == true {
            help?.closePopups()
        }
    }

    override func insertText(_ string: Any, replacementRange: NSRange) {
        let typed = string as? String ?? ""
        if closingBrackets.contains(typed) && !isReplacing {
            moveLineToTheLeftBeforeBracket()
        }
        super.insertText(string, replacementRange: replacementRange)
        if !isReplacing {
            suggest(afterTyping: typed)
        }
    }

    override func deleteBackward(_ sender: Any?) {
        super.deleteBackward(sender)
        if help?.suggestions != nil {
            suggest(afterTyping: nil)
        }
    }

    /// Starts the next line below the start of this one.
    override func insertNewline(_ sender: Any?) {
        let nextIndentation = Indentation.afterReturn(textBeforeCursor: textBeforeCursor, unit: indentationUnit)
        replace(selectedRange(), with: "\n" + nextIndentation)
        help?.closePopups()
        scrollRangeToVisible(selectedRange())
    }

    override func insertTab(_ sender: Any?) {
        let selectedText = (string as NSString).substring(with: selectedRange())
        if selectedText.contains("\n") {
            changeSelectedLines { line in
                return line.isEmpty ? line : self.indentationUnit + line
            }
        } else {
            replace(selectedRange(), with: indentationUnit)
        }
    }

    override func insertBacktab(_ sender: Any?) {
        changeSelectedLines { line in
            return Indentation.removingOneLevel(from: line, unit: self.indentationUnit)
        }
    }

    override func paste(_ sender: Any?) {
        guard isEditable, let text = NSPasteboard.general.string(forType: .string) else {
            NSSound.beep()
            return
        }
        // Text from Windows ends its lines with two characters. The editor counts on one.
        replace(selectedRange(), with: text.replacingOccurrences(of: "\r\n", with: "\n"))
        help?.closePopups()
        scrollRangeToVisible(selectedRange())
    }

    private var indentationUnit: String {
        return Indentation.unit(in: code?.file?.lines ?? [], path: path)
    }

    /// The text of the current line, up to the cursor.
    private var textBeforeCursor: String {
        let lineStart = textLines.start(ofLine: textLines.lineNumber(at: cursor))
        return (string as NSString).substring(with: NSRange(location: lineStart, length: cursor - lineStart))
    }

    /// A closing bracket at the start of a line belongs one level to the left.
    private func moveLineToTheLeftBeforeBracket() {
        let textBefore = textBeforeCursor
        let hasOnlyIndentation = !textBefore.isEmpty && Indentation.leading(textBefore) == textBefore
        if hasOnlyIndentation && selectedRange().length == 0 {
            let range = NSRange(location: cursor - textBefore.utf16.count, length: textBefore.utf16.count)
            replace(range, with: Indentation.removingOneLevel(from: textBefore, unit: indentationUnit))
        }
    }

    /// Changes the text like typing does, so that the user can undo it.
    private func replace(_ range: NSRange, with newText: String) {
        isReplacing = true
        insertText(newText, replacementRange: range)
        isReplacing = false
    }

    private func changeSelectedLines(_ change: (String) -> String) {
        let selection = selectedRange()
        let firstLine = textLines.lineNumber(at: selection.location)
        // A selection that ends at the very start of a line does not include that line.
        let lastCharacter = max(selection.location + selection.length - 1, selection.location)
        let lastLine = textLines.lineNumber(at: lastCharacter)
        let start = textLines.start(ofLine: firstLine)
        let range = NSRange(location: start, length: textLines.end(ofLine: lastLine) - start)

        let oldText = (string as NSString).substring(with: range)
        let newText = oldText.components(separatedBy: "\n").map(change).joined(separator: "\n")
        if newText == oldText {
            return
        }
        replace(range, with: newText)
        if selection.length > 0 {
            select(firstLine...lastLine)
        } else {
            let movedBy = newText.utf16.count - oldText.utf16.count
            setSelectedRange(NSRange(location: max(selection.location + movedBy, start), length: 0))
        }
    }

    // MARK: Keys

    override func keyDown(with event: NSEvent) {
        if handleSuggestionKey(event) {
            return
        }
        let spaceKey: UInt16 = 49
        if event.keyCode == spaceKey && event.modifierFlags.contains(.control) {
            suggest(afterTyping: nil)
            return
        }
        let changesBefore = changeCount
        super.keyDown(with: event)
        if changeCount == changesBefore {
            // The cursor may have moved to another word.
            help?.closePopups()
        }
    }

    /// While suggestions are open, some keys choose one of them.
    private func handleSuggestionKey(_ event: NSEvent) -> Bool {
        // Typing Chinese or Japanese uses the same keys to choose characters.
        guard let help, let suggestions = help.suggestions, !hasMarkedText() else {
            return false
        }
        let returnKey: UInt16 = 36
        let tabKey: UInt16 = 48
        let escapeKey: UInt16 = 53
        let downKey: UInt16 = 125
        let upKey: UInt16 = 126

        switch event.keyCode {
        case downKey:
            help.moveSelection(by: 1)
        case upKey:
            help.moveSelection(by: -1)
        case returnKey, tabKey:
            insert(suggestions.matches[suggestions.selectedIndex])
        case escapeKey:
            help.closeSuggestions()
        default:
            return false
        }
        return true
    }

    /// The Mac's own list of words, which opens with the Escape key, does not know any code.
    override func complete(_ sender: Any?) {
        suggest(afterTyping: nil)
    }

    override func resignFirstResponder() -> Bool {
        help?.closePopups()
        return super.resignFirstResponder()
    }

    // MARK: Suggestions

    /// Nil means that the user asked for suggestions, or removed a letter.
    private func suggest(afterTyping typed: String?) {
        guard let help, isEditable, selectedRange().length == 0 else {
            return
        }
        let word = wordBeforeCursor
        if let typed {
            let continuesWord = typed.count == 1 && !word.isEmpty && word.first?.isNumber == false
            if !continuesWord && !help.startsSuggestions(typed) {
                help.closeSuggestions()
                return
            }
        }
        let wordStart = cursor - word.utf16.count
        help.suggest(word, wordStart: wordStart, position: textLines.position(at: cursor), typed: typed) { [weak self] in
            return self?.placeOnScreen(wordStart) ?? .zero
        }
    }

    private var wordBeforeCursor: String {
        var letters: [Character] = []
        for character in textBeforeCursor.reversed() {
            if !character.isLetter && !character.isNumber && character != "_" {
                break
            }
            letters.append(character)
        }
        return String(letters.reversed())
    }

    func insert(_ completion: Completion) {
        guard let help, let suggestions = help.suggestions else {
            return
        }
        help.closeSuggestions()
        var start = suggestions.wordStart
        var end = cursor
        if let range = completion.range {
            start = textLines.place(of: range.start)
            // The server can also ask to replace the rest of the word, behind the cursor.
            let lengthBehindCursor = max(range.end.character - suggestions.position.character, 0)
            end = min(cursor + lengthBehindCursor, (string as NSString).length)
        }
        if start > end {
            return
        }
        let textBefore = (string as NSString).substring(to: start)
        breakUndoCoalescing()
        replace(NSRange(location: start, length: end - start), with: completion.newText)
        if help.startsSuggestions(String(completion.newText.suffix(1))) {
            suggest(afterTyping: String(completion.newText.suffix(1)))
        }
        Task { await addOtherEdits(of: completion, textBefore: textBefore) }
    }

    /// Adds what the suggestion needs elsewhere, such as an import. The user can type on in the meantime.
    private func addOtherEdits(of completion: Completion, textBefore: String) async {
        let edits = await help?.otherEdits(for: completion) ?? []
        // The edits are for the text as it was. They only fit when everything above is still the same.
        if edits.isEmpty || !string.hasPrefix(textBefore) {
            return
        }
        let selection = selectedRange()
        var movedBy = 0
        // From the bottom to the top, so that the places of the other edits stay right.
        let sortedEdits = edits.sorted { textLines.range(of: $0.range).location > textLines.range(of: $1.range).location }
        let ranges = sortedEdits.map { textLines.range(of: $0.range) }
        for (edit, range) in zip(sortedEdits, ranges) where range.location + range.length <= textBefore.utf16.count {
            replace(range, with: edit.newText)
            movedBy += edit.newText.utf16.count - range.length
        }
        setSelectedRange(NSRange(location: selection.location + movedBy, length: selection.length))
    }

    /// Where a character is, measured from the top left of the visible code.
    private func placeOnScreen(_ place: Int) -> CGRect {
        guard let scrollView = enclosingScrollView, let layoutManager, let textContainer else {
            return .zero
        }
        let lineNumber = textLines.lineNumber(at: place)
        let lineStart = textLines.start(ofLine: lineNumber)
        var left = textContainerOrigin.x + textContainer.lineFragmentPadding
        if place > lineStart {
            // Measuring the text before it also works at the end of the file, where there is no character.
            let textBefore = NSRange(location: lineStart, length: place - lineStart)
            let glyphs = layoutManager.glyphRange(forCharacterRange: textBefore, actualCharacterRange: nil)
            left = textContainerOrigin.x + layoutManager.boundingRect(forGlyphRange: glyphs, in: textContainer).maxX
        }
        let area = NSRect(x: left, y: top(ofLine: lineNumber), width: 1, height: lineHeight)
        return scrollView.convert(area, from: self)
    }

    // MARK: Pointing

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        let hasOwnArea = trackingAreas.contains { $0.owner === self && $0.userInfo?["name"] as? String == "pointer" }
        if !hasOwnArea {
            addTrackingArea(NSTrackingArea(
                rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect],
                owner: self, userInfo: ["name": "pointer"]))
        }
    }

    override func mouseMoved(with event: NSEvent) {
        super.mouseMoved(with: event)
        guard let help, let scrollView = enclosingScrollView else {
            return
        }
        let pointer = scrollView.convert(event.locationInWindow, from: nil)
        if help.explanation != nil && help.explanationPlace.contains(pointer) {
            // The pointer is on the card with the explanation.
            return
        }
        let place = character(at: event)
        if place == pointedPlace {
            return
        }
        pointedPlace = place
        waitingToExplain?.cancel()
        help.closeExplanation()
        guard let place else {
            return
        }
        code?.pointer = textLines.position(at: place)
        waitingToExplain = Task {
            try? await Task.sleep(for: explanationDelay)
            if !Task.isCancelled && help.suggestions == nil {
                explain(place)
            }
        }
    }

    override func mouseExited(with event: NSEvent) {
        super.mouseExited(with: event)
        waitingToExplain?.cancel()
        pointedPlace = nil
        help?.closeExplanation()
    }

    private func explain(_ place: Int) {
        guard place < (string as NSString).length else {
            return
        }
        // The card opens at the start of the word, so it does not jump around inside the word.
        let word = selectionRange(forProposedRange: NSRange(location: place, length: 0), granularity: .selectByWord)
        help?.explain(
            textLines.position(at: place), problems: problems(at: place), anchor: placeOnScreen(word.location))
    }

    /// The character under the pointer. Nil next to the text.
    private func character(at event: NSEvent) -> Int? {
        guard let layoutManager, let textContainer, let scrollView = enclosingScrollView else {
            return nil
        }
        let inScrollView = scrollView.convert(event.locationInWindow, from: nil)
        let widthOfLineNumbers = scrollView.contentView.contentInsets.left
        if inScrollView.x < widthOfLineNumbers {
            return nil
        }
        var point = convert(event.locationInWindow, from: nil)
        point.x -= textContainerOrigin.x
        point.y -= textContainerOrigin.y
        let glyph = layoutManager.glyphIndex(for: point, in: textContainer)
        let area = layoutManager.boundingRect(forGlyphRange: NSRange(location: glyph, length: 1), in: textContainer)
        return area.contains(point) ? layoutManager.characterIndexForGlyph(at: glyph) : nil
    }

    override func mouseDown(with event: NSEvent) {
        waitingToExplain?.cancel()
        help?.closePopups()
        if event.modifierFlags.contains(.command), let place = character(at: event) {
            code?.goToDefinition(at: textLines.position(at: place))
            return
        }
        super.mouseDown(with: event)
    }
}

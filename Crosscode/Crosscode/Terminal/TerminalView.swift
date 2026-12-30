import AppKit
import CrosscodeCore
import SwiftUI

/// Shows a terminal, and sends it what the user types and clicks.
struct TerminalView: NSViewRepresentable {
    var session: TerminalSession
    var textSize: Double
    /// Not used directly. When it changes, SwiftUI updates the view, which then gets the new colors.
    var colorScheme: AppColorScheme
    @Binding var isFocusRequested: Bool
    /// Asks the user before pasting text that runs commands right away.
    var onRiskyPaste: (String) -> Void
    /// Gets true when the terminal takes the keyboard, and false when it loses it.
    var onKeyboardChange: (Bool) -> Void

    func makeNSView(context: Context) -> TerminalScreenView {
        return TerminalScreenView()
    }

    func updateNSView(_ view: TerminalScreenView, context: Context) {
        view.onRiskyPaste = onRiskyPaste
        view.onKeyboardChange = onKeyboardChange
        view.setTextSize(textSize)
        view.connect(to: session, startCount: session.startCount)
        view.onFocus = { isFocusRequested = false }
        if isFocusRequested {
            view.takeKeyboard()
        }
    }
}

final class TerminalScreenView: NSView, NSTextInputClient {
    var onRiskyPaste: ((String) -> Void)?
    var onKeyboardChange: ((Bool) -> Void)?
    /// Called when the view has taken the keyboard after it was asked to.
    var onFocus: (() -> Void)?
    private var isWaitingForKeyboard = false

    private var session: TerminalSession?
    private var startCount = 0
    private var fonts = TerminalFonts(size: AppSettings.standardTerminalTextSize)
    /// The screen as it was drawn last.
    private var screen = TerminalScreen()

    // Typing
    /// What the current key press typed. Nothing when no key press is being handled.
    private var typedText: String?
    /// Text that is not finished, such as Japanese that still has to be converted.
    private var unfinishedText = ""

    // Mouse
    private var pressedButton: TerminalMouseEvent.Button?
    private var isSelecting = false
    private var selectionScrolling: Timer?
    private var lastDragPoint = TerminalPoint(x: 0, y: 0)
    /// The part of a row that was scrolled but not shown yet.
    private var unusedScrollDistance = 0.0

    private static let margin = NSSize(width: 14, height: 8)
    private static let fewestColumns = 10
    private static let fewestRows = 2
    private static let secondsBetweenSelectionScrolls = 0.05

    override var isFlipped: Bool { return true }
    override var acceptsFirstResponder: Bool { return true }
    override var mouseDownCanMoveWindow: Bool { return false }

    private var engine: TerminalEngine? { return session?.engine }

    override init(frame: NSRect) {
        super.init(frame: frame)
        setAccessibilityElement(true)
        setAccessibilityRole(.textArea)
        setAccessibilityLabel("Terminal")
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("This view is only made in code.")
    }

    // MARK: Connecting and drawing

    /// Does nothing when this terminal is already shown, except after a restart.
    func connect(to newSession: TerminalSession, startCount newStartCount: Int) {
        if session !== newSession {
            session?.onChange = nil
            session = newSession
            unfinishedText = ""
            stopSelecting()
        }
        newSession.onChange = { [weak self] in self?.needsDisplay = true }
        startCount = newStartCount
        updateSize()
    }

    func setTextSize(_ size: Double) {
        if fonts.regular.pointSize != size {
            fonts = TerminalFonts(size: size)
            updateSize()
        }
    }

    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        updateSize()
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        updateSize()
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if window == nil {
            stopSelecting()
        } else if isWaitingForKeyboard {
            takeKeyboard()
        }
        updateSize()
    }

    private func updateSize() {
        // Before the view is in a window it has no real size yet.
        guard let session, window != nil, bounds.width > 0, bounds.height > 0 else {
            return
        }
        let columns = Int((bounds.width - 2 * Self.margin.width) / fonts.cellSize.width)
        let rows = Int((bounds.height - 2 * Self.margin.height) / fonts.cellSize.height)
        let geometry = TerminalGeometry(
            columns: max(columns, Self.fewestColumns),
            rows: max(rows, Self.fewestRows),
            cellWidth: Int(fonts.cellSize.width * TerminalFonts.unitsPerPoint),
            cellHeight: Int(fonts.cellSize.height * TerminalFonts.unitsPerPoint)
        )
        let colors = TerminalTheme.colors(for: effectiveAppearance)
        if engine == nil {
            // This starts the shell and changes the session, which SwiftUI does not
            // allow while it is still updating this view.
            DispatchQueue.main.async { [weak self, weak session] in
                session?.show(at: geometry, colors: colors)
                self?.needsDisplay = true
            }
        } else {
            session.show(at: geometry, colors: colors)
        }
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let engine, let context = NSGraphicsContext.current?.cgContext else {
            return
        }
        screen = engine.screen()
        let drawing = makeDrawing()
        drawing.draw(in: context)
        drawUnfinishedText(with: drawing)
        drawScrollBar()
    }

    private func makeDrawing() -> TerminalDrawing {
        let hasKeyboard = window?.isKeyWindow == true && window?.firstResponder === self
        var shownScreen = screen
        if session?.hasEnded == true {
            shownScreen.cursor = nil
        }
        return TerminalDrawing(
            screen: shownScreen, fonts: fonts,
            origin: NSPoint(x: Self.margin.width, y: Self.margin.height),
            background: NSColor(Theme.window), cursorColor: NSColor(Theme.ink),
            selectionColor: NSColor(Theme.selectedCode), hasKeyboard: hasKeyboard
        )
    }

    private func drawUnfinishedText(with drawing: TerminalDrawing) {
        guard !unfinishedText.isEmpty, let cursor = screen.cursor else {
            return
        }
        let text = NSAttributedString(string: unfinishedText, attributes: [
            .font: fonts.regular, .foregroundColor: NSColor(Theme.ink), .backgroundColor: NSColor(Theme.selected),
            .underlineStyle: NSUnderlineStyle.single.rawValue
        ])
        text.draw(at: drawing.place(column: cursor.column, row: cursor.row).origin)
    }

    /// A thin bar that shows how far the user scrolled back. It is gone at the newest line.
    private func drawScrollBar() {
        let isAtBottom = screen.rowsAbove + screen.rows.count >= screen.totalRowCount
        if isAtBottom {
            return
        }
        let barWidth: CGFloat = 5
        let distanceFromEdge: CGFloat = 3
        let shortestBar: CGFloat = 24
        let height = bounds.height - 2 * Self.margin.height
        let shareOnScreen = CGFloat(screen.rows.count) / CGFloat(screen.totalRowCount)
        let barHeight = max(height * shareOnScreen, shortestBar)
        let shareAbove = CGFloat(screen.rowsAbove) / CGFloat(screen.totalRowCount - screen.rows.count)
        let bar = NSRect(
            x: bounds.maxX - barWidth - distanceFromEdge,
            y: Self.margin.height + (height - barHeight) * shareAbove,
            width: barWidth, height: barHeight
        )
        NSColor(Theme.border).setFill()
        NSBezierPath(roundedRect: bar, xRadius: barWidth / 2, yRadius: barWidth / 2).fill()
    }

    override func accessibilityValue() -> Any? {
        var lines: [String] = []
        for row in screen.rows {
            var line = ""
            for cell in row.cells {
                let missingSpaces = cell.column - line.count
                if missingSpaces > 0 {
                    line += String(repeating: " ", count: missingSpaces)
                }
                line += cell.text
            }
            lines.append(line)
        }
        return lines.joined(separator: "\n")
    }

    // MARK: Keyboard focus

    /// A new view is not in the window yet. Then this happens as soon as it is.
    func takeKeyboard() {
        isWaitingForKeyboard = true
        // SwiftUI does not allow changes while it is still updating this view.
        DispatchQueue.main.async { [weak self] in
            guard let self, self.isWaitingForKeyboard, let window = self.window else {
                return
            }
            self.isWaitingForKeyboard = false
            window.makeFirstResponder(self)
            self.onFocus?()
        }
    }

    override func becomeFirstResponder() -> Bool {
        keyboardChanged(isFocused: true)
        return super.becomeFirstResponder()
    }

    override func resignFirstResponder() -> Bool {
        keyboardChanged(isFocused: false)
        return super.resignFirstResponder()
    }

    private func keyboardChanged(isFocused: Bool) {
        // Some programs want to know this too.
        if let engine {
            session?.send(engine.bytesForFocus(isFocused: isFocused))
        }
        needsDisplay = true
        // SwiftUI may be updating its views right now, and does not allow changes then.
        let onKeyboardChange = onKeyboardChange
        DispatchQueue.main.async {
            onKeyboardChange?(isFocused)
        }
    }

    // MARK: Typing

    override func keyDown(with event: NSEvent) {
        if session?.hasEnded == true {
            let returnKey: UInt16 = 36
            if event.keyCode == returnKey {
                session?.restart()
            }
            return
        }
        if event.modifierFlags.contains(.command) {
            handleCommandKey(event)
            return
        }
        NSCursor.setHiddenUntilMouseMoves(true)

        // macOS uses some Control keys to move through text. In a terminal they belong to the program.
        let isControlKey = event.modifierFlags.contains(.control) && unfinishedText.isEmpty
        if isControlKey {
            press(event, text: "")
            return
        }

        // macOS turns the key into text. It handles accents and languages such as Japanese,
        // and answers by calling insertText and setMarkedText below.
        let wasUnfinished = !unfinishedText.isEmpty
        typedText = ""
        interpretKeyEvents([event])
        let text = typedText ?? ""
        typedText = nil
        needsDisplay = true

        if !unfinishedText.isEmpty {
            return
        }
        if wasUnfinished {
            // The key only finished or cancelled the text. It must not also be sent itself.
            session?.type(Data(text.utf8))
            return
        }
        press(event, text: text)
    }

    private func press(_ event: NSEvent, text: String) {
        guard let engine else {
            return
        }
        let modifiers = Self.modifiers(of: event)
        var shownText = text
        if modifiers.contains(.control) {
            shownText = Self.readableText(event.characters(byApplyingModifiers: event.modifierFlags.subtracting(.control)))
        }
        let keyPress = TerminalKeyPress(
            keyCode: event.keyCode,
            text: shownText,
            plainText: Self.readableText(event.characters(byApplyingModifiers: [])),
            modifiers: modifiers,
            isRepeat: event.isARepeat
        )
        session?.type(engine.bytes(for: keyPress))
    }

    /// Arrow and function keys have made-up characters on the Mac that no program knows.
    private static func readableText(_ text: String?) -> String {
        guard let text, let first = text.unicodeScalars.first else {
            return ""
        }
        let firstPrintable: UInt32 = 0x20
        let deleteCharacter: UInt32 = 0x7F
        let madeUpCharacters: ClosedRange<UInt32> = 0xF700...0xF8FF
        let isReadable = first.value >= firstPrintable && first.value != deleteCharacter
        return isReadable && !madeUpCharacters.contains(first.value) ? text : ""
    }

    /// The keys that move through a line everywhere on the Mac, as the codes that shells use for them.
    private func handleCommandKey(_ event: NSEvent) {
        let leftKey: UInt16 = 123
        let rightKey: UInt16 = 124
        let deleteKey: UInt16 = 51
        let controlA = Data([1])
        let controlE = Data([5])
        let controlU = Data([21])

        switch event.keyCode {
        case leftKey: session?.type(controlA)
        case rightKey: session?.type(controlE)
        case deleteKey: session?.type(controlU)
        default:
            if event.charactersIgnoringModifiers == "k" {
                engine?.clear()
            } else {
                super.keyDown(with: event)
            }
        }
    }

    /// Without this, macOS beeps for keys such as the arrows.
    override func doCommand(by selector: Selector) {}

    private static func modifiers(of event: NSEvent) -> TerminalModifiers {
        var modifiers: TerminalModifiers = []
        if event.modifierFlags.contains(.shift) {
            modifiers.insert(.shift)
        }
        if event.modifierFlags.contains(.control) {
            modifiers.insert(.control)
        }
        if event.modifierFlags.contains(.option) {
            modifiers.insert(.option)
        }
        if event.modifierFlags.contains(.command) {
            modifiers.insert(.command)
        }
        return modifiers
    }

    // MARK: Text from macOS

    func insertText(_ string: Any, replacementRange: NSRange) {
        let text = (string as? NSAttributedString)?.string ?? (string as? String) ?? ""
        unfinishedText = ""
        if typedText == nil {
            // Comes from somewhere else than a key, such as the emoji list or dictation.
            session?.type(Data(text.utf8))
        } else {
            typedText?.append(text)
        }
        needsDisplay = true
    }

    func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) {
        unfinishedText = (string as? NSAttributedString)?.string ?? (string as? String) ?? ""
        needsDisplay = true
    }

    func unmarkText() {
        unfinishedText = ""
        needsDisplay = true
    }

    func hasMarkedText() -> Bool {
        return !unfinishedText.isEmpty
    }

    func markedRange() -> NSRange {
        if unfinishedText.isEmpty {
            return NSRange(location: NSNotFound, length: 0)
        }
        return NSRange(location: 0, length: unfinishedText.utf16.count)
    }

    func selectedRange() -> NSRange {
        return NSRange(location: 0, length: 0)
    }

    func validAttributesForMarkedText() -> [NSAttributedString.Key] {
        return []
    }

    func attributedSubstring(forProposedRange range: NSRange, actualRange: NSRangePointer?) -> NSAttributedString? {
        return nil
    }

    func characterIndex(for point: NSPoint) -> Int {
        return 0
    }

    /// Where macOS puts the list of choices for Japanese and similar languages.
    func firstRect(forCharacterRange range: NSRange, actualRange: NSRangePointer?) -> NSRect {
        guard let window, let cursor = screen.cursor else {
            return .zero
        }
        let place = makeDrawing().place(column: cursor.column, row: cursor.row)
        return window.convertToScreen(convert(place, to: nil))
    }

    // MARK: Copy and paste

    @objc func copy(_ sender: Any?) {
        guard let text = engine?.selectedText() else {
            return
        }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    @objc func paste(_ sender: Any?) {
        guard let text = NSPasteboard.general.string(forType: .string) else {
            return
        }
        if session?.paste(text, isAllowedToRunCommands: false) == .needsPermission {
            onRiskyPaste?(text)
        }
    }

    override func selectAll(_ sender: Any?) {
        engine?.selectAll()
    }

    // MARK: Mouse

    /// The first click on a window in the background only brings it to the front.
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool {
        return false
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas {
            removeTrackingArea(area)
        }
        let options: NSTrackingArea.Options = [.mouseMoved, .activeInKeyWindow, .inVisibleRect]
        addTrackingArea(NSTrackingArea(rect: .zero, options: options, owner: self))
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .iBeam)
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        // Shift always selects text, also in programs that want the clicks themselves.
        if isProgramUsingMouse && !event.modifierFlags.contains(.shift) {
            pressedButton = .left
            report(event, action: .press, button: .left)
            return
        }
        isSelecting = true
        engine?.startSelection(at: point(of: event), repeatIntervalSeconds: NSEvent.doubleClickInterval)
    }

    override func mouseDragged(with event: NSEvent) {
        if !isSelecting {
            report(event, action: .move, button: pressedButton)
            return
        }
        lastDragPoint = point(of: event)
        let isBlock = event.modifierFlags.contains(.option)
        let shouldScroll = engine?.moveSelection(to: lastDragPoint, isBlock: isBlock) == true
        if !shouldScroll {
            selectionScrolling?.invalidate()
            selectionScrolling = nil
        } else if selectionScrolling == nil {
            startScrollingSelection(isBlock: isBlock)
        }
    }

    override func mouseUp(with event: NSEvent) {
        if isSelecting {
            stopSelecting()
        } else {
            report(event, action: .release, button: .left)
            pressedButton = nil
        }
    }

    override func mouseMoved(with event: NSEvent) {
        report(event, action: .move, button: nil)
    }

    override func otherMouseDown(with event: NSEvent) {
        pressedButton = .middle
        report(event, action: .press, button: .middle)
    }

    override func otherMouseUp(with event: NSEvent) {
        report(event, action: .release, button: .middle)
        pressedButton = nil
    }

    /// Keeps scrolling while the mouse is held still above or below the terminal.
    private func startScrollingSelection(isBlock: Bool) {
        let timer = Timer(timeInterval: Self.secondsBetweenSelectionScrolls, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.engine?.scrollSelection(at: self.lastDragPoint, isBlock: isBlock)
            }
        }
        // The usual mode does not run timers while a mouse button is held down.
        RunLoop.main.add(timer, forMode: .common)
        selectionScrolling = timer
    }

    private func stopSelecting() {
        selectionScrolling?.invalidate()
        selectionScrolling = nil
        if isSelecting {
            isSelecting = false
            engine?.endSelection()
        }
    }

    override func scrollWheel(with event: NSEvent) {
        guard let engine else {
            return
        }
        // A mouse wheel counts in rows. A trackpad counts in points.
        let rowHeight = event.hasPreciseScrollingDeltas ? fonts.cellSize.height : 1
        if event.phase == .began {
            unusedScrollDistance = 0
        }
        unusedScrollDistance += event.scrollingDeltaY / rowHeight
        let rowCount = Int(unusedScrollDistance)
        if rowCount == 0 {
            return
        }
        unusedScrollDistance -= Double(rowCount)

        if isProgramUsingMouse && !event.modifierFlags.contains(.shift) {
            for _ in 0..<abs(rowCount) {
                report(event, action: .press, button: rowCount > 0 ? .wheelUp : .wheelDown)
            }
        } else if engine.usesWheelAsArrows {
            pressArrow(isUp: rowCount > 0, times: abs(rowCount))
        } else {
            engine.scroll(by: -rowCount)
        }
    }

    private func pressArrow(isUp: Bool, times: Int) {
        guard let engine else {
            return
        }
        let upKey: UInt16 = 126
        let downKey: UInt16 = 125
        let keyPress = TerminalKeyPress(
            keyCode: isUp ? upKey : downKey, text: "", plainText: "", modifiers: [], isRepeat: false
        )
        let bytes = engine.bytes(for: keyPress)
        for _ in 0..<times {
            session?.send(bytes)
        }
    }

    private var isProgramUsingMouse: Bool { return engine?.isTrackingMouse == true }

    private func report(_ event: NSEvent, action: TerminalMouseEvent.Action, button: TerminalMouseEvent.Button?) {
        guard let engine, engine.isTrackingMouse else {
            return
        }
        let mouseEvent = TerminalMouseEvent(
            action: action, button: button, point: point(of: event), modifiers: Self.modifiers(of: event)
        )
        session?.send(engine.bytes(for: mouseEvent, isAnyButtonDown: pressedButton != nil))
    }

    private func point(of event: NSEvent) -> TerminalPoint {
        let place = convert(event.locationInWindow, from: nil)
        return TerminalPoint(
            x: (place.x - Self.margin.width) * TerminalFonts.unitsPerPoint,
            y: (place.y - Self.margin.height) * TerminalFonts.unitsPerPoint
        )
    }
}

extension TerminalScreenView: NSMenuItemValidation {
    func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        if menuItem.action == #selector(copy(_:)) {
            return engine?.selectedText() != nil
        }
        if menuItem.action == #selector(paste(_:)) {
            return NSPasteboard.general.string(forType: .string) != nil
        }
        return true
    }
}

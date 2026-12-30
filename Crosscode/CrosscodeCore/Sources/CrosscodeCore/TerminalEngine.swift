import Foundation
import GhosttyVt

/// Keeps track of what is on a terminal's screen.
///
/// Programs draw in a terminal by mixing special codes into the text they print, such
/// as "move to line 3" or "use red". The Ghostty library understands these codes. This
/// class wraps it, so that the rest of Crosscode never deals with the library itself.
///
/// The shell's output arrives on a background queue while the app draws on the main
/// one, so everything here waits for its turn with a lock.
public final class TerminalEngine: @unchecked Sendable {
    /// Bytes the terminal wants to send to the program, such as the answer to "where is the cursor?".
    public var onReply: (@Sendable (Data) -> Void)?
    /// There may be something new to draw.
    public var onChange: (@Sendable () -> Void)?
    /// The running program chose a new title.
    public var onTitleChange: (@Sendable (String) -> Void)?

    private let lock = NSLock()
    private let terminal: GhosttyTerminal
    private let renderState: GhosttyRenderState
    private let rowReader: GhosttyRenderStateRowIterator
    private let cellReader: GhosttyRenderStateRowCells
    private let keyEncoder: GhosttyKeyEncoder
    private let keyEvent: GhosttyKeyEvent
    private let mouseEncoder: GhosttyMouseEncoder
    private let mouseEvent: GhosttyMouseEvent
    private let selection: GhosttySelectionGesture

    private var geometry: TerminalGeometry
    private var colors: TerminalColors?
    private var lastScreen = TerminalScreen()

    // The library calls back while the lock is held. These keep what it said until the
    // lock is free again, so that the handlers above can safely use the engine.
    private var waitingReply = Data()
    private var waitingTitle: String?

    /// Set while a program asks for no drawing, because it is in the middle of an update.
    private var pauseStart: Date?

    private static let longestPauseSeconds = 1.0
    private static let scrollbackLines = 10_000
    private static let scrollbackBytes = 20_000_000
    private static let encodedInputSize = 256

    public init(geometry: TerminalGeometry) throws {
        var newTerminal: GhosttyTerminal?
        var newRenderState: GhosttyRenderState?
        var newRowReader: GhosttyRenderStateRowIterator?
        var newCellReader: GhosttyRenderStateRowCells?
        var newKeyEncoder: GhosttyKeyEncoder?
        var newKeyEvent: GhosttyKeyEvent?
        var newMouseEncoder: GhosttyMouseEncoder?
        var newMouseEvent: GhosttyMouseEvent?
        var newSelection: GhosttySelectionGesture?

        _ = ghostty_terminal_new(nil, &newTerminal, UInt16(geometry.columns), UInt16(geometry.rows))
        _ = ghostty_render_state_new(nil, &newRenderState)
        _ = ghostty_render_state_row_iterator_new(nil, &newRowReader)
        _ = ghostty_render_state_row_cells_new(nil, &newCellReader)
        _ = ghostty_key_encoder_new(nil, &newKeyEncoder)
        _ = ghostty_key_event_new(nil, &newKeyEvent)
        _ = ghostty_mouse_encoder_new(nil, &newMouseEncoder)
        _ = ghostty_mouse_event_new(nil, &newMouseEvent)
        _ = ghostty_selection_gesture_new(nil, &newSelection)

        guard let newTerminal, let newRenderState, let newRowReader, let newCellReader, let newKeyEncoder,
              let newKeyEvent, let newMouseEncoder, let newMouseEvent, let newSelection else {
            // The library only fails here when the Mac is out of memory.
            throw CrosscodeError("Could not start the terminal. The Mac may be low on memory.")
        }
        terminal = newTerminal
        renderState = newRenderState
        rowReader = newRowReader
        cellReader = newCellReader
        keyEncoder = newKeyEncoder
        keyEvent = newKeyEvent
        mouseEncoder = newMouseEncoder
        mouseEvent = newMouseEvent
        selection = newSelection
        self.geometry = geometry

        setUpTerminal()
    }

    deinit {
        ghostty_selection_gesture_free(selection, terminal)
        ghostty_mouse_event_free(mouseEvent)
        ghostty_mouse_encoder_free(mouseEncoder)
        ghostty_key_event_free(keyEvent)
        ghostty_key_encoder_free(keyEncoder)
        ghostty_render_state_row_cells_free(cellReader)
        ghostty_render_state_row_iterator_free(rowReader)
        ghostty_render_state_free(renderState)
        ghostty_terminal_free(terminal)
    }

    private func setUpTerminal() {
        var lines = TerminalEngine.scrollbackLines
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_LINES, &lines)
        // Without this the library keeps only about one page of lines.
        var bytes = TerminalEngine.scrollbackBytes
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SCROLLBACK_MAX_BYTES, &bytes)
        ghostty_terminal_resize(
            terminal, UInt16(geometry.columns), UInt16(geometry.rows),
            UInt32(geometry.cellWidth), UInt32(geometry.cellHeight)
        )
        setMouseSize()

        // The library's callbacks are plain C functions, which cannot remember anything.
        // It hands this pointer back to them, so they can find this object again.
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_USERDATA, Unmanaged.passUnretained(self).toOpaque())

        let onReply: GhosttyTerminalWritePtyFn = { _, owner, bytes, count in
            guard let bytes else { return }
            TerminalEngine.find(owner)?.waitingReply.append(bytes, count: count)
        }
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_WRITE_PTY, unsafeBitCast(onReply, to: UnsafeRawPointer.self))

        let onTitle: GhosttyTerminalTitleChangedFn = { _, owner in
            let engine = TerminalEngine.find(owner)
            engine?.waitingTitle = engine?.readTitle()
        }
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_TITLE_CHANGED, unsafeBitCast(onTitle, to: UnsafeRawPointer.self))

        let onPause: GhosttyTerminalRenderHoldFn = { _, owner, isPaused in
            TerminalEngine.find(owner)?.pauseDrawing(isPaused)
        }
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_RENDER_HOLD, unsafeBitCast(onPause, to: UnsafeRawPointer.self))

        let onSize: GhosttyTerminalSizeFn = { _, owner, size in
            guard let geometry = TerminalEngine.find(owner)?.geometry, let size else { return false }
            size.pointee.columns = UInt16(geometry.columns)
            size.pointee.rows = UInt16(geometry.rows)
            size.pointee.cell_width = UInt32(geometry.cellWidth)
            size.pointee.cell_height = UInt32(geometry.cellHeight)
            return true
        }
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SIZE, unsafeBitCast(onSize, to: UnsafeRawPointer.self))

        let onColorScheme: GhosttyTerminalColorSchemeFn = { _, owner, scheme in
            guard let colors = TerminalEngine.find(owner)?.colors, let scheme else { return false }
            scheme.pointee = colors.isDark ? GHOSTTY_COLOR_SCHEME_DARK : GHOSTTY_COLOR_SCHEME_LIGHT
            return true
        }
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_COLOR_SCHEME, unsafeBitCast(onColorScheme, to: UnsafeRawPointer.self))
    }

    private static func find(_ owner: UnsafeMutableRawPointer?) -> TerminalEngine? {
        guard let owner else {
            return nil
        }
        return Unmanaged<TerminalEngine>.fromOpaque(owner).takeUnretainedValue()
    }

    /// Does something with the library while nothing else can, and then passes on what it said.
    private func withLibrary<Result>(_ work: () -> Result) -> Result {
        lock.lock()
        let result = work()
        let reply = waitingReply
        let title = waitingTitle
        waitingReply = Data()
        waitingTitle = nil
        lock.unlock()

        if !reply.isEmpty {
            onReply?(reply)
        }
        if let title {
            onTitleChange?(title)
        }
        return result
    }

    // MARK: Output from the shell

    public func receive(_ output: Data) {
        withLibrary {
            output.withUnsafeBytes { bytes in
                ghostty_terminal_vt_write(terminal, bytes.bindMemory(to: UInt8.self).baseAddress, bytes.count)
            }
        }
        onChange?()
    }

    private func readTitle() -> String {
        var title = GhosttyString()
        if ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_TITLE, &title) != GHOSTTY_SUCCESS {
            return ""
        }
        return String(decoding: UnsafeBufferPointer(start: title.ptr, count: title.len), as: UTF8.self)
    }

    private func pauseDrawing(_ isPaused: Bool) {
        if !isPaused {
            pauseStart = nil
            return
        }
        pauseStart = Date()
        // A program that stops halfway must not leave the terminal frozen.
        DispatchQueue.global().asyncAfter(deadline: .now() + TerminalEngine.longestPauseSeconds) { [weak self] in
            self?.onChange?()
        }
    }

    // MARK: Size and colors

    public func resize(to newGeometry: TerminalGeometry) {
        withLibrary {
            if newGeometry == geometry {
                return
            }
            geometry = newGeometry
            ghostty_terminal_resize(
                terminal, UInt16(newGeometry.columns), UInt16(newGeometry.rows),
                UInt32(newGeometry.cellWidth), UInt32(newGeometry.cellHeight)
            )
            setMouseSize()
        }
        onChange?()
    }

    private func setMouseSize() {
        var size = GhosttyMouseEncoderSize()
        size.size = MemoryLayout<GhosttyMouseEncoderSize>.size
        size.screen_width = UInt32(geometry.columns * geometry.cellWidth)
        size.screen_height = UInt32(geometry.rows * geometry.cellHeight)
        size.cell_width = UInt32(geometry.cellWidth)
        size.cell_height = UInt32(geometry.cellHeight)
        ghostty_mouse_encoder_set(mouseEncoder, GHOSTTY_MOUSE_ENCODER_OPT_SIZE, &size)
        // The mouse sends many moves inside one cell. Programs only want to hear about new cells.
        var skipsSameCell = true
        ghostty_mouse_encoder_set(mouseEncoder, GHOSTTY_MOUSE_ENCODER_OPT_TRACK_LAST_CELL, &skipsSameCell)
    }

    public func setColors(_ newColors: TerminalColors) {
        withLibrary {
            if newColors == colors {
                return
            }
            colors = newColors
            var text = TerminalEngine.libraryColor(newColors.text)
            var background = TerminalEngine.libraryColor(newColors.background)
            ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_COLOR_FOREGROUND, &text)
            ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_COLOR_BACKGROUND, &background)

            // Setting nothing brings back the standard list of 256 colors. Only the first
            // sixteen have names. The rest are the same in every terminal.
            ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_COLOR_PALETTE, nil)
            var palette = [GhosttyColorRgb](repeating: GhosttyColorRgb(), count: 256)
            if ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_COLOR_PALETTE, &palette) != GHOSTTY_SUCCESS {
                return
            }
            for (index, color) in newColors.named.enumerated() {
                palette[index] = TerminalEngine.libraryColor(color)
            }
            ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_COLOR_PALETTE, &palette)
        }
        onChange?()
    }

    private static func libraryColor(_ color: TerminalColor) -> GhosttyColorRgb {
        return GhosttyColorRgb(r: color.red, g: color.green, b: color.blue)
    }

    private static func appColor(_ color: GhosttyColorRgb) -> TerminalColor {
        return TerminalColor(red: color.r, green: color.g, blue: color.b)
    }

    // MARK: Reading the screen

    /// What to draw now. Only the rows that changed are read again.
    public func screen() -> TerminalScreen {
        return withLibrary {
            if let pauseStart, Date().timeIntervalSince(pauseStart) < TerminalEngine.longestPauseSeconds {
                return lastScreen
            }
            if ghostty_render_state_update(renderState, terminal) != GHOSTTY_SUCCESS {
                // Out of memory. Keep showing what was there.
                return lastScreen
            }
            readChangedRows()
            lastScreen.cursor = readCursor()

            var scrollbar = GhosttyTerminalScrollbar()
            if ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_SCROLLBAR, &scrollbar) == GHOSTTY_SUCCESS {
                lastScreen.totalRowCount = Int(scrollbar.total)
                lastScreen.rowsAbove = Int(scrollbar.offset)
            }
            ghostty_render_state_clean(renderState)
            return lastScreen
        }
    }

    private func readChangedRows() {
        var screenColors = GhosttyRenderStateColors()
        screenColors.size = MemoryLayout<GhosttyRenderStateColors>.size
        ghostty_render_state_get(renderState, GHOSTTY_RENDER_STATE_DATA_COLORS, &screenColors)
        let text = TerminalEngine.appColor(screenColors.foreground)
        let background = TerminalEngine.appColor(screenColors.background)

        if lastScreen.rows.count != geometry.rows {
            lastScreen.rows = Array(repeating: TerminalRow(), count: geometry.rows)
        }
        var reader: GhosttyRenderStateRowIterator? = rowReader
        ghostty_render_state_get(renderState, GHOSTTY_RENDER_STATE_DATA_ROW_ITERATOR, &reader)
        var rowNumber: UInt16 = 0
        while ghostty_render_state_row_iterator_next_dirty(rowReader, &rowNumber) {
            if Int(rowNumber) < lastScreen.rows.count {
                lastScreen.rows[Int(rowNumber)] = readRow(text: text, background: background)
            }
        }
    }

    private func readRow(text: TerminalColor, background: TerminalColor) -> TerminalRow {
        var row = TerminalRow()
        var selected = GhosttyRenderStateRowSelection()
        selected.size = MemoryLayout<GhosttyRenderStateRowSelection>.size
        if ghostty_render_state_row_get(rowReader, GHOSTTY_RENDER_STATE_ROW_DATA_SELECTION, &selected) == GHOSTTY_SUCCESS {
            row.selectedColumns = Int(selected.start_x)...Int(selected.end_x)
        }

        var reader: GhosttyRenderStateRowCells? = cellReader
        ghostty_render_state_row_get(rowReader, GHOSTTY_RENDER_STATE_ROW_DATA_CELLS, &reader)
        var column = 0
        while ghostty_render_state_row_cells_next(cellReader) {
            if let cell = readCell(column: column, text: text, background: background) {
                row.cells.append(cell)
            }
            column += 1
        }
        return row
    }

    /// Returns nothing when there is nothing to draw in this cell.
    private func readCell(column: Int, text: TerminalColor, background: TerminalColor) -> TerminalCell? {
        var cell: GhosttyCell = 0
        ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_RAW, &cell)
        var width = GHOSTTY_CELL_WIDE_NARROW
        ghostty_cell_get(cell, GHOSTTY_CELL_DATA_WIDE, &width)
        if width == GHOSTTY_CELL_WIDE_SPACER_TAIL {
            // The second half of the wide character before it.
            return nil
        }

        let style = readStyle(text: text, background: background)
        let content = readText(of: cell)
        let hasLine = style.style.isUnderlined || style.style.isStruckThrough
        let isBlank = content.isEmpty || content == " "
        if isBlank && style.style.background == nil && !hasLine {
            return nil
        }
        return TerminalCell(
            column: column,
            columnCount: width == GHOSTTY_CELL_WIDE_WIDE ? 2 : 1,
            text: style.isHidden || isBlank ? "" : content,
            style: style.style
        )
    }

    private func readText(of cell: GhosttyCell) -> String {
        var codePoint: UInt32 = 0
        ghostty_cell_get(cell, GHOSTTY_CELL_DATA_CODEPOINT, &codePoint)
        guard codePoint != 0, let firstScalar = Unicode.Scalar(codePoint) else {
            return ""
        }
        var tag = GHOSTTY_CELL_CONTENT_CODEPOINT
        ghostty_cell_get(cell, GHOSTTY_CELL_DATA_CONTENT_TAG, &tag)
        if tag != GHOSTTY_CELL_CONTENT_CODEPOINT_GRAPHEME {
            return String(firstScalar)
        }

        // A character built from several parts, such as a letter with an accent or a flag.
        var count: UInt32 = 0
        ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_LEN, &count)
        var parts = [UInt32](repeating: 0, count: Int(count))
        parts.withUnsafeMutableBufferPointer { memory in
            var buffer = GhosttyCodepointBuffer(ptr: memory.baseAddress, cap: memory.count, len: 0)
            ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_GRAPHEMES_BUF, &buffer)
        }
        var characters = String.UnicodeScalarView()
        for part in parts {
            if let scalar = Unicode.Scalar(part) {
                characters.append(scalar)
            }
        }
        return String(characters)
    }

    private func readStyle(text: TerminalColor, background: TerminalColor) -> (style: TerminalTextStyle, isHidden: Bool) {
        var style = TerminalTextStyle(color: text)
        var color = GhosttyColorRgb()
        // This one also covers cells that a program filled with a color without any text.
        if ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_BG_COLOR, &color) == GHOSTTY_SUCCESS {
            style.background = TerminalEngine.appColor(color)
        }

        var hasStyle = false
        ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_HAS_STYLING, &hasStyle)
        if !hasStyle {
            return (style, false)
        }
        if ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_FG_COLOR, &color) == GHOSTTY_SUCCESS {
            style.color = TerminalEngine.appColor(color)
        }

        var details = GhosttyStyle()
        ghostty_render_state_row_cells_get(cellReader, GHOSTTY_RENDER_STATE_ROW_CELLS_DATA_STYLE, &details)
        let flags = StyleFlags(rawValue: details.flags)
        style.isBold = flags.contains(.bold)
        style.isItalic = flags.contains(.italic)
        style.isFaint = flags.contains(.faint)
        style.isStruckThrough = flags.contains(.strikethrough)
        // The library knows several kinds of underlines. All are drawn as a plain line.
        style.isUnderlined = !flags.isDisjoint(with: .anyUnderline)
        if flags.contains(.inverse) {
            let originalColor = style.color
            style.color = style.background ?? background
            style.background = originalColor
        }
        return (style, flags.contains(.hidden))
    }

    /// The library's header has these too, in a form that Swift cannot use.
    private struct StyleFlags: OptionSet {
        let rawValue: UInt16
        static let bold = StyleFlags(rawValue: 1)
        static let italic = StyleFlags(rawValue: 2)
        static let faint = StyleFlags(rawValue: 4)
        static let inverse = StyleFlags(rawValue: 16)
        static let hidden = StyleFlags(rawValue: 32)
        static let strikethrough = StyleFlags(rawValue: 64)
        static let anyUnderline = StyleFlags(rawValue: 0x700)
    }

    private func readCursor() -> TerminalCursor? {
        var cursor = GhosttyRenderStateCursor()
        cursor.size = MemoryLayout<GhosttyRenderStateCursor>.size
        ghostty_render_state_get(renderState, GHOSTTY_RENDER_STATE_DATA_CURSOR, &cursor)
        if !cursor.visible || !cursor.viewport_has_value {
            return nil
        }
        var shape = TerminalCursor.Shape.block
        if cursor.visual_style == GHOSTTY_CURSOR_STYLE_BAR {
            shape = .bar
        } else if cursor.visual_style == GHOSTTY_CURSOR_STYLE_UNDERLINE {
            shape = .underline
        }
        return TerminalCursor(column: Int(cursor.viewport_x), row: Int(cursor.viewport_y), shape: shape)
    }

    // MARK: Scrolling

    /// Moves toward older lines when `rowCount` is below zero.
    public func scroll(by rowCount: Int) {
        var target = GhosttyTerminalScrollViewport()
        target.tag = GHOSTTY_TERMINAL_SCROLL_VIEWPORT_DELTA
        target.value.delta = rowCount
        withLibrary { _ = ghostty_terminal_scroll_viewport(terminal, target) }
        onChange?()
    }

    public func scrollToBottom() {
        var target = GhosttyTerminalScrollViewport()
        target.tag = GHOSTTY_TERMINAL_SCROLL_VIEWPORT_BOTTOM
        withLibrary { _ = ghostty_terminal_scroll_viewport(terminal, target) }
        onChange?()
    }

    /// Removes everything except the line with the cursor. A program that uses the whole
    /// screen draws it itself, so its screen is left alone.
    public func clear() {
        if isFullScreenProgram {
            return
        }
        // Erase the lines that scrolled away. Then remove the lines above the cursor, which
        // moves the cursor's own line to the top.
        let cursorRow = withLibrary { () -> Int in
            var row: UInt16 = 0
            ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_CURSOR_Y, &row)
            return Int(row)
        }
        var codes = "\u{1b}[3J"
        if cursorRow > 0 {
            codes += "\u{1b}7\u{1b}[H\u{1b}[\(cursorRow)M\u{1b}8\u{1b}[\(cursorRow)A"
        }
        receive(Data(codes.utf8))
        scrollToBottom()
    }

    // MARK: Modes that programs turn on

    /// Whether a program such as an editor has taken over the whole screen.
    public var isFullScreenProgram: Bool {
        return withLibrary {
            var kind = GHOSTTY_TERMINAL_SCREEN_PRIMARY
            ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_ACTIVE_SCREEN, &kind)
            return kind == GHOSTTY_TERMINAL_SCREEN_ALTERNATE
        }
    }

    /// Whether the program wants to hear about clicks itself.
    public var isTrackingMouse: Bool {
        return withLibrary {
            var isTracking = false
            ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_MOUSE_TRACKING, &isTracking)
            return isTracking
        }
    }

    /// Whether the scroll wheel should press the arrow keys, for programs such as `less`.
    public var usesWheelAsArrows: Bool {
        let alternateScroll: UInt16 = 1007
        return isFullScreenProgram && isOn(alternateScroll)
    }

    private func isOn(_ modeNumber: UInt16) -> Bool {
        return withLibrary {
            var mode = GhosttyTerminalModeConfig()
            mode.mode = ghostty_mode_new(modeNumber, false)
            ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_MODE, &mode)
            return mode.value
        }
    }

    // MARK: Keyboard and mouse

    /// The bytes that this key press sends to the program. Empty when it sends nothing.
    public func bytes(for press: TerminalKeyPress) -> Data {
        return withLibrary {
            ghostty_key_encoder_set_from_terminal(keyEncoder, terminal)
            ghostty_key_event_set_action(keyEvent, press.isRepeat ? GHOSTTY_KEY_ACTION_REPEAT : GHOSTTY_KEY_ACTION_PRESS)
            ghostty_key_event_set_key(keyEvent, TerminalKeys.key(for: press.keyCode))
            ghostty_key_event_set_mods(keyEvent, TerminalEngine.libraryModifiers(press.modifiers))

            // Shift and Option have already done their work when they changed what was typed.
            var usedModifiers: TerminalModifiers = []
            if !press.text.isEmpty && press.text != press.plainText {
                usedModifiers = press.modifiers.intersection([.shift, .option])
            }
            ghostty_key_event_set_consumed_mods(keyEvent, TerminalEngine.libraryModifiers(usedModifiers))
            let plainScalar = press.plainText.unicodeScalars.first?.value ?? 0
            ghostty_key_event_set_unshifted_codepoint(keyEvent, plainScalar)

            // The library does not copy the text, so it has to stay in place until the end.
            let text = Array(press.text.utf8)
            return text.withUnsafeBufferPointer { letters in
                ghostty_key_event_set_utf8(keyEvent, GhosttyString(ptr: letters.baseAddress, len: letters.count))
                defer { ghostty_key_event_set_utf8(keyEvent, GhosttyString()) }

                var buffer = [CChar](repeating: 0, count: TerminalEngine.encodedInputSize)
                var count = 0
                let result = ghostty_key_encoder_encode(keyEncoder, keyEvent, &buffer, buffer.count, &count)
                if result != GHOSTTY_SUCCESS {
                    return Data()
                }
                return Data(buffer[0..<count].map { UInt8(bitPattern: $0) })
            }
        }
    }

    /// The bytes that tell the program about the mouse. Empty when it does not want to know.
    public func bytes(for event: TerminalMouseEvent, isAnyButtonDown: Bool) -> Data {
        return withLibrary {
            ghostty_mouse_encoder_set_from_terminal(mouseEncoder, terminal)
            var isButtonDown = isAnyButtonDown
            ghostty_mouse_encoder_set(mouseEncoder, GHOSTTY_MOUSE_ENCODER_OPT_ANY_BUTTON_PRESSED, &isButtonDown)

            switch event.action {
            case .press: ghostty_mouse_event_set_action(mouseEvent, GHOSTTY_MOUSE_ACTION_PRESS)
            case .release: ghostty_mouse_event_set_action(mouseEvent, GHOSTTY_MOUSE_ACTION_RELEASE)
            case .move: ghostty_mouse_event_set_action(mouseEvent, GHOSTTY_MOUSE_ACTION_MOTION)
            }
            switch event.button {
            case .left: ghostty_mouse_event_set_button(mouseEvent, GHOSTTY_MOUSE_BUTTON_LEFT)
            case .right: ghostty_mouse_event_set_button(mouseEvent, GHOSTTY_MOUSE_BUTTON_RIGHT)
            case .middle: ghostty_mouse_event_set_button(mouseEvent, GHOSTTY_MOUSE_BUTTON_MIDDLE)
            // Terminals treat the two directions of the wheel as buttons four and five.
            case .wheelUp: ghostty_mouse_event_set_button(mouseEvent, GHOSTTY_MOUSE_BUTTON_FOUR)
            case .wheelDown: ghostty_mouse_event_set_button(mouseEvent, GHOSTTY_MOUSE_BUTTON_FIVE)
            case nil: ghostty_mouse_event_clear_button(mouseEvent)
            }
            ghostty_mouse_event_set_mods(mouseEvent, TerminalEngine.libraryModifiers(event.modifiers))
            let position = GhosttyMousePosition(x: Float(event.point.x), y: Float(event.point.y))
            ghostty_mouse_event_set_position(mouseEvent, position)

            var buffer = [UInt8](repeating: 0, count: TerminalEngine.encodedInputSize)
            var count = 0
            let result = ghostty_mouse_encoder_encode(mouseEncoder, mouseEvent, &buffer, buffer.count, &count)
            if result != GHOSTTY_SUCCESS {
                return Data()
            }
            return Data(buffer[0..<count])
        }
    }

    /// Some editors save files or dim themselves when the terminal loses the keyboard.
    public func bytesForFocus(isFocused: Bool) -> Data {
        let focusReports: UInt16 = 1004
        if !isOn(focusReports) {
            return Data()
        }
        return Data((isFocused ? "\u{1b}[I" : "\u{1b}[O").utf8)
    }

    private static func libraryModifiers(_ modifiers: TerminalModifiers) -> GhosttyMods {
        var result: Int32 = 0
        if modifiers.contains(.shift) {
            result |= GHOSTTY_MODS_SHIFT
        }
        if modifiers.contains(.control) {
            result |= GHOSTTY_MODS_CTRL
        }
        if modifiers.contains(.option) {
            result |= GHOSTTY_MODS_ALT
        }
        if modifiers.contains(.command) {
            result |= GHOSTTY_MODS_SUPER
        }
        return GhosttyMods(result)
    }

    // MARK: Pasting

    public enum PasteResult: Sendable {
        case pasted
        /// The text would run commands right away. Ask the user first.
        case needsPermission
        case failed
    }

    public func paste(_ text: String, isAllowedToRunCommands: Bool) -> PasteResult {
        let bytes = Array(text.utf8)
        return withLibrary {
            let isSafe = bytes.withUnsafeBufferPointer { memory in
                memory.withMemoryRebound(to: CChar.self) { ghostty_paste_is_safe($0.baseAddress, $0.count) }
            }
            let bracketedPaste: UInt16 = 2004
            var mode = GhosttyTerminalModeConfig()
            mode.mode = ghostty_mode_new(bracketedPaste, false)
            ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_MODE, &mode)
            // With this mode on, the program knows the text is pasted and does not run it.
            let endOfPaste = "\u{1b}[201~"
            let canEscape = text.contains(endOfPaste)
            let runsCommands = !isSafe && (!mode.value || canEscape)
            if runsCommands && !isAllowedToRunCommands {
                return .needsPermission
            }

            var source = bytes.map { CChar(bitPattern: $0) }
            let roomForMarkers = 64
            var output = [UInt8](repeating: 0, count: source.count + roomForMarkers)
            var count = 0
            let result = ghostty_paste_encode(&source, source.count, mode.value, &output, output.count, &count)
            if result != GHOSTTY_SUCCESS {
                return .failed
            }
            waitingReply.append(contentsOf: output[0..<count])
            return .pasted
        }
    }

    // MARK: Selecting text

    /// Starts selecting. A second quick click selects a word, and a third a whole line.
    public func startSelection(at point: TerminalPoint, repeatIntervalSeconds: Double) {
        withLibrary {
            clearSelectionNow()
            var event: GhosttySelectionGestureEvent?
            ghostty_selection_gesture_event_new(nil, &event, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_PRESS)
            defer { ghostty_selection_gesture_event_free(event) }

            guard setPlace(point, on: event) else {
                return
            }
            var time = DispatchTime.now().uptimeNanoseconds
            ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_TIME_NS, &time)
            let nanosecondsPerSecond = 1_000_000_000.0
            var interval = UInt64(repeatIntervalSeconds * nanosecondsPerSecond)
            ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REPEAT_INTERVAL_NS, &interval)
            var distance = Double(geometry.cellWidth)
            ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REPEAT_DISTANCE, &distance)
            apply(event)
        }
        onChange?()
    }

    /// Returns true when the mouse is past the top or bottom, so the text should scroll
    /// for as long as it stays there. See `scrollSelection`.
    public func moveSelection(to point: TerminalPoint, isBlock: Bool) -> Bool {
        let shouldScroll = withLibrary { () -> Bool in
            var event: GhosttySelectionGestureEvent?
            ghostty_selection_gesture_event_new(nil, &event, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_DRAG)
            defer { ghostty_selection_gesture_event_free(event) }

            guard setPlace(point, on: event) else {
                return false
            }
            setDragDetails(isBlock: isBlock, on: event)
            apply(event)

            var direction = GHOSTTY_SELECTION_GESTURE_AUTOSCROLL_NONE
            ghostty_selection_gesture_get(selection, terminal, GHOSTTY_SELECTION_GESTURE_DATA_AUTOSCROLL, &direction)
            return direction != GHOSTTY_SELECTION_GESTURE_AUTOSCROLL_NONE
        }
        onChange?()
        return shouldScroll
    }

    /// Scrolls one row and selects it too.
    public func scrollSelection(at point: TerminalPoint, isBlock: Bool) {
        withLibrary {
            var event: GhosttySelectionGestureEvent?
            ghostty_selection_gesture_event_new(nil, &event, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_AUTOSCROLL_TICK)
            defer { ghostty_selection_gesture_event_free(event) }

            var cell = cellPosition(of: point)
            ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_VIEWPORT, &cell)
            var position = GhosttySurfacePosition(x: point.x, y: point.y)
            ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_POSITION, &position)
            setDragDetails(isBlock: isBlock, on: event)
            apply(event)
        }
        onChange?()
    }

    public func endSelection() {
        withLibrary {
            var event: GhosttySelectionGestureEvent?
            ghostty_selection_gesture_event_new(nil, &event, GHOSTTY_SELECTION_GESTURE_EVENT_TYPE_RELEASE)
            defer { ghostty_selection_gesture_event_free(event) }
            ghostty_selection_gesture_event(selection, terminal, event, nil)
        }
    }

    public func selectAll() {
        withLibrary {
            var everything = GhosttySelection()
            if ghostty_terminal_select_all(terminal, &everything) == GHOSTTY_SUCCESS {
                ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SELECTION, &everything)
            }
        }
        onChange?()
    }

    public func clearSelection() {
        withLibrary { clearSelectionNow() }
        onChange?()
    }

    /// Nothing when no text is selected. A long line that the terminal had to break
    /// comes back as one line.
    public func selectedText() -> String? {
        return withLibrary {
            var selected = GhosttySelection()
            if ghostty_terminal_get(terminal, GHOSTTY_TERMINAL_DATA_SELECTION, &selected) != GHOSTTY_SUCCESS {
                return nil
            }
            var formatter: GhosttyFormatter?
            ghostty_formatter_terminal_new(nil, &formatter, terminal)
            guard let formatter else {
                return nil
            }
            defer { ghostty_formatter_free(formatter) }
            var joinsLines = true
            ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_UNWRAP, &joinsLines)
            ghostty_formatter_set(formatter, GHOSTTY_FORMATTER_OPT_SELECTION, &selected)

            var text: UnsafeMutablePointer<UInt8>?
            var count = 0
            if ghostty_formatter_format_alloc(formatter, nil, &text, &count) != GHOSTTY_SUCCESS {
                return nil
            }
            guard let text, count > 0 else {
                return nil
            }
            defer { ghostty_free(nil, text, count) }
            return String(decoding: UnsafeBufferPointer(start: text, count: count), as: UTF8.self)
        }
    }

    private func clearSelectionNow() {
        ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SELECTION, nil)
    }

    private func apply(_ event: GhosttySelectionGestureEvent?) {
        var selected = GhosttySelection()
        let result = ghostty_selection_gesture_event(selection, terminal, event, &selected)
        if result == GHOSTTY_SUCCESS {
            ghostty_terminal_set(terminal, GHOSTTY_TERMINAL_OPT_SELECTION, &selected)
        }
    }

    /// Returns false when there is no text cell at this point.
    private func setPlace(_ point: TerminalPoint, on event: GhosttySelectionGestureEvent?) -> Bool {
        var cell = GhosttyPoint()
        cell.tag = GHOSTTY_POINT_TAG_VIEWPORT
        cell.value.coordinate = cellPosition(of: point)
        var reference = GhosttyGridRef()
        if ghostty_terminal_grid_ref(terminal, cell, &reference) != GHOSTTY_SUCCESS {
            return false
        }
        ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_REF, &reference)
        var position = GhosttySurfacePosition(x: point.x, y: point.y)
        ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_POSITION, &position)
        return true
    }

    private func setDragDetails(isBlock: Bool, on event: GhosttySelectionGestureEvent?) {
        var size = GhosttySelectionGestureGeometry()
        size.columns = UInt32(geometry.columns)
        size.cell_width = UInt32(geometry.cellWidth)
        size.screen_height = UInt32(geometry.rows * geometry.cellHeight)
        ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_GEOMETRY, &size)
        var isRectangle = isBlock
        ghostty_selection_gesture_event_set(event, GHOSTTY_SELECTION_GESTURE_EVENT_OPT_RECTANGLE, &isRectangle)
    }

    /// The nearest cell, also when the mouse is outside the terminal.
    private func cellPosition(of point: TerminalPoint) -> GhosttyPointCoordinate {
        let lastColumn = Double(geometry.columns - 1)
        let lastRow = Double(geometry.rows - 1)
        let column = min(max(point.x / Double(geometry.cellWidth), 0), lastColumn)
        let row = min(max(point.y / Double(geometry.cellHeight), 0), lastRow)
        return GhosttyPointCoordinate(x: UInt16(column), y: UInt32(row))
    }
}

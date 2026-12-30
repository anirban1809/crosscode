import Foundation
import Testing
@testable import CrosscodeCore

/// Keeps what the engine sends back to the program.
final class ReplyRecorder: @unchecked Sendable {
    private let lock = NSLock()
    private var data = Data()

    func add(_ reply: Data) {
        lock.lock()
        data.append(reply)
        lock.unlock()
    }

    var text: String {
        lock.lock()
        defer { lock.unlock() }
        return String(decoding: data, as: UTF8.self)
    }
}

@Suite struct TerminalEngineTests {
    private static let cellWidth = 10
    private static let cellHeight = 20
    private static let red = TerminalColor(red: 200, green: 1, blue: 2)
    private static let ink = TerminalColor(red: 10, green: 11, blue: 12)
    private static let paper = TerminalColor(red: 250, green: 251, blue: 252)

    private func makeEngine(columns: Int = 20, rows: Int = 5) throws -> TerminalEngine {
        let engine = try TerminalEngine(geometry: TerminalGeometry(
            columns: columns, rows: rows, cellWidth: Self.cellWidth, cellHeight: Self.cellHeight
        ))
        var named = Array(repeating: Self.ink, count: 16)
        named[1] = Self.red
        engine.setColors(TerminalColors(text: Self.ink, background: Self.paper, named: named, isDark: false))
        return engine
    }

    private func text(of row: TerminalRow) -> String {
        var line = ""
        for cell in row.cells {
            while line.count < cell.column {
                line += " "
            }
            line += cell.text
        }
        return line
    }

    private func point(column: Int, row: Int) -> TerminalPoint {
        let middle = 0.5
        return TerminalPoint(
            x: (Double(column) + middle) * Double(Self.cellWidth),
            y: (Double(row) + middle) * Double(Self.cellHeight)
        )
    }

    private func key(_ keyCode: UInt16, _ text: String = "", _ modifiers: TerminalModifiers = []) -> TerminalKeyPress {
        return TerminalKeyPress(
            keyCode: keyCode, text: text, plainText: text.lowercased(), modifiers: modifiers, isRepeat: false
        )
    }

    @Test func showsTextAndTheCursor() throws {
        let engine = try makeEngine()
        engine.receive(Data("hello\r\nworld".utf8))
        let screen = engine.screen()

        #expect(screen.rows.count == 5)
        #expect(text(of: screen.rows[0]) == "hello")
        #expect(text(of: screen.rows[1]) == "world")
        #expect(screen.cursor == TerminalCursor(column: 5, row: 1, shape: .block))
    }

    @Test func usesTheThemeAndProgramColors() throws {
        let engine = try makeEngine()
        engine.receive(Data("a\u{1b}[31;1mb\u{1b}[0;7mc\u{1b}[0;38;2;1;2;3md\u{1b}[0;41m \u{1b}[0m".utf8))
        let cells = engine.screen().rows[0].cells

        #expect(cells.count == 5)
        #expect(cells[0].style == TerminalTextStyle(color: Self.ink))
        #expect(cells[1].style.color == Self.red)
        #expect(cells[1].style.isBold)
        #expect(cells[2].style.color == Self.paper)
        #expect(cells[2].style.background == Self.ink)
        #expect(cells[3].style.color == TerminalColor(red: 1, green: 2, blue: 3))
        #expect(cells[4].text == "")
        #expect(cells[4].style.background == Self.red)
    }

    @Test func changingTheThemeRecolorsOldText() throws {
        let engine = try makeEngine()
        engine.receive(Data("a\u{1b}[31mb".utf8))
        _ = engine.screen()
        let blue = TerminalColor(red: 0, green: 0, blue: 255)
        engine.setColors(TerminalColors(
            text: Self.paper, background: Self.ink, named: Array(repeating: blue, count: 16), isDark: true
        ))
        let cells = engine.screen().rows[0].cells
        #expect(cells[0].style.color == Self.paper)
        #expect(cells[1].style.color == blue)
    }

    @Test func keepsWideAndCombinedCharactersTogether() throws {
        let engine = try makeEngine()
        engine.receive(Data("\u{4f60}e\u{301}x".utf8))
        let cells = engine.screen().rows[0].cells

        #expect(cells.map(\.column) == [0, 2, 3])
        #expect(cells.map(\.columnCount) == [2, 1, 1])
        #expect(cells[1].text.unicodeScalars.count == 2)
    }

    @Test func answersQuestionsFromPrograms() throws {
        let engine = try makeEngine()
        let replies = ReplyRecorder()
        engine.onReply = { replies.add($0) }
        engine.receive(Data("ab\u{1b}[6n\u{1b}[c\u{1b}[18t\u{1b}]11;?\u{7}".utf8))

        #expect(replies.text.contains("\u{1b}[1;3R"))
        #expect(replies.text.contains("\u{1b}[?62;22c"))
        #expect(replies.text.contains("\u{1b}[8;5;20t"))
        #expect(replies.text.contains("rgb:fafa/fbfb/fcfc"))
    }

    @Test func reportsTheTitle() throws {
        let engine = try makeEngine()
        let titles = ReplyRecorder()
        engine.onTitleChange = { titles.add(Data($0.utf8)) }
        engine.receive(Data("\u{1b}]0;my program\u{7}".utf8))
        #expect(titles.text == "my program")
    }

    @Test func keepsLinesThatScrolledAway() throws {
        let engine = try makeEngine()
        let lineCount = 3000
        for number in 1...lineCount {
            engine.receive(Data("\(number)\r\n".utf8))
        }
        var screen = engine.screen()
        #expect(screen.totalRowCount == lineCount + 1)
        #expect(screen.rowsAbove == lineCount + 1 - 5)

        engine.scroll(by: -10)
        screen = engine.screen()
        #expect(text(of: screen.rows[0]) == "2987")
        #expect(screen.cursor == nil)

        engine.scrollToBottom()
        #expect(text(of: engine.screen().rows[0]) == "2997")
    }

    @Test func clearKeepsOnlyTheCursorLine() throws {
        let engine = try makeEngine()
        for number in 1...30 {
            engine.receive(Data("\(number)\r\n".utf8))
        }
        engine.receive(Data("prompt> ab".utf8))
        engine.clear()
        let screen = engine.screen()
        #expect(text(of: screen.rows[0]) == "prompt> ab")
        #expect(screen.rows[1].cells.isEmpty)
        #expect(screen.cursor == TerminalCursor(column: 10, row: 0, shape: .block))
        #expect(screen.totalRowCount == 5)
    }

    @Test func breaksLinesAgainAfterAResize() throws {
        let engine = try makeEngine()
        engine.receive(Data("abcdefghij".utf8))
        engine.resize(to: TerminalGeometry(columns: 5, rows: 4, cellWidth: 10, cellHeight: 20))
        let screen = engine.screen()
        #expect(screen.rows.count == 4)
        #expect(text(of: screen.rows[0]) == "abcde")
        #expect(text(of: screen.rows[1]) == "fghij")
    }

    @Test func turnsKeysIntoBytes() throws {
        let engine = try makeEngine()
        let returnKey: UInt16 = 36
        let deleteKey: UInt16 = 51
        let upKey: UInt16 = 126
        let leftKey: UInt16 = 123
        let cKey: UInt16 = 8

        #expect(engine.bytes(for: key(cKey, "c")) == Data("c".utf8))
        #expect(engine.bytes(for: key(cKey, "C", .shift)) == Data("C".utf8))
        #expect(engine.bytes(for: key(cKey, "c", .control)) == Data([3]))
        #expect(engine.bytes(for: key(returnKey)) == Data("\r".utf8))
        #expect(engine.bytes(for: key(deleteKey)) == Data([127]))
        #expect(engine.bytes(for: key(upKey)) == Data("\u{1b}[A".utf8))
        #expect(engine.bytes(for: key(leftKey, "", .option)) == Data("\u{1b}[1;3D".utf8))

        // Option and C types a letter of its own on most keyboards.
        let special = TerminalKeyPress(keyCode: cKey, text: "\u{e7}", plainText: "c", modifiers: .option, isRepeat: false)
        #expect(engine.bytes(for: special) == Data("\u{e7}".utf8))

        // Editors ask for a different form of the arrow keys.
        engine.receive(Data("\u{1b}[?1h".utf8))
        #expect(engine.bytes(for: key(upKey)) == Data("\u{1b}OA".utf8))
    }

    @Test func tellsProgramsAboutTheMouseOnlyWhenTheyAsk() throws {
        let engine = try makeEngine()
        let click = TerminalMouseEvent(action: .press, button: .left, point: point(column: 3, row: 1), modifiers: [])
        #expect(!engine.isTrackingMouse)
        #expect(engine.bytes(for: click, isAnyButtonDown: true).isEmpty)

        engine.receive(Data("\u{1b}[?1000h\u{1b}[?1006h".utf8))
        #expect(engine.isTrackingMouse)
        #expect(engine.bytes(for: click, isAnyButtonDown: true) == Data("\u{1b}[<0;4;2M".utf8))
        let wheel = TerminalMouseEvent(action: .press, button: .wheelUp, point: point(column: 0, row: 0), modifiers: [])
        #expect(engine.bytes(for: wheel, isAnyButtonDown: false) == Data("\u{1b}[<64;1;1M".utf8))
    }

    @Test func selectsByDraggingAndDoubleClicking() throws {
        let engine = try makeEngine()
        engine.receive(Data("one two three\r\nsecond line".utf8))
        _ = engine.screen()

        engine.startSelection(at: TerminalPoint(x: 41, y: 5), repeatIntervalSeconds: 0.5)
        #expect(engine.selectedText() == nil)
        #expect(!engine.moveSelection(to: TerminalPoint(x: 69, y: 5), isBlock: false))
        engine.endSelection()
        #expect(engine.selectedText() == "two")
        #expect(engine.screen().rows[0].selectedColumns == 4...6)

        engine.clearSelection()
        #expect(engine.selectedText() == nil)
        #expect(engine.screen().rows[0].selectedColumns == nil)

        let onThree = point(column: 10, row: 0)
        for _ in 1...2 {
            engine.startSelection(at: onThree, repeatIntervalSeconds: 0.5)
            engine.endSelection()
        }
        #expect(engine.selectedText() == "three")
    }

    @Test func copiesABrokenLineAsOneLine() throws {
        let engine = try makeEngine(columns: 5)
        engine.receive(Data("abcdefgh".utf8))
        engine.selectAll()
        #expect(engine.selectedText() == "abcdefgh")
    }

    @Test func asksBeforePastingCommands() throws {
        let engine = try makeEngine()
        let sent = ReplyRecorder()
        engine.onReply = { sent.add($0) }

        #expect(engine.paste("ls", isAllowedToRunCommands: false) == .pasted)
        #expect(sent.text == "ls")
        #expect(engine.paste("one\ntwo\n", isAllowedToRunCommands: false) == .needsPermission)
        #expect(sent.text == "ls")
        #expect(engine.paste("one\ntwo\n", isAllowedToRunCommands: true) == .pasted)
        #expect(sent.text == "lsone\rtwo\r")

        // Shells such as zsh turn on a mode that marks pasted text, so nothing runs by itself.
        engine.receive(Data("\u{1b}[?2004h".utf8))
        #expect(engine.paste("a\nb", isAllowedToRunCommands: false) == .pasted)
        #expect(sent.text.hasSuffix("\u{1b}[200~a\nb\u{1b}[201~"))
        #expect(engine.paste("a\u{1b}[201~\nrm", isAllowedToRunCommands: false) == .needsPermission)
    }

    @Test func waitsWhileAProgramIsDrawing() throws {
        let engine = try makeEngine()
        engine.receive(Data("before".utf8))
        _ = engine.screen()
        engine.receive(Data("\u{1b}[?2026h\r after".utf8))
        #expect(text(of: engine.screen().rows[0]) == "before")
        engine.receive(Data("\u{1b}[?2026l".utf8))
        #expect(text(of: engine.screen().rows[0]) == " after")
    }

    @Test func knowsWhenAProgramTakesTheWholeScreen() throws {
        let engine = try makeEngine()
        engine.receive(Data("shell".utf8))
        #expect(!engine.isFullScreenProgram)
        engine.receive(Data("\u{1b}[?1049h".utf8))
        #expect(engine.isFullScreenProgram)
        #expect(engine.usesWheelAsArrows)
        engine.receive(Data("\u{1b}[?1049l".utf8))
        #expect(text(of: engine.screen().rows[0]) == "shell")
    }

    /// A program can print a lot at once, and the app has to keep up.
    @Test func readsLotsOfOutputQuickly() throws {
        let engine = try makeEngine(columns: 200, rows: 60)
        let line = "\u{1b}[32m" + String(repeating: "word ", count: 38) + "\u{1b}[0m\r\n"
        let chunk = Data(String(repeating: line, count: 300).utf8)
        let start = Date()
        for _ in 0..<50 {
            engine.receive(chunk)
            _ = engine.screen()
        }
        #expect(Date().timeIntervalSince(start) < 5)
    }
}

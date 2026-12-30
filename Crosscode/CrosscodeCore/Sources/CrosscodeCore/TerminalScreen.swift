import Foundation

public struct TerminalColor: Hashable, Sendable {
    public var red: UInt8
    public var green: UInt8
    public var blue: UInt8

    public init(red: UInt8, green: UInt8, blue: UInt8) {
        self.red = red
        self.green = green
        self.blue = blue
    }
}

/// The colors of the app's theme, for programs that ask for "red" rather than an exact color.
public struct TerminalColors: Equatable, Sendable {
    public var text: TerminalColor
    public var background: TerminalColor
    /// Black, red, green, yellow, blue, magenta, cyan and white, and then the brighter
    /// version of each. Terminal programs number colors in this order.
    public var named: [TerminalColor]
    public var isDark: Bool

    public init(text: TerminalColor, background: TerminalColor, named: [TerminalColor], isDark: Bool) {
        self.text = text
        self.background = background
        self.named = named
        self.isDark = isDark
    }
}

public struct TerminalTextStyle: Hashable, Sendable {
    public var color: TerminalColor
    /// Nothing means the terminal's own background.
    public var background: TerminalColor?
    public var isBold = false
    public var isItalic = false
    public var isFaint = false
    public var isUnderlined = false
    public var isStruckThrough = false
}

/// One place on the screen that has something to draw. Empty places are left out.
public struct TerminalCell: Equatable, Sendable {
    public var column: Int
    /// Chinese characters and emoji take two columns. Everything else takes one.
    public var columnCount: Int
    /// Empty when the cell only has a background color.
    public var text: String
    public var style: TerminalTextStyle
}

public struct TerminalRow: Equatable, Sendable {
    public var cells: [TerminalCell] = []
    public var selectedColumns: ClosedRange<Int>?

    public init() {}
}

public struct TerminalCursor: Equatable, Sendable {
    public enum Shape: Sendable {
        case block, bar, underline
    }

    public var column: Int
    public var row: Int
    public var shape: Shape
}

/// Everything needed to draw the terminal once.
public struct TerminalScreen: Equatable, Sendable {
    public var rows: [TerminalRow] = []
    /// Nothing when a program has hidden the cursor, or when it is scrolled out of sight.
    public var cursor: TerminalCursor?
    /// How many rows there are, together with the ones that have scrolled away.
    public var totalRowCount = 0
    /// How many rows are above the ones on screen.
    public var rowsAbove = 0

    public init() {}
}

/// How big the drawn terminal is. The engine counts in whole numbers, so the app
/// passes lengths in half points to be able to use a letter width such as 7.5.
public struct TerminalGeometry: Equatable, Sendable {
    public var columns: Int
    public var rows: Int
    public var cellWidth: Int
    public var cellHeight: Int

    public init(columns: Int, rows: Int, cellWidth: Int, cellHeight: Int) {
        self.columns = columns
        self.rows = rows
        self.cellWidth = cellWidth
        self.cellHeight = cellHeight
    }
}

/// A place in the drawn terminal, in the same units as `TerminalGeometry`,
/// counted from the top left.
public struct TerminalPoint: Equatable, Sendable {
    public var x: Double
    public var y: Double

    public init(x: Double, y: Double) {
        self.x = x
        self.y = y
    }
}

public struct TerminalModifiers: OptionSet, Sendable {
    public let rawValue: Int

    public init(rawValue: Int) {
        self.rawValue = rawValue
    }

    public static let shift = TerminalModifiers(rawValue: 1)
    public static let control = TerminalModifiers(rawValue: 2)
    public static let option = TerminalModifiers(rawValue: 4)
    public static let command = TerminalModifiers(rawValue: 8)
}

public struct TerminalKeyPress: Sendable {
    /// The number macOS gives the key. It stands for a place on the keyboard.
    public var keyCode: UInt16
    /// What the key types, without the effect of the Control key.
    public var text: String
    /// What the key would type with no other keys held down.
    public var plainText: String
    public var modifiers: TerminalModifiers
    public var isRepeat: Bool

    public init(keyCode: UInt16, text: String, plainText: String, modifiers: TerminalModifiers, isRepeat: Bool) {
        self.keyCode = keyCode
        self.text = text
        self.plainText = plainText
        self.modifiers = modifiers
        self.isRepeat = isRepeat
    }
}

public struct TerminalMouseEvent: Sendable {
    public enum Action: Sendable {
        case press, release, move
    }

    public enum Button: Sendable {
        case left, right, middle, wheelUp, wheelDown
    }

    public var action: Action
    /// Nothing when the mouse moves with no button held down.
    public var button: Button?
    public var point: TerminalPoint
    public var modifiers: TerminalModifiers

    public init(action: Action, button: Button?, point: TerminalPoint, modifiers: TerminalModifiers) {
        self.action = action
        self.button = button
        self.point = point
        self.modifiers = modifiers
    }
}

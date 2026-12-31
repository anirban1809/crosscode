namespace Crosscode.Core;

// Colors, styles, cells and places are structs. A terminal has thousands of cells and is
// drawn many times per second, so they have to be cheap to make.

public readonly record struct TerminalColor(byte Red, byte Green, byte Blue);

/// <summary>The colors of the app's theme, for programs that ask for "red" rather than an exact color.</summary>
public sealed record TerminalColors
{
    public required TerminalColor Text { get; init; }
    public required TerminalColor Background { get; init; }

    /// <summary>
    /// Black, red, green, yellow, blue, magenta, cyan and white, and then the brighter
    /// version of each. Terminal programs number colors in this order.
    /// </summary>
    public required ValueList<TerminalColor> Named { get; init; }

    public required bool IsDark { get; init; }
}

public readonly record struct TerminalTextStyle(TerminalColor Color)
{
    /// <summary>Null means the terminal's own background.</summary>
    public TerminalColor? Background { get; init; }
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsFaint { get; init; }
    public bool IsUnderlined { get; init; }
    public bool IsStruckThrough { get; init; }
}

/// <summary>One place on the screen that has something to draw. Empty places are left out.</summary>
/// <param name="Column">Counted from zero.</param>
/// <param name="ColumnCount">Chinese characters and emoji take two columns. Everything else takes one.</param>
/// <param name="Text">Empty when the cell only has a background color.</param>
/// <param name="Style">How to draw the text.</param>
public readonly record struct TerminalCell(int Column, int ColumnCount, string Text, TerminalTextStyle Style);

/// <summary>Columns next to each other. The last one is included.</summary>
public readonly record struct TerminalColumnRange(int First, int Last);

public sealed record TerminalRow
{
    public ValueList<TerminalCell> Cells { get; init; } = [];

    /// <summary>Null when nothing in this row is selected.</summary>
    public TerminalColumnRange? SelectedColumns { get; init; }
}

public enum TerminalCursorShape
{
    Block,
    Bar,
    Underline
}

public sealed record TerminalCursor(int Column, int Row, TerminalCursorShape Shape);

/// <summary>Everything needed to draw the terminal once.</summary>
public sealed record TerminalScreen
{
    public ValueList<TerminalRow> Rows { get; init; } = [];

    /// <summary>Null when a program has hidden the cursor, or when it is scrolled out of sight.</summary>
    public TerminalCursor? Cursor { get; init; }

    /// <summary>How many rows there are, together with the ones that have scrolled away.</summary>
    public int TotalRowCount { get; init; }

    /// <summary>How many rows are above the ones on screen.</summary>
    public int RowsAbove { get; init; }
}

/// <summary>
/// How big the drawn terminal is. The engine counts in whole numbers, so the app
/// passes lengths in half points to be able to use a letter width such as 7.5.
/// </summary>
public sealed record TerminalGeometry(int Columns, int Rows, int CellWidth, int CellHeight);

/// <summary>
/// A place in the drawn terminal, in the same units as <see cref="TerminalGeometry"/>,
/// counted from the top left.
/// </summary>
public readonly record struct TerminalPoint(double X, double Y);

[Flags]
public enum TerminalModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    /// <summary>The key with the Windows logo.</summary>
    Windows = 8,

    /// <summary>
    /// The right Alt key on keyboards that use it to type signs, such as @ on a German one.
    /// Windows reports it as Control and Alt together. When it typed something, use this
    /// value instead of those two, because the program should only see the sign.
    /// </summary>
    AltGr = 16
}

/// <summary>
/// One key going down or up. <see cref="TerminalKeys.ReadMessage"/> makes it from what Windows sends.
/// </summary>
/// <param name="KeyCode">
/// The number Windows gives the key, called its virtual-key code. It depends on the keyboard's language.
/// </param>
/// <param name="Text">What the key types, without the effect of the Control and Alt keys. Empty for keys such as the arrows.</param>
/// <param name="PlainText">What the key would type with no other keys held down.</param>
/// <param name="Modifiers">The keys that are held down with it.</param>
/// <param name="IsRepeat">Whether the key is being held down, so that it types again and again.</param>
public sealed record TerminalKeyPress(
    int KeyCode, string Text, string PlainText, TerminalModifiers Modifiers, bool IsRepeat)
{
    /// <summary>The key's place on the keyboard. Zero when it is not known.</summary>
    public int ScanCode { get; init; }

    /// <summary>
    /// Tells apart keys that exist twice. It is true for the arrow keys, and false for the
    /// same keys on the number pad. Only means something when the scan code is known.
    /// </summary>
    public bool IsExtended { get; init; }

    /// <summary>
    /// Whether the key went up. Most programs never hear about that, and then it sends nothing.
    /// </summary>
    public bool IsRelease { get; init; }
}

public enum TerminalMouseEventAction
{
    Press,
    Release,
    Move
}

public enum TerminalMouseEventButton
{
    Left,
    Right,
    Middle,
    WheelUp,
    WheelDown
}

/// <summary>Something the mouse did.</summary>
/// <param name="Action">What happened.</param>
/// <param name="Button">Null when the mouse moves with no button held down.</param>
/// <param name="Point">Where it happened.</param>
/// <param name="Modifiers">The keys that are held down.</param>
public sealed record TerminalMouseEvent(
    TerminalMouseEventAction Action, TerminalMouseEventButton? Button, TerminalPoint Point, TerminalModifiers Modifiers);

using System.Reflection;
using System.Runtime.InteropServices;

namespace Crosscode.Core;

/// <summary>
/// The functions of the Ghostty terminal library (libghostty-vt 1.1.0), which is written in
/// another language. Only <see cref="TerminalEngine"/> and <see cref="TerminalKeys"/> use it.
///
/// The names, numbers and layouts below have to match the library's header files exactly.
/// GhosttyLibraryTests compares them with the list that the library itself can print.
/// Most functions read or write one value through a pointer. The comment next to a number
/// says what kind of value the pointer has to point at.
/// </summary>
internal static unsafe partial class GhosttyLibrary
{
    private const string Name = "ghostty-vt";

    private static readonly Lazy<bool> IsLoaded = new(Load);

    /// <summary>
    /// Whether the library's file is there. Ask this before calling anything else,
    /// because it also makes sure that the file is found.
    /// </summary>
    public static bool IsAvailable => IsLoaded.Value;

    // MARK: Finding the file

    private static bool Load()
    {
        Assembly assembly = typeof(GhosttyLibrary).Assembly;
        IntPtr library = FindLibrary(assembly);
        if (library == IntPtr.Zero)
        {
            return false;
        }
        NativeLibrary.SetDllImportResolver(assembly, (name, _, _) => name == Name ? library : IntPtr.Zero);
        return true;
    }

    private static IntPtr FindLibrary(Assembly assembly)
    {
        foreach (string file in PossibleFiles())
        {
            if (File.Exists(file) && NativeLibrary.TryLoad(file, out IntPtr library))
            {
                return library;
            }
        }
        // An app that was packed into one file unpacks its libraries somewhere else, and .NET knows where.
        return NativeLibrary.TryLoad(Name, assembly, DllImportSearchPath.AssemblyDirectory, out IntPtr packed)
            ? packed
            : IntPtr.Zero;
    }

    private static List<string> PossibleFiles()
    {
        string processor = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string system = "linux";
        string fileName = "libghostty-vt.so";
        if (OperatingSystem.IsWindows())
        {
            system = "win";
            fileName = "ghostty-vt.dll";
        }
        else if (OperatingSystem.IsMacOS())
        {
            system = "osx";
            fileName = "libghostty-vt.dylib";
        }

        List<string> files = [];
        foreach (string? folder in (string?[])[AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath)])
        {
            if (folder is not null)
            {
                files.Add(Path.Combine(folder, "runtimes", $"{system}-{processor}", "native", fileName));
                files.Add(Path.Combine(folder, fileName));
            }
        }
        return files;
    }

    // MARK: The terminal

    [LibraryImport(Name, EntryPoint = "ghostty_type_json")]
    public static partial IntPtr TypeList();

    [LibraryImport(Name, EntryPoint = "ghostty_free")]
    public static partial void Free(IntPtr allocator, byte* memory, nuint length);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_new")]
    public static partial GhosttyResult TerminalNew(IntPtr allocator, out IntPtr terminal, ushort columns, ushort rows);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_free")]
    public static partial void TerminalFree(IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_set")]
    public static partial GhosttyResult TerminalSet(IntPtr terminal, GhosttyTerminalOption option, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_get")]
    public static partial GhosttyResult TerminalGet(IntPtr terminal, GhosttyTerminalData data, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_resize")]
    public static partial GhosttyResult TerminalResize(
        IntPtr terminal, ushort columns, ushort rows, uint cellWidth, uint cellHeight);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_vt_write")]
    public static partial void TerminalWrite(IntPtr terminal, byte* data, nuint length);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_scroll_viewport")]
    public static partial GhosttyResult TerminalScroll(IntPtr terminal, GhosttyScrollTarget target);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_grid_ref")]
    public static partial GhosttyResult TerminalGridReference(
        IntPtr terminal, GhosttyPoint point, GhosttyGridReference* reference);

    [LibraryImport(Name, EntryPoint = "ghostty_terminal_select_all")]
    public static partial GhosttyResult TerminalSelectAll(IntPtr terminal, GhosttySelection* selection);

    // MARK: Reading the screen

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_new")]
    public static partial GhosttyResult RenderStateNew(IntPtr allocator, out IntPtr state);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_free")]
    public static partial void RenderStateFree(IntPtr state);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_update")]
    public static partial GhosttyResult RenderStateUpdate(IntPtr state, IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_clean")]
    public static partial GhosttyResult RenderStateClean(IntPtr state);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_get")]
    public static partial GhosttyResult RenderStateGet(IntPtr state, GhosttyRenderStateData data, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_iterator_new")]
    public static partial GhosttyResult RowReaderNew(IntPtr allocator, out IntPtr reader);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_iterator_free")]
    public static partial void RowReaderFree(IntPtr reader);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_iterator_next_dirty")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool RowReaderNextChanged(IntPtr reader, out ushort rowNumber);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_get")]
    public static partial GhosttyResult RowGet(IntPtr reader, GhosttyRowData data, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_cells_new")]
    public static partial GhosttyResult CellReaderNew(IntPtr allocator, out IntPtr reader);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_cells_free")]
    public static partial void CellReaderFree(IntPtr reader);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_cells_next")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CellReaderNext(IntPtr reader);

    [LibraryImport(Name, EntryPoint = "ghostty_render_state_row_cells_get")]
    public static partial GhosttyResult CellReaderGet(IntPtr reader, GhosttyCellReaderData data, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_cell_get")]
    public static partial GhosttyResult CellGet(ulong cell, GhosttyCellData data, void* value);

    // MARK: Keyboard

    [LibraryImport(Name, EntryPoint = "ghostty_key_encoder_new")]
    public static partial GhosttyResult KeyEncoderNew(IntPtr allocator, out IntPtr encoder);

    [LibraryImport(Name, EntryPoint = "ghostty_key_encoder_free")]
    public static partial void KeyEncoderFree(IntPtr encoder);

    [LibraryImport(Name, EntryPoint = "ghostty_key_encoder_set")]
    public static partial GhosttyResult KeyEncoderSet(IntPtr encoder, GhosttyKeyEncoderOption option, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_key_encoder_set_from_terminal")]
    public static partial GhosttyResult KeyEncoderSetFromTerminal(IntPtr encoder, IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_key_encoder_encode")]
    public static partial GhosttyResult KeyEncoderEncode(
        IntPtr encoder, IntPtr keyEvent, byte* buffer, nuint size, out nuint count);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_new")]
    public static partial GhosttyResult KeyEventNew(IntPtr allocator, out IntPtr keyEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_free")]
    public static partial void KeyEventFree(IntPtr keyEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_action")]
    public static partial GhosttyResult KeyEventSetAction(IntPtr keyEvent, GhosttyKeyAction action);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_key")]
    public static partial GhosttyResult KeyEventSetKey(IntPtr keyEvent, GhosttyKey key);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_mods")]
    public static partial GhosttyResult KeyEventSetModifiers(IntPtr keyEvent, GhosttyModifiers modifiers);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_consumed_mods")]
    public static partial GhosttyResult KeyEventSetUsedModifiers(IntPtr keyEvent, GhosttyModifiers modifiers);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_unshifted_codepoint")]
    public static partial GhosttyResult KeyEventSetPlainCharacter(IntPtr keyEvent, uint character);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_utf8")]
    public static partial GhosttyResult KeyEventSetText(IntPtr keyEvent, GhosttyText text);

    [LibraryImport(Name, EntryPoint = "ghostty_key_event_set_win32")]
    public static partial GhosttyResult KeyEventSetWindowsKey(IntPtr keyEvent, GhosttyWindowsKey key);

    // MARK: Mouse

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_encoder_new")]
    public static partial GhosttyResult MouseEncoderNew(IntPtr allocator, out IntPtr encoder);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_encoder_free")]
    public static partial void MouseEncoderFree(IntPtr encoder);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_encoder_set")]
    public static partial GhosttyResult MouseEncoderSet(IntPtr encoder, GhosttyMouseEncoderOption option, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_encoder_set_from_terminal")]
    public static partial GhosttyResult MouseEncoderSetFromTerminal(IntPtr encoder, IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_encoder_encode")]
    public static partial GhosttyResult MouseEncoderEncode(
        IntPtr encoder, IntPtr mouseEvent, byte* buffer, nuint size, out nuint count);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_new")]
    public static partial GhosttyResult MouseEventNew(IntPtr allocator, out IntPtr mouseEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_free")]
    public static partial void MouseEventFree(IntPtr mouseEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_set_action")]
    public static partial GhosttyResult MouseEventSetAction(IntPtr mouseEvent, GhosttyMouseAction action);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_set_button")]
    public static partial GhosttyResult MouseEventSetButton(IntPtr mouseEvent, GhosttyMouseButton button);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_clear_button")]
    public static partial GhosttyResult MouseEventClearButton(IntPtr mouseEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_set_mods")]
    public static partial GhosttyResult MouseEventSetModifiers(IntPtr mouseEvent, GhosttyModifiers modifiers);

    [LibraryImport(Name, EntryPoint = "ghostty_mouse_event_set_position")]
    public static partial GhosttyResult MouseEventSetPosition(IntPtr mouseEvent, GhosttyMousePosition position);

    // MARK: Pasting

    [LibraryImport(Name, EntryPoint = "ghostty_paste_is_safe")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool PasteIsSafe(byte* text, nuint length);

    /// <summary>This also changes the text it is given.</summary>
    [LibraryImport(Name, EntryPoint = "ghostty_paste_encode")]
    public static partial GhosttyResult PasteEncode(
        byte* text, nuint length, [MarshalAs(UnmanagedType.U1)] bool isMarked,
        byte* buffer, nuint size, out nuint count);

    // MARK: Selecting and copying text

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_new")]
    public static partial GhosttyResult GestureNew(IntPtr allocator, out IntPtr gesture);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_free")]
    public static partial void GestureFree(IntPtr gesture, IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_event")]
    public static partial GhosttyResult GestureHandle(
        IntPtr gesture, IntPtr terminal, IntPtr gestureEvent, GhosttySelection* selection);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_get")]
    public static partial GhosttyResult GestureGet(IntPtr gesture, IntPtr terminal, GhosttyGestureData data, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_event_new")]
    public static partial GhosttyResult GestureEventNew(
        IntPtr allocator, out IntPtr gestureEvent, GhosttyGestureEventType type);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_event_free")]
    public static partial void GestureEventFree(IntPtr gestureEvent);

    [LibraryImport(Name, EntryPoint = "ghostty_selection_gesture_event_set")]
    public static partial GhosttyResult GestureEventSet(IntPtr gestureEvent, GhosttyGestureEventOption option, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_formatter_terminal_new")]
    public static partial GhosttyResult FormatterNew(IntPtr allocator, out IntPtr formatter, IntPtr terminal);

    [LibraryImport(Name, EntryPoint = "ghostty_formatter_free")]
    public static partial void FormatterFree(IntPtr formatter);

    [LibraryImport(Name, EntryPoint = "ghostty_formatter_set")]
    public static partial GhosttyResult FormatterSet(IntPtr formatter, GhosttyFormatterOption option, void* value);

    [LibraryImport(Name, EntryPoint = "ghostty_formatter_format_alloc")]
    public static partial GhosttyResult FormatterFormat(IntPtr formatter, IntPtr allocator, out byte* text, out nuint length);
}

internal enum GhosttyResult
{
    Success = 0
}

internal enum GhosttyTerminalOption
{
    Owner = 1, // the pointer itself, which every callback gets back
    OnReply = 2, // a function
    OnTitleChange = 6, // a function
    OnSizeQuestion = 7, // a function
    OnColorSchemeQuestion = 8, // a function
    TextColor = 12, // GhosttyColor
    BackgroundColor = 13, // GhosttyColor
    Palette = 15, // 256 times GhosttyColor
    Selection = 22, // GhosttySelection
    ScrollbackBytes = 28, // nuint
    ScrollbackLines = 29, // nuint
    ResizeBringsLinesBack = 41, // bool
    OnPause = 42 // a function
}

internal enum GhosttyTerminalData
{
    CursorRow = 4, // ushort
    ActiveScreen = 6, // GhosttyScreenKind
    Scrollbar = 9, // GhosttyScrollbar
    IsTrackingMouse = 11, // bool
    Title = 12, // GhosttyText
    Palette = 21, // 256 times GhosttyColor
    Selection = 31, // GhosttySelection
    Mode = 37 // GhosttyMode
}

internal enum GhosttyScreenKind
{
    Primary = 0,
    Alternate = 1
}

internal enum GhosttyColorScheme
{
    Light = 0,
    Dark = 1
}

internal enum GhosttyScrollTargetKind
{
    Bottom = 1,
    Rows = 2
}

internal enum GhosttyPointKind
{
    Viewport = 1
}

internal enum GhosttyRenderStateData
{
    RowReader = 4, // IntPtr
    Cursor = 18, // GhosttyCursor
    Colors = 19 // GhosttyScreenColors
}

internal enum GhosttyRowData
{
    Cells = 3, // IntPtr
    Selection = 4 // GhosttyRowSelection
}

internal enum GhosttyCellReaderData
{
    Cell = 1, // ulong
    Style = 2, // GhosttyStyle
    CharacterCount = 3, // uint
    Characters = 4, // GhosttyCharacterBuffer
    BackgroundColor = 5, // GhosttyColor
    TextColor = 6, // GhosttyColor
    HasStyle = 8 // bool
}

internal enum GhosttyCellData
{
    Character = 1, // uint
    ContentKind = 2, // GhosttyCellContentKind
    Width = 3 // GhosttyCellWidth
}

internal enum GhosttyCellContentKind
{
    OneCharacter = 0,
    SeveralCharacters = 1
}

internal enum GhosttyCellWidth
{
    Narrow = 0,
    Wide = 1,
    /// <summary>The second half of a wide character.</summary>
    SecondHalf = 2
}

internal enum GhosttyCursorStyle
{
    Bar = 0,
    Block = 1,
    Underline = 2
}

[Flags]
internal enum GhosttyStyleFlags : ushort
{
    Bold = 1,
    Italic = 2,
    Faint = 4,
    Inverse = 16,
    Hidden = 32,
    StruckThrough = 64,
    /// <summary>Three bits hold the kind of underline.</summary>
    AnyUnderline = 0x700
}

internal enum GhosttyKeyEncoderOption
{
    AltMode = 7, // GhosttyAltMode
    WindowsKeys = 9 // bool
}

internal enum GhosttyAltMode
{
    AlwaysAlt = 1
}

internal enum GhosttyKeyAction
{
    Release = 0,
    Press = 1,
    Repeat = 2
}

[Flags]
internal enum GhosttyModifiers : ushort
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Super = 8,
    /// <summary>Only means something together with Alt.</summary>
    AltIsRight = 256
}

internal enum GhosttyMouseEncoderOption
{
    Size = 3, // GhosttyMouseSize
    IsAnyButtonDown = 4, // bool
    SkipsSameCell = 5 // bool
}

internal enum GhosttyMouseAction
{
    Press = 0,
    Release = 1,
    Move = 2
}

internal enum GhosttyMouseButton
{
    Left = 1,
    Right = 2,
    Middle = 3,
    Four = 4,
    Five = 5
}

internal enum GhosttyGestureEventType
{
    Press = 0,
    Release = 1,
    Drag = 2,
    ScrollTick = 3
}

internal enum GhosttyGestureEventOption
{
    Reference = 1, // GhosttyGridReference
    Position = 2, // GhosttySurfacePosition
    RepeatDistance = 3, // double
    Time = 4, // ulong, in nanoseconds
    RepeatInterval = 5, // ulong, in nanoseconds
    IsRectangle = 8, // bool
    Geometry = 9, // GhosttyGestureGeometry
    Viewport = 10 // GhosttyCellPosition
}

internal enum GhosttyGestureData
{
    ScrollDirection = 3 // GhosttyScrollDirection
}

internal enum GhosttyScrollDirection
{
    None = 0
}

internal enum GhosttyFormatterOption
{
    JoinsLines = 2, // bool
    Selection = 4 // GhosttySelection
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyColor
{
    public byte Red;
    public byte Green;
    public byte Blue;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GhosttyText
{
    public byte* Start;
    public nuint Length;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GhosttyCharacterBuffer
{
    public uint* Start;
    public nuint Size;
    public nuint Count;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyMode
{
    /// <summary>The highest bit is only set for another group of modes, which Crosscode does not use.</summary>
    public ushort Number;
    public bool IsOn;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyScrollbar
{
    public ulong Total;
    public ulong Offset;
    public ulong Length;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyScrollTarget
{
    public GhosttyScrollTargetKind Kind;
    public long RowCount;
    /// <summary>The library keeps this room for later versions.</summary>
    public ulong Unused;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttySizeAnswer
{
    public ushort Rows;
    public ushort Columns;
    public uint CellWidth;
    public uint CellHeight;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyCellPosition
{
    public ushort Column;
    public uint Row;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyPoint
{
    public GhosttyPointKind Kind;
    /// <summary>The library starts the value at a multiple of eight bytes.</summary>
    private readonly uint gap;
    public GhosttyCellPosition Position;
    /// <summary>The library keeps this room for later versions.</summary>
    public ulong Unused;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyGridReference
{
    public IntPtr Node;
    public ushort X;
    public ushort Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttySelection
{
    public GhosttyGridReference Start;
    public GhosttyGridReference End;
    public bool IsRectangle;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttySurfacePosition
{
    public double X;
    public double Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyGestureGeometry
{
    public uint Columns;
    public uint CellWidth;
    public uint LeftPadding;
    public uint ScreenHeight;
}

/// <summary>Set StructSize before passing it on, so that the library knows which version of the struct this is.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GhosttyScreenColors
{
    public nuint StructSize;
    public GhosttyColor Background;
    public GhosttyColor Text;
    public GhosttyColor Cursor;
    public bool HasCursorColor;
    /// <summary>256 colors of three bytes each.</summary>
    public fixed byte Palette[768];
}

/// <summary>Set StructSize before passing it on.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyRowSelection
{
    public nuint StructSize;
    public ushort FirstColumn;
    public ushort LastColumn;
}

/// <summary>Set StructSize before passing it on.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyCursor
{
    public nuint StructSize;
    public bool IsInViewport;
    public ushort Column;
    public ushort Row;
    public bool IsOnSecondHalf;
    public bool IsVisible;
    public bool IsBlinking;
    public bool IsPasswordInput;
    public GhosttyCursorStyle Style;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyStyle
{
    // The colors are here in a packed form. Crosscode asks for the real ones separately.
    public uint TextColor;
    public uint BackgroundColor;
    public uint UnderlineColor;
    public GhosttyStyleFlags Flags;
    public ushort Unused;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyWindowsKey
{
    public ushort KeyCode;
    public ushort ScanCode;
    /// <summary>One for true. A bool can't be used in a struct that is passed by itself.</summary>
    public byte IsExtended;
    public byte HasCharacter;
    public ushort Character;
}

/// <summary>Set StructSize before passing it on.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyMouseSize
{
    public nuint StructSize;
    public uint ScreenWidth;
    public uint ScreenHeight;
    public uint CellWidth;
    public uint CellHeight;
    public uint TopPadding;
    public uint BottomPadding;
    public uint RightPadding;
    public uint LeftPadding;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GhosttyMousePosition
{
    public float X;
    public float Y;
}

/// <summary>
/// The library's names for places on the keyboard. They follow the English (US) keyboard:
/// A is the key next to Caps Lock, whatever it types.
/// </summary>
internal enum GhosttyKey
{
    Unidentified = 0,
    Backquote = 1,
    Backslash = 2,
    BracketLeft = 3,
    BracketRight = 4,
    Comma = 5,
    Digit0 = 6,
    Digit1 = 7,
    Digit2 = 8,
    Digit3 = 9,
    Digit4 = 10,
    Digit5 = 11,
    Digit6 = 12,
    Digit7 = 13,
    Digit8 = 14,
    Digit9 = 15,
    Equal = 16,
    IntlBackslash = 17,
    IntlRo = 18,
    IntlYen = 19,
    A = 20,
    B = 21,
    C = 22,
    D = 23,
    E = 24,
    F = 25,
    G = 26,
    H = 27,
    I = 28,
    J = 29,
    K = 30,
    L = 31,
    M = 32,
    N = 33,
    O = 34,
    P = 35,
    Q = 36,
    R = 37,
    S = 38,
    T = 39,
    U = 40,
    V = 41,
    W = 42,
    X = 43,
    Y = 44,
    Z = 45,
    Minus = 46,
    Period = 47,
    Quote = 48,
    Semicolon = 49,
    Slash = 50,
    AltLeft = 51,
    AltRight = 52,
    Backspace = 53,
    CapsLock = 54,
    ContextMenu = 55,
    ControlLeft = 56,
    ControlRight = 57,
    Enter = 58,
    MetaLeft = 59,
    MetaRight = 60,
    ShiftLeft = 61,
    ShiftRight = 62,
    Space = 63,
    Tab = 64,
    Delete = 68,
    End = 69,
    Help = 70,
    Home = 71,
    Insert = 72,
    PageDown = 73,
    PageUp = 74,
    ArrowDown = 75,
    ArrowLeft = 76,
    ArrowRight = 77,
    ArrowUp = 78,
    NumLock = 79,
    Numpad0 = 80,
    Numpad1 = 81,
    Numpad2 = 82,
    Numpad3 = 83,
    Numpad4 = 84,
    Numpad5 = 85,
    Numpad6 = 86,
    Numpad7 = 87,
    Numpad8 = 88,
    Numpad9 = 89,
    NumpadAdd = 90,
    NumpadDecimal = 95,
    NumpadDivide = 96,
    NumpadEnter = 97,
    NumpadMultiply = 104,
    NumpadSubtract = 107,
    NumpadSeparator = 108,
    NumpadUp = 109,
    NumpadDown = 110,
    NumpadRight = 111,
    NumpadLeft = 112,
    NumpadBegin = 113,
    NumpadHome = 114,
    NumpadEnd = 115,
    NumpadInsert = 116,
    NumpadDelete = 117,
    NumpadPageUp = 118,
    NumpadPageDown = 119,
    Escape = 120,
    F1 = 121,
    F2 = 122,
    F3 = 123,
    F4 = 124,
    F5 = 125,
    F6 = 126,
    F7 = 127,
    F8 = 128,
    F9 = 129,
    F10 = 130,
    F11 = 131,
    F12 = 132,
    F13 = 133,
    F14 = 134,
    F15 = 135,
    F16 = 136,
    F17 = 137,
    F18 = 138,
    F19 = 139,
    F20 = 140,
    F21 = 141,
    F22 = 142,
    F23 = 143,
    F24 = 144,
    PrintScreen = 148,
    ScrollLock = 149,
    Pause = 150
}

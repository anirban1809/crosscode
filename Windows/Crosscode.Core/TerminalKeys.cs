using System.Runtime.InteropServices;

namespace Crosscode.Core;

/// <summary>Goes from what Windows says about a key to what the terminal needs to know.</summary>
public static class TerminalKeys
{
    // The numbers that Windows gives to keys, for code that needs to recognize some of them.
    public const int Backspace = 0x08;
    public const int Tab = 0x09;
    public const int Enter = 0x0D;
    public const int Escape = 0x1B;
    public const int Space = 0x20;
    public const int PageUp = 0x21;
    public const int PageDown = 0x22;
    public const int End = 0x23;
    public const int Home = 0x24;
    public const int ArrowLeft = 0x25;
    public const int ArrowUp = 0x26;
    public const int ArrowRight = 0x27;
    public const int ArrowDown = 0x28;
    public const int Insert = 0x2D;
    public const int Delete = 0x2E;

    private const int Shift = 0x10;
    private const int Control = 0x11;
    private const int Alt = 0x12;
    private const int CapsLock = 0x14;
    private const int LeftWindows = 0x5B;
    private const int RightWindows = 0x5C;
    private const int LeftShift = 0xA0;
    private const int RightShift = 0xA1;
    private const int LeftControl = 0xA2;
    private const int RightControl = 0xA3;
    private const int LeftAlt = 0xA4;
    private const int RightAlt = 0xA5;

    /// <summary>
    /// Whether this is Shift, Control, Alt or the Windows key. Some programs want to hear about
    /// them, but the user has not typed anything yet.
    /// </summary>
    public static bool IsModifier(int keyCode)
    {
        return keyCode is Shift or Control or Alt or LeftWindows or RightWindows
            || keyCode is >= LeftShift and <= RightAlt;
    }

    // MARK: Reading what Windows sends

    /// <summary>
    /// Makes a key press from a keyboard message of Windows (WM_KEYDOWN, WM_KEYUP and their SYS
    /// versions), with the two values that come with it. Call this on the thread that got the message.
    /// </summary>
    public static TerminalKeyPress ReadMessage(nint wordParameter, nint longParameter, TerminalModifiers modifiers)
    {
        // Windows packs these into one number.
        const int scanCodeStart = 16;
        const int scanCodeMask = 0xFF;
        const long extendedBit = 1L << 24;
        const long wasDownBit = 1L << 30;
        const long releaseBit = 1L << 31;

        int keyCode = (int)wordParameter;
        long details = longParameter;
        int scanCode = (int)(details >> scanCodeStart) & scanCodeMask;
        bool isRelease = (details & releaseBit) != 0;

        bool hasControlAndAlt = modifiers.HasFlag(TerminalModifiers.Control | TerminalModifiers.Alt);
        if (hasControlAndAlt && TextOf(keyCode, scanCode, modifiers).Length > 0)
        {
            modifiers &= ~(TerminalModifiers.Control | TerminalModifiers.Alt);
            modifiers |= TerminalModifiers.AltGr;
        }
        TerminalModifiers modifiersForText = modifiers & (TerminalModifiers.Shift | TerminalModifiers.AltGr);
        return new TerminalKeyPress(
            keyCode,
            TextOf(keyCode, scanCode, modifiersForText, usesCapsLock: true),
            TextOf(keyCode, scanCode, TerminalModifiers.None),
            modifiers,
            IsRepeat: !isRelease && (details & wasDownBit) != 0)
        {
            ScanCode = scanCode,
            IsExtended = (details & extendedBit) != 0,
            IsRelease = isRelease
        };
    }

    /// <summary>
    /// What a key types on the user's keyboard. Empty when it types nothing that can be read, and
    /// for keys that wait for a second one, such as the accents on many keyboards.
    /// </summary>
    public static string TextOf(int keyCode, int scanCode, TerminalModifiers modifiers, bool usesCapsLock = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "";
        }
        // Windows wants to know the state of all keys. The highest bit means that a key is down,
        // and the lowest one that a key such as Caps Lock is on.
        const byte isDown = 0x80;
        const byte isOn = 1;
        const int numberOfKeys = 256;
        byte[] keyStates = new byte[numberOfKeys];
        bool hasAltGr = modifiers.HasFlag(TerminalModifiers.AltGr);
        if (modifiers.HasFlag(TerminalModifiers.Shift))
        {
            keyStates[Shift] = isDown;
        }
        if (hasAltGr || modifiers.HasFlag(TerminalModifiers.Control))
        {
            keyStates[Control] = isDown;
        }
        if (hasAltGr || modifiers.HasFlag(TerminalModifiers.Alt))
        {
            keyStates[Alt] = isDown;
        }
        if (usesCapsLock)
        {
            keyStates[CapsLock] = (byte)(GetKeyState(CapsLock) & isOn);
        }

        // Without this, asking would lose an accent that is waiting for its letter.
        const uint leavesKeyboardAlone = 4;
        char[] buffer = new char[8];
        int count = ToUnicodeEx(
            (uint)keyCode, (uint)scanCode, keyStates, buffer, buffer.Length, leavesKeyboardAlone, GetKeyboardLayout(0));
        if (count <= 0 || char.IsControl(buffer[0]))
        {
            return "";
        }
        return new string(buffer, 0, count);
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int keyCode);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint keyCode, uint scanCode, byte[] keyStates, [Out] char[] buffer, int bufferSize, uint flags, IntPtr layout);

    // MARK: The engine's names for keys

    internal static GhosttyKey KeyFor(TerminalKeyPress press)
    {
        bool isOnNumberPad = press.ScanCode != 0 && !press.IsExtended;
        if (isOnNumberPad && NumberPadKeys.TryGetValue(press.KeyCode, out GhosttyKey numberPadKey))
        {
            return numberPadKey;
        }
        const int rightShiftScanCode = 0x36;
        switch (press.KeyCode)
        {
            case Enter when press.IsExtended:
                return GhosttyKey.NumpadEnter;
            case Shift when press.ScanCode == rightShiftScanCode:
                return GhosttyKey.ShiftRight;
            case Control when press.IsExtended:
                return GhosttyKey.ControlRight;
            case Alt when press.IsExtended:
                return GhosttyKey.AltRight;
        }
        if (KeysWithoutText.TryGetValue(press.KeyCode, out GhosttyKey key))
        {
            return key;
        }
        // The key codes of letters and signs move around with the keyboard's language,
        // but the engine wants to know the place.
        if (TypesText(press.KeyCode) && KeysByPlace.TryGetValue(press.ScanCode, out key))
        {
            return key;
        }
        return KeysWithText.GetValueOrDefault(press.KeyCode, GhosttyKey.Unidentified);
    }

    /// <summary>Whether this is a letter, a number or a sign on some keyboard.</summary>
    private static bool TypesText(int keyCode)
    {
        const int firstSign = 0xBA;
        const int lastSign = 0xE2;
        return keyCode is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= firstSign and <= lastSign;
    }

    /// <summary>
    /// The key code without the difference between left and right. Windows leaves that out too
    /// when it tells a program about a key.
    /// </summary>
    internal static int WithoutSide(int keyCode)
    {
        return keyCode switch
        {
            LeftShift or RightShift => Shift,
            LeftControl or RightControl => Control,
            LeftAlt or RightAlt => Alt,
            _ => keyCode
        };
    }

    private static readonly Dictionary<int, GhosttyKey> KeysWithoutText = new()
    {
        // Editing and moving
        [Backspace] = GhosttyKey.Backspace, [Tab] = GhosttyKey.Tab, [Enter] = GhosttyKey.Enter,
        [Escape] = GhosttyKey.Escape, [Space] = GhosttyKey.Space,
        [PageUp] = GhosttyKey.PageUp, [PageDown] = GhosttyKey.PageDown,
        [End] = GhosttyKey.End, [Home] = GhosttyKey.Home,
        [ArrowLeft] = GhosttyKey.ArrowLeft, [ArrowUp] = GhosttyKey.ArrowUp,
        [ArrowRight] = GhosttyKey.ArrowRight, [ArrowDown] = GhosttyKey.ArrowDown,
        [Insert] = GhosttyKey.Insert, [Delete] = GhosttyKey.Delete,

        // Keys that are held down together with others
        [Shift] = GhosttyKey.ShiftLeft, [LeftShift] = GhosttyKey.ShiftLeft, [RightShift] = GhosttyKey.ShiftRight,
        [Control] = GhosttyKey.ControlLeft, [LeftControl] = GhosttyKey.ControlLeft,
        [RightControl] = GhosttyKey.ControlRight,
        [Alt] = GhosttyKey.AltLeft, [LeftAlt] = GhosttyKey.AltLeft, [RightAlt] = GhosttyKey.AltRight,
        [LeftWindows] = GhosttyKey.MetaLeft, [RightWindows] = GhosttyKey.MetaRight,

        // Other special keys
        [0x03] = GhosttyKey.Pause, [0x13] = GhosttyKey.Pause, [CapsLock] = GhosttyKey.CapsLock,
        [0x2C] = GhosttyKey.PrintScreen, [0x2F] = GhosttyKey.Help, [0x5D] = GhosttyKey.ContextMenu,
        [0x90] = GhosttyKey.NumLock, [0x91] = GhosttyKey.ScrollLock,

        // Function keys
        [0x70] = GhosttyKey.F1, [0x71] = GhosttyKey.F2, [0x72] = GhosttyKey.F3, [0x73] = GhosttyKey.F4,
        [0x74] = GhosttyKey.F5, [0x75] = GhosttyKey.F6, [0x76] = GhosttyKey.F7, [0x77] = GhosttyKey.F8,
        [0x78] = GhosttyKey.F9, [0x79] = GhosttyKey.F10, [0x7A] = GhosttyKey.F11, [0x7B] = GhosttyKey.F12,
        [0x7C] = GhosttyKey.F13, [0x7D] = GhosttyKey.F14, [0x7E] = GhosttyKey.F15, [0x7F] = GhosttyKey.F16,
        [0x80] = GhosttyKey.F17, [0x81] = GhosttyKey.F18, [0x82] = GhosttyKey.F19, [0x83] = GhosttyKey.F20,
        [0x84] = GhosttyKey.F21, [0x85] = GhosttyKey.F22, [0x86] = GhosttyKey.F23, [0x87] = GhosttyKey.F24,

        // Number pad, with Num Lock on
        [0x60] = GhosttyKey.Numpad0, [0x61] = GhosttyKey.Numpad1, [0x62] = GhosttyKey.Numpad2,
        [0x63] = GhosttyKey.Numpad3, [0x64] = GhosttyKey.Numpad4, [0x65] = GhosttyKey.Numpad5,
        [0x66] = GhosttyKey.Numpad6, [0x67] = GhosttyKey.Numpad7, [0x68] = GhosttyKey.Numpad8,
        [0x69] = GhosttyKey.Numpad9, [0x6A] = GhosttyKey.NumpadMultiply, [0x6B] = GhosttyKey.NumpadAdd,
        [0x6C] = GhosttyKey.NumpadSeparator, [0x6D] = GhosttyKey.NumpadSubtract,
        [0x6E] = GhosttyKey.NumpadDecimal, [0x6F] = GhosttyKey.NumpadDivide
    };

    /// <summary>With Num Lock off, the number pad sends the key codes of the arrows and similar keys.</summary>
    private static readonly Dictionary<int, GhosttyKey> NumberPadKeys = new()
    {
        [Insert] = GhosttyKey.NumpadInsert, [End] = GhosttyKey.NumpadEnd, [ArrowDown] = GhosttyKey.NumpadDown,
        [PageDown] = GhosttyKey.NumpadPageDown, [ArrowLeft] = GhosttyKey.NumpadLeft, [0x0C] = GhosttyKey.NumpadBegin,
        [ArrowRight] = GhosttyKey.NumpadRight, [Home] = GhosttyKey.NumpadHome, [ArrowUp] = GhosttyKey.NumpadUp,
        [PageUp] = GhosttyKey.NumpadPageUp, [Delete] = GhosttyKey.NumpadDelete
    };

    /// <summary>Scan codes. Each one stands for a place on the keyboard.</summary>
    private static readonly Dictionary<int, GhosttyKey> KeysByPlace = new()
    {
        // The row with the numbers
        [0x29] = GhosttyKey.Backquote, [0x02] = GhosttyKey.Digit1, [0x03] = GhosttyKey.Digit2,
        [0x04] = GhosttyKey.Digit3, [0x05] = GhosttyKey.Digit4, [0x06] = GhosttyKey.Digit5,
        [0x07] = GhosttyKey.Digit6, [0x08] = GhosttyKey.Digit7, [0x09] = GhosttyKey.Digit8,
        [0x0A] = GhosttyKey.Digit9, [0x0B] = GhosttyKey.Digit0, [0x0C] = GhosttyKey.Minus,
        [0x0D] = GhosttyKey.Equal, [0x7D] = GhosttyKey.IntlYen,

        // The row below it
        [0x10] = GhosttyKey.Q, [0x11] = GhosttyKey.W, [0x12] = GhosttyKey.E, [0x13] = GhosttyKey.R,
        [0x14] = GhosttyKey.T, [0x15] = GhosttyKey.Y, [0x16] = GhosttyKey.U, [0x17] = GhosttyKey.I,
        [0x18] = GhosttyKey.O, [0x19] = GhosttyKey.P, [0x1A] = GhosttyKey.BracketLeft,
        [0x1B] = GhosttyKey.BracketRight, [0x2B] = GhosttyKey.Backslash,

        // The middle row
        [0x1E] = GhosttyKey.A, [0x1F] = GhosttyKey.S, [0x20] = GhosttyKey.D, [0x21] = GhosttyKey.F,
        [0x22] = GhosttyKey.G, [0x23] = GhosttyKey.H, [0x24] = GhosttyKey.J, [0x25] = GhosttyKey.K,
        [0x26] = GhosttyKey.L, [0x27] = GhosttyKey.Semicolon, [0x28] = GhosttyKey.Quote,

        // The row above the space bar
        [0x56] = GhosttyKey.IntlBackslash, [0x2C] = GhosttyKey.Z, [0x2D] = GhosttyKey.X, [0x2E] = GhosttyKey.C,
        [0x2F] = GhosttyKey.V, [0x30] = GhosttyKey.B, [0x31] = GhosttyKey.N, [0x32] = GhosttyKey.M,
        [0x33] = GhosttyKey.Comma, [0x34] = GhosttyKey.Period, [0x35] = GhosttyKey.Slash, [0x73] = GhosttyKey.IntlRo
    };

    /// <summary>Key codes, for when the place on the keyboard is not known.</summary>
    private static readonly Dictionary<int, GhosttyKey> KeysWithText = new()
    {
        // Letters
        ['A'] = GhosttyKey.A, ['B'] = GhosttyKey.B, ['C'] = GhosttyKey.C, ['D'] = GhosttyKey.D,
        ['E'] = GhosttyKey.E, ['F'] = GhosttyKey.F, ['G'] = GhosttyKey.G, ['H'] = GhosttyKey.H,
        ['I'] = GhosttyKey.I, ['J'] = GhosttyKey.J, ['K'] = GhosttyKey.K, ['L'] = GhosttyKey.L,
        ['M'] = GhosttyKey.M, ['N'] = GhosttyKey.N, ['O'] = GhosttyKey.O, ['P'] = GhosttyKey.P,
        ['Q'] = GhosttyKey.Q, ['R'] = GhosttyKey.R, ['S'] = GhosttyKey.S, ['T'] = GhosttyKey.T,
        ['U'] = GhosttyKey.U, ['V'] = GhosttyKey.V, ['W'] = GhosttyKey.W, ['X'] = GhosttyKey.X,
        ['Y'] = GhosttyKey.Y, ['Z'] = GhosttyKey.Z,

        // Numbers
        ['0'] = GhosttyKey.Digit0, ['1'] = GhosttyKey.Digit1, ['2'] = GhosttyKey.Digit2, ['3'] = GhosttyKey.Digit3,
        ['4'] = GhosttyKey.Digit4, ['5'] = GhosttyKey.Digit5, ['6'] = GhosttyKey.Digit6, ['7'] = GhosttyKey.Digit7,
        ['8'] = GhosttyKey.Digit8, ['9'] = GhosttyKey.Digit9,

        // Signs, as they are on an English keyboard
        [0xBA] = GhosttyKey.Semicolon, [0xBB] = GhosttyKey.Equal, [0xBC] = GhosttyKey.Comma,
        [0xBD] = GhosttyKey.Minus, [0xBE] = GhosttyKey.Period, [0xBF] = GhosttyKey.Slash,
        [0xC0] = GhosttyKey.Backquote, [0xC1] = GhosttyKey.IntlRo, [0xDB] = GhosttyKey.BracketLeft,
        [0xDC] = GhosttyKey.Backslash, [0xDD] = GhosttyKey.BracketRight, [0xDE] = GhosttyKey.Quote,
        [0xE2] = GhosttyKey.IntlBackslash
    };
}

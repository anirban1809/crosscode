using System.Runtime.InteropServices;

namespace Crosscode;

/// <summary>Questions about the keyboard and mouse that WPF has no answer for.</summary>
internal static class WindowsInput
{
    /// <summary>
    /// Whether this key waits for the next one, such as the accents on many keyboards. Only call this
    /// while Windows is telling about the key, because it looks at which other keys are down.
    /// </summary>
    public static bool IsWaitingForNextKey(TerminalKeyPress press)
    {
        const int numberOfKeys = 256;
        // Without this, asking would already use up the accent.
        const uint leavesKeyboardAlone = 4;
        byte[] keyStates = new byte[numberOfKeys];
        char[] buffer = new char[8];
        if (!GetKeyboardState(keyStates))
        {
            return false;
        }
        int count = ToUnicodeEx(
            (uint)press.KeyCode, (uint)press.ScanCode, keyStates, buffer, buffer.Length, leavesKeyboardAlone,
            GetKeyboardLayout(0));
        return count < 0;
    }

    /// <summary>How long a second click may take to count as a double click.</summary>
    public static double SecondsBetweenClicks => GetDoubleClickTime() / 1000.0;

    /// <summary>How long the cursor stays on and off. Null when the user has turned blinking off.</summary>
    public static TimeSpan? BlinkTime()
    {
        const uint never = 0xFFFFFFFF;
        uint milliseconds = GetCaretBlinkTime();
        return milliseconds is 0 or never ? null : TimeSpan.FromMilliseconds(milliseconds);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern uint GetCaretBlinkTime();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState([Out] byte[] keyStates);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint keyCode, uint scanCode, byte[] keyStates, [Out] char[] buffer, int bufferSize, uint flags, IntPtr layout);
}

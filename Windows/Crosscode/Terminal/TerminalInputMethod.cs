using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace Crosscode;

/// <summary>
/// Typing in languages such as Japanese, where Windows first collects letters and then offers
/// a list of words. WPF only helps its own text fields with this, so the terminal talks to Windows
/// itself: it draws the unfinished text, and tells Windows where to put the list.
/// </summary>
internal sealed class TerminalInputMethod
{
    private const int LanguageChanged = 0x0051;
    private const int CompositionStarted = 0x010D;
    private const int CompositionEnded = 0x010E;
    private const int CompositionChanged = 0x010F;
    private const uint UnfinishedText = 0x0008;
    private const uint FinishedText = 0x0800;

    private readonly FrameworkElement view;
    private readonly Func<Rect> cursorPlace;
    private readonly Action<string> onUnfinishedText;
    private readonly Action<string> onFinishedText;

    /// <summary>The window that has the terminal. Null while the terminal does not have the keyboard.</summary>
    private HwndSource? window;
    private IntPtr helperWindow;
    private IntPtr context;
    private IntPtr earlierContext;

    /// <summary>The cursor's place is in pixels, counted from the corner of the window.</summary>
    public TerminalInputMethod(
        FrameworkElement view, Func<Rect> cursorPlace, Action<string> onUnfinishedText, Action<string> onFinishedText)
    {
        this.view = view;
        this.cursorPlace = cursorPlace;
        this.onUnfinishedText = onUnfinishedText;
        this.onFinishedText = onFinishedText;
        // Otherwise WPF would collect the letters itself, and show the list in a corner of the screen.
        InputMethod.SetIsInputMethodSuspended(view, true);
    }

    /// <summary>Called when the terminal gets the keyboard.</summary>
    public void Start()
    {
        Stop();
        window = PresentationSource.FromVisual(view) as HwndSource;
        if (window is null)
        {
            return;
        }
        helperWindow = ImmGetDefaultIMEWnd(IntPtr.Zero);
        context = ImmGetContext(helperWindow);
        earlierContext = ImmAssociateContext(window.Handle, context);
        window.AddHook(HandleMessage);
        LetWindowsSendMessages();
    }

    /// <summary>Called when the terminal loses the keyboard. Text that was not finished is gone.</summary>
    public void Stop()
    {
        if (window is null)
        {
            return;
        }
        const uint changeComposition = 0x15;
        const uint cancel = 4;
        ImmNotifyIME(context, changeComposition, cancel, 0);
        ImmAssociateContext(window.Handle, earlierContext);
        ImmReleaseContext(helperWindow, context);
        window.RemoveHook(HandleMessage);
        window = null;
        context = IntPtr.Zero;
        onUnfinishedText("");
    }

    /// <summary>
    /// Windows has a newer way for this too, and WPF turns that one on for the whole window.
    /// Taking the keyboard away from it makes Windows use the older messages, which are handled below.
    /// </summary>
    private static void LetWindowsSendMessages()
    {
        if (TF_CreateThreadMgr(out ITextServices? services) == 0 && services is not null)
        {
            _ = services.SetFocus(IntPtr.Zero);
        }
    }

    private IntPtr HandleMessage(IntPtr handle, int message, IntPtr first, IntPtr second, ref bool isHandled)
    {
        switch (message)
        {
            case LanguageChanged:
                // Others in the window want to know this too, so it is not marked as handled.
                WindowThread.Post(RestartIfActive);
                break;

            case CompositionStarted:
                PlaceList();
                // Windows would open its own small window for the unfinished text.
                isHandled = true;
                break;

            case CompositionChanged:
                bool hasFinishedText = ((uint)second.ToInt64() & FinishedText) != 0;
                if (hasFinishedText)
                {
                    onFinishedText(ReadText(FinishedText));
                }
                onUnfinishedText(ReadText(UnfinishedText));
                PlaceList();
                isHandled = true;
                break;

            case CompositionEnded:
                onUnfinishedText("");
                isHandled = true;
                break;
        }
        return IntPtr.Zero;
    }

    private void RestartIfActive()
    {
        if (window is not null)
        {
            Start();
        }
    }

    private string ReadText(uint kind)
    {
        int byteCount = ImmGetCompositionString(context, kind, null, 0);
        if (byteCount <= 0)
        {
            return "";
        }
        byte[] bytes = new byte[byteCount];
        ImmGetCompositionString(context, kind, bytes, byteCount);
        return Encoding.Unicode.GetString(bytes);
    }

    /// <summary>Puts the list of words next to the cursor, without covering the line that the user types in.</summary>
    private void PlaceList()
    {
        const uint atPoint = 0x2;
        const uint outsideArea = 0x80;
        Rect place = cursorPlace();
        var corner = new WindowsPoint { X = (int)place.Left, Y = (int)place.Top };
        var area = new WindowsArea
        {
            Left = (int)place.Left, Top = (int)place.Top, Right = (int)place.Right, Bottom = (int)place.Bottom
        };
        var textPlace = new CompositionPlace { Style = atPoint, Position = corner, Area = area };
        ImmSetCompositionWindow(context, ref textPlace);
        var listPlace = new ListPlace { Index = 0, Style = outsideArea, Position = corner, Area = area };
        ImmSetCandidateWindow(context, ref listPlace);
    }

    // MARK: Windows

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsArea
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionPlace
    {
        public uint Style;
        public WindowsPoint Position;
        public WindowsArea Area;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ListPlace
    {
        public uint Index;
        public uint Style;
        public WindowsPoint Position;
        public WindowsArea Area;
    }

    /// <summary>
    /// ITfThreadMgr of Windows. Only SetFocus is used, but it has to be in its place in the list,
    /// so the ones before it are here too.
    /// </summary>
    [ComImport]
    [Guid("aa80e801-2021-11d2-93e0-0060b067b86e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextServices
    {
        void Activate(out int clientId);
        void Deactivate();
        void CreateDocumentManager(out IntPtr manager);
        void ListDocumentManagers(out IntPtr list);
        void GetFocus(out IntPtr manager);
        [PreserveSig]
        int SetFocus(IntPtr manager);
    }

    [DllImport("msctf.dll")]
    private static extern int TF_CreateThreadMgr(out ITextServices? services);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr window);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr window);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr window, IntPtr context);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(IntPtr window, IntPtr context);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmNotifyIME(IntPtr context, uint action, uint index, uint value);

    [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")]
    private static extern int ImmGetCompositionString(IntPtr context, uint kind, [Out] byte[]? buffer, int size);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCompositionWindow(IntPtr context, ref CompositionPlace place);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCandidateWindow(IntPtr context, ref ListPlace place);
}

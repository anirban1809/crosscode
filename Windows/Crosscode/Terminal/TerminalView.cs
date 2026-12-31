using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>Shows a terminal, and sends it what the user types and clicks.</summary>
public sealed class TerminalView : View
{
    private const int AltKey = 0x12;
    private const int SpaceKey = 0x20;
    private const int F4Key = 0x73;
    private const int FirstNumberPadDigit = 0x60;
    private const int LastNumberPadDigit = 0x69;
    /// <summary>What Windows sends for text that does not come from a key, such as from the emoji list.</summary>
    private const int TextWithoutKey = 0xE7;

    private readonly Func<double> textSize;
    private readonly Bound<bool> isFocusRequested;
    private readonly Action<string> onRiskyPaste;
    private readonly Action<bool> onKeyboardChange;
    private readonly TerminalDrawing drawing = new();
    private readonly TerminalInputMethod inputMethod;

    private TerminalSession session;
    private TerminalFonts? fonts;
    /// <summary>The screen as it was drawn last.</summary>
    private TerminalScreen screen = new();

    // Drawing
    private bool isWaitingForFrame;
    private TimeSpan lastFrameTime;
    private readonly DispatcherTimer blinkTimer = new();
    private bool isCursorLit = true;

    // Keyboard
    private bool isWaitingForKeyboard;
    /// <summary>A dialog took the keyboard away, so the terminal gets it back afterwards.</summary>
    private bool lostKeyboardToDialog;
    private bool hasReportedKeyboard;

    // Typing
    /// <summary>A key that types something. Windows sends the text right after it.</summary>
    private TerminalKeyPress? waitingPress;
    /// <summary>Text that is not finished, such as Japanese that still has to be converted.</summary>
    private string unfinishedText = "";
    /// <summary>Some characters, such as emoji, can arrive in two halves.</summary>
    private string firstHalf = "";
    /// <summary>The user holds Alt and types the number of a character, as in Alt+0233 for an é.</summary>
    private bool isTypingCharacterNumber;

    // Mouse
    private TerminalMouseEventButton? pressedButton;
    private bool isSelecting;
    private readonly DispatcherTimer selectionScrolling = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool isSelectingBlock;
    private TerminalPoint lastDragPoint;
    private Point lastMousePlace;
    /// <summary>The part of a row that was scrolled but not shown yet.</summary>
    private double unusedScrollDistance;

    /// <summary>
    /// onRiskyPaste asks the user before pasting text that runs commands right away. onKeyboardChange
    /// gets true when the terminal takes the keyboard, and false when it loses it.
    /// </summary>
    public TerminalView(
        Func<TerminalSession> session, Func<double> textSize, Bound<bool> isFocusRequested,
        Action<string> onRiskyPaste, Action<bool> onKeyboardChange)
    {
        this.session = Watcher.WithoutWatching(session);
        this.textSize = textSize;
        this.isFocusRequested = isFocusRequested;
        this.onRiskyPaste = onRiskyPaste;
        this.onKeyboardChange = onKeyboardChange;
        this.session.OnChange = DrawSoon;
        inputMethod = new TerminalInputMethod(this, CursorPlaceInWindow, ShowUnfinishedText, TypeFinishedText);

        Child = drawing;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        this.Named("Terminal");

        blinkTimer.Tick += (_, _) => SetCursorLit(!isCursorLit);
        selectionScrolling.Tick += (_, _) => Engine?.ScrollSelection(lastDragPoint, isSelectingBlock);
        Loaded += (_, _) => Appear();
        Unloaded += (_, _) => Disappear();
        SizeChanged += (_, _) => UpdateSize();
        IsEnabledChanged += (_, _) => TakeKeyboardBack();

        // After a restart, the same terminal has a new screen. The count tells that.
        this.OnChange(
            () => (Session: session(), session().StartCount, TextSize: textSize()),
            shown => Connect(shown.Session));
        this.Watch(_ =>
        {
            if (isFocusRequested.Value)
            {
                TakeKeyboard();
            }
        });
    }

    private TerminalEngine? Engine => session.Engine;

    // MARK: Connecting and drawing

    private void Connect(TerminalSession newSession)
    {
        if (!ReferenceEquals(session, newSession))
        {
            StopSelecting();
            session.OnChange = null;
            session = newSession;
            unfinishedText = "";
        }
        session.OnChange = DrawSoon;
        drawing.Forget();
        UpdateSize();
    }

    private void Appear()
    {
        Theme.Changed += UseNewColors;
        LayoutUpdated += KeepPixelsAligned;
        session.OnChange = DrawSoon;
        UpdateSize();
        if (isWaitingForKeyboard)
        {
            TakeKeyboard();
        }
    }

    private void Disappear()
    {
        Theme.Changed -= UseNewColors;
        LayoutUpdated -= KeepPixelsAligned;
        StopWaitingForFrame();
        StopSelecting();
        blinkTimer.Stop();
        inputMethod.Stop();
        // A new view may already show this terminal.
        if (session.OnChange == DrawSoon)
        {
            session.OnChange = null;
        }
        ReportKeyboard(isInTerminal: false);
    }

    private void UseNewColors()
    {
        drawing.Forget();
        UpdateSize();
    }

    /// <summary>The view can move without getting another size, and the zoom can change.</summary>
    private void KeepPixelsAligned(object? sender, EventArgs layout)
    {
        if (drawing.AlignWithPixels())
        {
            UpdateSize();
        }
    }

    private void UpdateSize()
    {
        // Before the view is in a window it has no real size yet.
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }
        if (Engine is null && !App.Model.UsesSampleData)
        {
            // This starts the shell, which takes too long to do while the window arranges its views.
            WindowThread.Post(ShowSession);
        }
        else
        {
            ShowSession();
        }
    }

    private void ShowSession()
    {
        if (!IsLoaded)
        {
            return;
        }
        drawing.AlignWithPixels();
        if (drawing.PixelScale <= 0)
        {
            return;
        }
        double newTextSize = Watcher.WithoutWatching(textSize);
        if (fonts is null || fonts.TextSize != newTextSize || fonts.PixelScale != drawing.PixelScale)
        {
            fonts = new TerminalFonts(newTextSize, drawing.PixelScale);
            drawing.Forget();
        }
        Watcher.WithoutWatching(() =>
        {
            session.Show(drawing.GeometryFor(fonts), TerminalTheme.Colors());
            return true;
        });
        DrawSoon();
    }

    /// <summary>However often this is called, the terminal is drawn at most once for each new picture on the screen.</summary>
    private void DrawSoon()
    {
        if (App.Model.UsesSampleData)
        {
            // A screenshot does not wait for the next one.
            Draw();
            return;
        }
        if (!isWaitingForFrame && IsLoaded)
        {
            isWaitingForFrame = true;
            CompositionTarget.Rendering += DrawInFrame;
        }
    }

    private void DrawInFrame(object? sender, EventArgs frame)
    {
        TimeSpan frameTime = ((RenderingEventArgs)frame).RenderingTime;
        if (frameTime == lastFrameTime)
        {
            // WPF sometimes asks twice for the same picture.
            return;
        }
        lastFrameTime = frameTime;
        StopWaitingForFrame();
        Draw();
    }

    private void StopWaitingForFrame()
    {
        if (isWaitingForFrame)
        {
            isWaitingForFrame = false;
            CompositionTarget.Rendering -= DrawInFrame;
        }
    }

    private void Draw()
    {
        if (Engine is null || fonts is null)
        {
            return;
        }
        TerminalCursor? earlierCursor = screen.Cursor;
        screen = Engine.Screen();
        TerminalScreen shownScreen = session.HasEnded ? screen with { Cursor = null } : screen;
        drawing.Draw(shownScreen, fonts, IsKeyboardFocused, unfinishedText);
        if (screen.Cursor != earlierCursor)
        {
            RestartBlinking();
        }
    }

    // MARK: Blinking

    /// <summary>A cursor that was just used stays on for a moment, so that the user can follow it.</summary>
    private void RestartBlinking()
    {
        SetCursorLit(true);
        blinkTimer.Stop();
        if (IsKeyboardFocused && !App.Model.UsesSampleData && WindowsInput.BlinkTime() is { } blinkTime)
        {
            blinkTimer.Interval = blinkTime;
            blinkTimer.Start();
        }
    }

    private void SetCursorLit(bool isLit)
    {
        isCursorLit = isLit;
        drawing.IsCursorLit = isLit;
    }

    // MARK: Keyboard focus

    /// <summary>A new view is not in the window yet. Then this happens as soon as it is.</summary>
    private void TakeKeyboard()
    {
        isWaitingForKeyboard = true;
        // Later than the updates of other views, because a dialog that just closed still blocks this one.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!isWaitingForKeyboard || !IsLoaded || !IsEnabled)
            {
                return;
            }
            isWaitingForKeyboard = false;
            Keyboard.Focus(this);
            isFocusRequested.Value = false;
        });
    }

    private void TakeKeyboardBack()
    {
        if (!IsEnabled)
        {
            return;
        }
        if (isWaitingForKeyboard)
        {
            TakeKeyboard();
        }
        if (!lostKeyboardToDialog)
        {
            return;
        }
        lostKeyboardToDialog = false;
        // The dialog is still there at this moment. After it is gone, something else may have the keyboard.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            bool hasSomeoneElse = Keyboard.FocusedElement is UIElement { IsVisible: true } and not Window;
            if (!hasSomeoneElse)
            {
                TakeKeyboard();
            }
        });
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs change)
    {
        base.OnGotKeyboardFocus(change);
        inputMethod.Start();
        KeyboardChanged(hasKeyboard: true);
        ReportKeyboard(isInTerminal: true);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs change)
    {
        base.OnLostKeyboardFocus(change);
        lostKeyboardToDialog = !IsEnabled;
        waitingPress = null;
        firstHalf = "";
        inputMethod.Stop();
        KeyboardChanged(hasKeyboard: false);
    }

    /// <summary>
    /// The terminal can lose the keyboard while it stays the chosen part of the window, because the
    /// user went to another app. This only happens when another part of the window is chosen.
    /// </summary>
    protected override void OnLostFocus(RoutedEventArgs change)
    {
        base.OnLostFocus(change);
        ReportKeyboard(isInTerminal: false);
    }

    private void KeyboardChanged(bool hasKeyboard)
    {
        // Some programs want to know this too.
        if (Engine is { } engine)
        {
            session.Send(engine.BytesForFocus(hasKeyboard));
        }
        RestartBlinking();
        DrawSoon();
    }

    private void ReportKeyboard(bool isInTerminal)
    {
        if (hasReportedKeyboard == isInTerminal)
        {
            return;
        }
        hasReportedKeyboard = isInTerminal;
        // The window may be updating its views right now.
        WindowThread.Post(() => onKeyboardChange(isInTerminal));
    }

    // MARK: Keys

    protected override void OnKeyDown(KeyEventArgs key)
    {
        waitingPress = null;
        Key pressedKey = key.Key == Key.System ? key.SystemKey : key.Key;
        // The input method of a language such as Japanese already has this key.
        bool isTaken = key.Key == Key.ImeProcessed;
        if (isTaken || OpensMenu(pressedKey) || ReadPress() is not { } press)
        {
            return;
        }
        if (UseShortcut(pressedKey))
        {
            key.Handled = true;
            return;
        }
        if (session.HasEnded)
        {
            if (pressedKey == Key.Return)
            {
                key.Handled = true;
                session.Restart();
            }
            return;
        }
        if (Engine is not { } engine)
        {
            return;
        }
        if (TerminalKeys.IsModifier(press.KeyCode))
        {
            isTypingCharacterNumber = false;
            // Not as typed text, because that would undo the selection before Ctrl+C can copy it.
            session.Send(engine.Bytes(press));
            return;
        }
        if (BelongsToWindows(press) || WindowsInput.IsWaitingForNextKey(press))
        {
            return;
        }

        HidePointer();
        bool isCommand = (press.Modifiers & (TerminalModifiers.Control | TerminalModifiers.Alt)) != 0;
        if (press.Text.Length > 0 && !isCommand)
        {
            // Windows sends the text next. It knows about accents that were typed before.
            waitingPress = press;
            return;
        }
        key.Handled = true;
        TypeKey(engine.Bytes(press));
    }

    protected override void OnKeyUp(KeyEventArgs key)
    {
        Key releasedKey = key.Key == Key.System ? key.SystemKey : key.Key;
        bool isTaken = key.Key == Key.ImeProcessed;
        if (isTaken || OpensMenu(releasedKey) || session.HasEnded || Engine is not { } engine
            || ReadPress() is not { } press)
        {
            return;
        }
        session.Send(engine.Bytes(press));
        // Windows types the character when Alt goes up. In all other cases it would open the menu of the window.
        bool isEndOfCharacterNumber = press.KeyCode == AltKey && isTypingCharacterNumber;
        key.Handled = !isEndOfCharacterNumber;
    }

    /// <summary>Null when this does not come from the keyboard.</summary>
    private static TerminalKeyPress? ReadPress()
    {
        MSG message = ComponentDispatcher.CurrentKeyboardMessage;
        if (message.message == 0)
        {
            return null;
        }
        return TerminalKeys.ReadMessage(message.wParam, message.lParam, CurrentModifiers());
    }

    private static TerminalModifiers CurrentModifiers()
    {
        ModifierKeys keys = Keyboard.Modifiers;
        var modifiers = TerminalModifiers.None;
        if (keys.HasFlag(ModifierKeys.Shift))
        {
            modifiers |= TerminalModifiers.Shift;
        }
        if (keys.HasFlag(ModifierKeys.Control))
        {
            modifiers |= TerminalModifiers.Control;
        }
        if (keys.HasFlag(ModifierKeys.Alt))
        {
            modifiers |= TerminalModifiers.Alt;
        }
        if (keys.HasFlag(ModifierKeys.Windows))
        {
            modifiers |= TerminalModifiers.Windows;
        }
        return modifiers;
    }

    /// <summary>The keys that open the right-click menu. RightClickMenu handles them.</summary>
    private static bool OpensMenu(Key key)
    {
        return key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
    }

    private bool BelongsToWindows(TerminalKeyPress press)
    {
        if (press.KeyCode == TextWithoutKey)
        {
            return true;
        }
        if (press.Modifiers != TerminalModifiers.Alt)
        {
            return false;
        }
        if (press.KeyCode is >= FirstNumberPadDigit and <= LastNumberPadDigit)
        {
            isTypingCharacterNumber = true;
            return true;
        }
        // These open the menu of the window and close it.
        return press.KeyCode is SpaceKey or F4Key;
    }

    /// <summary>
    /// The keys of Windows Terminal. Ctrl+C has two meanings: it copies when text is selected, and
    /// otherwise goes to the program, which usually stops.
    /// </summary>
    private bool UseShortcut(Key key)
    {
        bool hasControl = Keyboard.Modifiers == ModifierKeys.Control;
        bool hasShift = Keyboard.Modifiers == ModifierKeys.Shift;
        bool hasBoth = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        switch (key)
        {
            case Key.C when hasControl:
            case Key.Insert when hasControl:
                if (!Copy())
                {
                    return false;
                }
                // The next Ctrl+C has to reach the program.
                Engine?.ClearSelection();
                return true;
            case Key.C when hasBoth:
                Copy();
                return true;
            case Key.V when hasControl || hasBoth:
            case Key.Insert when hasShift:
                Paste();
                return true;
            case Key.A when hasBoth:
                Engine?.SelectAll();
                return true;
            case Key.K when hasBoth:
                WindowThread.Start(session.Clear);
                return true;
            default:
                return false;
        }
    }

    private void TypeKey(byte[] bytes)
    {
        session.Type(bytes);
        RestartBlinking();
    }

    private void HidePointer()
    {
        if (IsMouseOver)
        {
            Cursor = Cursors.None;
        }
    }

    // MARK: Text from Windows

    protected override void OnTextInput(TextCompositionEventArgs input)
    {
        TerminalKeyPress? press = waitingPress;
        waitingPress = null;
        string text = firstHalf + input.Text;
        firstHalf = "";
        if (text.Length == 0 || session.HasEnded || Engine is not { } engine)
        {
            return;
        }
        input.Handled = true;
        if (char.IsHighSurrogate(text[^1]))
        {
            firstHalf = text;
            return;
        }
        // Some programs want to know the key and not only the text. When Windows made something else
        // of it, such as a letter with an accent, only the text is right.
        bool isTextOfKey = press is not null && press.Text == text;
        TypeKey(isTextOfKey ? engine.Bytes(press!) : Encoding.UTF8.GetBytes(text));
    }

    private void ShowUnfinishedText(string text)
    {
        if (unfinishedText != text)
        {
            unfinishedText = text;
            DrawSoon();
        }
    }

    private void TypeFinishedText(string text)
    {
        if (!session.HasEnded)
        {
            TypeKey(Encoding.UTF8.GetBytes(text));
        }
    }

    /// <summary>Where Windows puts the list of choices for Japanese and similar languages.</summary>
    private Rect CursorPlaceInWindow()
    {
        return drawing.PlaceInWindow(screen.Cursor?.Column ?? 0, screen.Cursor?.Row ?? 0);
    }

    // MARK: Copy and paste

    /// <summary>Returns false when no text is selected.</summary>
    public bool Copy()
    {
        if (Engine?.SelectedText() is not { } text)
        {
            return false;
        }
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // Another app is using the clipboard right now. The selection stays, so the user can try again.
        }
        return true;
    }

    public void Paste()
    {
        string text;
        try
        {
            text = Clipboard.GetText();
        }
        catch (ExternalException)
        {
            // Another app is using the clipboard right now.
            return;
        }
        if (text.Length > 0
            && session.Paste(text, isAllowedToRunCommands: false) == TerminalEnginePasteResult.NeedsPermission)
        {
            onRiskyPaste(text);
        }
    }

    // MARK: Mouse

    /// <summary>The mouse also counts where nothing is drawn.</summary>
    protected override HitTestResult HitTestCore(PointHitTestParameters place)
    {
        return new PointHitTestResult(this, place.HitPoint);
    }

    protected override void OnMouseDown(MouseButtonEventArgs mouse)
    {
        base.OnMouseDown(mouse);
        if (mouse.ChangedButton == MouseButton.Middle)
        {
            pressedButton = TerminalMouseEventButton.Middle;
            CaptureMouse();
            Report(mouse, TerminalMouseEventAction.Press, TerminalMouseEventButton.Middle);
            return;
        }
        if (mouse.ChangedButton != MouseButton.Left)
        {
            return;
        }
        mouse.Handled = true;
        Keyboard.Focus(this);
        CaptureMouse();
        if (IsProgramUsingMouse)
        {
            pressedButton = TerminalMouseEventButton.Left;
            Report(mouse, TerminalMouseEventAction.Press, TerminalMouseEventButton.Left);
            return;
        }
        isSelecting = true;
        Engine?.StartSelection(drawing.PointAt(mouse), WindowsInput.SecondsBetweenClicks);
    }

    protected override void OnMouseMove(MouseEventArgs mouse)
    {
        base.OnMouseMove(mouse);
        Point place = mouse.GetPosition(this);
        if (place == lastMousePlace)
        {
            // WPF also sends this when something in the window moves under the mouse.
            return;
        }
        lastMousePlace = place;
        Cursor = Cursors.IBeam;
        if (!isSelecting)
        {
            Report(mouse, TerminalMouseEventAction.Move, pressedButton);
            return;
        }
        lastDragPoint = drawing.PointAt(mouse);
        isSelectingBlock = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        // Keeps scrolling while the mouse is held still above or below the terminal.
        selectionScrolling.IsEnabled = Engine?.MoveSelection(lastDragPoint, isSelectingBlock) == true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs mouse)
    {
        base.OnMouseUp(mouse);
        if (mouse.ChangedButton is not (MouseButton.Left or MouseButton.Middle))
        {
            return;
        }
        if (isSelecting && mouse.ChangedButton == MouseButton.Left)
        {
            StopSelecting();
        }
        else if (pressedButton is { } button)
        {
            Report(mouse, TerminalMouseEventAction.Release, button);
            pressedButton = null;
        }
        ReleaseMouseCapture();
    }

    /// <summary>Also happens when another window comes in front while a button is down.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs mouse)
    {
        base.OnLostMouseCapture(mouse);
        StopSelecting();
        pressedButton = null;
    }

    private void StopSelecting()
    {
        selectionScrolling.Stop();
        if (isSelecting)
        {
            isSelecting = false;
            Engine?.EndSelection();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs mouse)
    {
        base.OnMouseWheel(mouse);
        if (Engine is not { } engine)
        {
            return;
        }
        mouse.Handled = true;
        bool goesToProgram = IsProgramUsingMouse;
        // Programs decide themselves how far one step of the wheel goes.
        double rowsPerStep = goesToProgram ? 1 : RowsPerWheelStep();
        unusedScrollDistance += (double)mouse.Delta / Mouse.MouseWheelDeltaForOneLine * rowsPerStep;
        int rowCount = (int)unusedScrollDistance;
        if (rowCount == 0)
        {
            return;
        }
        unusedScrollDistance -= rowCount;

        if (goesToProgram)
        {
            var button = rowCount > 0 ? TerminalMouseEventButton.WheelUp : TerminalMouseEventButton.WheelDown;
            for (int i = 0; i < Math.Abs(rowCount); i++)
            {
                Report(mouse, TerminalMouseEventAction.Press, button);
            }
        }
        else if (engine.UsesWheelAsArrows)
        {
            PressArrow(isUp: rowCount > 0, Math.Abs(rowCount));
        }
        else
        {
            engine.Scroll(-rowCount);
        }
    }

    /// <summary>The user chooses this in the settings of Windows.</summary>
    private int RowsPerWheelStep()
    {
        const int wholeScreen = -1;
        int rowCount = SystemParameters.WheelScrollLines;
        return rowCount == wholeScreen ? Math.Max(screen.Rows.Count, 1) : rowCount;
    }

    private void PressArrow(bool isUp, int times)
    {
        if (Engine is not { } engine)
        {
            return;
        }
        int keyCode = isUp ? TerminalKeys.ArrowUp : TerminalKeys.ArrowDown;
        var press = new TerminalKeyPress(keyCode, "", "", TerminalModifiers.None, IsRepeat: false);
        byte[] bytes = engine.Bytes(press);
        for (int i = 0; i < times; i++)
        {
            session.Send(bytes);
        }
    }

    /// <summary>Shift always selects text, also in programs that want the clicks themselves.</summary>
    private bool IsProgramUsingMouse
    {
        get => Engine?.IsTrackingMouse == true && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    }

    private void Report(MouseEventArgs mouse, TerminalMouseEventAction action, TerminalMouseEventButton? button)
    {
        if (Engine is not { IsTrackingMouse: true } engine)
        {
            return;
        }
        var mouseEvent = new TerminalMouseEvent(action, button, drawing.PointAt(mouse), CurrentModifiers());
        session.Send(engine.Bytes(mouseEvent, isAnyButtonDown: pressedButton is not null));
    }

    // MARK: Screen readers

    protected override AutomationPeer OnCreateAutomationPeer() => new TerminalViewPeer(this);

    /// <summary>What is on the screen, as plain text.</summary>
    internal string ScreenText()
    {
        var text = new StringBuilder();
        foreach (TerminalRow row in screen.Rows)
        {
            int column = 0;
            foreach (TerminalCell cell in row.Cells)
            {
                int missingSpaces = cell.Column - column;
                text.Append(' ', Math.Max(missingSpaces, 0));
                text.Append(cell.Text.Length > 0 ? cell.Text : " ");
                column = cell.Column + cell.ColumnCount;
            }
            text.Append('\n');
        }
        return text.ToString().TrimEnd('\n');
    }
}

/// <summary>Tells screen readers that this is a field with text, and what it says.</summary>
internal sealed class TerminalViewPeer(TerminalView view) : FrameworkElementAutomationPeer(view), IValueProvider
{
    public bool IsReadOnly => true;
    public string Value => ((TerminalView)Owner).ScreenText();

    public void SetValue(string value) => throw new InvalidOperationException("The terminal only takes keys.");

    public override object? GetPattern(PatternInterface pattern)
    {
        return pattern == PatternInterface.Value ? this : base.GetPattern(pattern);
    }

    protected override string GetClassNameCore() => nameof(TerminalView);
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
}

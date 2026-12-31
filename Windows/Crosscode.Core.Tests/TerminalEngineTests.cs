using System.Diagnostics;
using System.Text;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>Keeps what the engine sends back to the program.</summary>
internal sealed class ReplyRecorder
{
    private readonly Lock changeLock = new();
    private readonly List<byte> data = [];

    public void Add(byte[] reply)
    {
        lock (changeLock)
        {
            data.AddRange(reply);
        }
    }

    public string Text
    {
        get
        {
            lock (changeLock)
            {
                return Encoding.UTF8.GetString(data.ToArray());
            }
        }
    }
}

public sealed class TerminalEngineTests
{
    private const int CellWidth = 10;
    private const int CellHeight = 20;
    private const int CKey = 'C';
    private static readonly TerminalColor Red = new(200, 1, 2);
    private static readonly TerminalColor Ink = new(10, 11, 12);
    private static readonly TerminalColor Paper = new(250, 251, 252);

    private static TerminalEngine MakeEngine(int columns = 20, int rows = 5)
    {
        Assert.SkipUnless(GhosttyLibrary.IsAvailable, "There is no Ghostty library for this computer in the folder Native.");
        var engine = new TerminalEngine(new TerminalGeometry(columns, rows, CellWidth, CellHeight));
        ValueList<TerminalColor> named = Enumerable.Repeat(Ink, 16).ToValueList().Replacing(1, Red);
        engine.SetColors(new TerminalColors { Text = Ink, Background = Paper, Named = named, IsDark = false });
        return engine;
    }

    private static byte[] Data(string text) => Encoding.UTF8.GetBytes(text);

    private static string TextOf(TerminalRow row)
    {
        string line = "";
        foreach (TerminalCell cell in row.Cells)
        {
            line = line.PadRight(cell.Column) + cell.Text;
        }
        return line;
    }

    private static TerminalPoint Point(int column, int row)
    {
        const double middle = 0.5;
        return new TerminalPoint((column + middle) * CellWidth, (row + middle) * CellHeight);
    }

    private static TerminalKeyPress Key(
        int keyCode, string text = "", TerminalModifiers modifiers = TerminalModifiers.None)
    {
        return new TerminalKeyPress(keyCode, text, text.ToLowerInvariant(), modifiers, IsRepeat: false);
    }

    /// <summary>What a key sends, as text, because a wrong one is easier to read that way.</summary>
    private static string Sent(TerminalEngine engine, TerminalKeyPress press)
    {
        return Encoding.UTF8.GetString(engine.Bytes(press));
    }

    [Fact]
    public void ShowsTextAndTheCursor()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("hello\r\nworld"));
        TerminalScreen screen = engine.Screen();

        Assert.Equal(5, screen.Rows.Count);
        Assert.Equal("hello", TextOf(screen.Rows[0]));
        Assert.Equal("world", TextOf(screen.Rows[1]));
        Assert.Equal(new TerminalCursor(5, 1, TerminalCursorShape.Block), screen.Cursor);
    }

    [Fact]
    public void UsesTheThemeAndProgramColors()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("a\u001b[31;1mb\u001b[0;7mc\u001b[0;38;2;1;2;3md\u001b[0;41m \u001b[0m"));
        ValueList<TerminalCell> cells = engine.Screen().Rows[0].Cells;

        Assert.Equal(5, cells.Count);
        Assert.Equal(new TerminalTextStyle(Ink), cells[0].Style);
        Assert.Equal(Red, cells[1].Style.Color);
        Assert.True(cells[1].Style.IsBold);
        Assert.Equal(Paper, cells[2].Style.Color);
        Assert.Equal(Ink, cells[2].Style.Background);
        Assert.Equal(new TerminalColor(1, 2, 3), cells[3].Style.Color);
        Assert.Equal("", cells[4].Text);
        Assert.Equal(Red, cells[4].Style.Background);
    }

    [Fact]
    public void ReadsEveryTextStyle()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("\u001b[3ma\u001b[0;2mb\u001b[0;4mc\u001b[0;9md\u001b[0;8;41me\u001b[0;4:3mf"));
        ValueList<TerminalCell> cells = engine.Screen().Rows[0].Cells;

        Assert.Equal(new TerminalTextStyle(Ink) { IsItalic = true }, cells[0].Style);
        Assert.Equal(new TerminalTextStyle(Ink) { IsFaint = true }, cells[1].Style);
        Assert.Equal(new TerminalTextStyle(Ink) { IsUnderlined = true }, cells[2].Style);
        Assert.Equal(new TerminalTextStyle(Ink) { IsStruckThrough = true }, cells[3].Style);
        // Hidden text keeps only its background.
        Assert.Equal("", cells[4].Text);
        Assert.Equal(new TerminalTextStyle(Ink) { IsUnderlined = true }, cells[5].Style);
    }

    [Fact]
    public void ChangingTheThemeRecolorsOldText()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("a\u001b[31mb"));
        engine.Screen();
        var blue = new TerminalColor(0, 0, 255);
        engine.SetColors(new TerminalColors
        {
            Text = Paper, Background = Ink, Named = Enumerable.Repeat(blue, 16).ToValueList(), IsDark = true
        });
        ValueList<TerminalCell> cells = engine.Screen().Rows[0].Cells;
        Assert.Equal(Paper, cells[0].Style.Color);
        Assert.Equal(blue, cells[1].Style.Color);
    }

    [Fact]
    public void KeepsWideAndCombinedCharactersTogether()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("\u4f60e\u0301x"));
        ValueList<TerminalCell> cells = engine.Screen().Rows[0].Cells;

        Assert.Equal([0, 2, 3], cells.Select(cell => cell.Column));
        Assert.Equal([2, 1, 1], cells.Select(cell => cell.ColumnCount));
        Assert.Equal(2, cells[1].Text.EnumerateRunes().Count());
    }

    [Fact]
    public void AnswersQuestionsFromPrograms()
    {
        TerminalEngine engine = MakeEngine();
        var replies = new ReplyRecorder();
        engine.OnReply = replies.Add;
        engine.Receive(Data("ab\u001b[6n\u001b[c\u001b[18t\u001b]11;?\a"));

        Assert.Contains("\u001b[1;3R", replies.Text);
        Assert.Contains("\u001b[?62;22c", replies.Text);
        Assert.Contains("\u001b[8;5;20t", replies.Text);
        Assert.Contains("rgb:fafa/fbfb/fcfc", replies.Text);
    }

    [Fact]
    public void TellsProgramsWhetherTheThemeIsDark()
    {
        TerminalEngine engine = MakeEngine();
        var replies = new ReplyRecorder();
        engine.OnReply = replies.Add;
        engine.Receive(Data("\u001b[?996n"));
        Assert.Equal("\u001b[?997;2n", replies.Text);
    }

    /// <summary>The console of Windows asks something right away, before the app has connected everything.</summary>
    [Fact]
    public void KeepsAnswersUntilSomeoneListens()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("\u001b[c"));
        var replies = new ReplyRecorder();
        engine.OnReply = replies.Add;
        Assert.Equal("\u001b[?62;22c", replies.Text);
    }

    [Fact]
    public void ReportsTheTitle()
    {
        TerminalEngine engine = MakeEngine();
        string? title = null;
        engine.OnTitleChange = newTitle => title = newTitle;
        engine.Receive(Data("\u001b]0;my program\a"));
        Assert.Equal("my program", title);
    }

    [Fact]
    public void KeepsLinesThatScrolledAway()
    {
        TerminalEngine engine = MakeEngine();
        const int lineCount = 3000;
        for (int i = 1; i <= lineCount; i++)
        {
            engine.Receive(Data($"{i}\r\n"));
        }
        TerminalScreen screen = engine.Screen();
        Assert.Equal(lineCount + 1, screen.TotalRowCount);
        Assert.Equal(lineCount + 1 - 5, screen.RowsAbove);

        engine.Scroll(-10);
        screen = engine.Screen();
        Assert.Equal("2987", TextOf(screen.Rows[0]));
        Assert.Null(screen.Cursor);

        engine.ScrollToBottom();
        Assert.Equal("2997", TextOf(engine.Screen().Rows[0]));
    }

    [Fact]
    public void ClearKeepsOnlyTheCursorLine()
    {
        TerminalEngine engine = MakeEngine();
        for (int i = 1; i <= 30; i++)
        {
            engine.Receive(Data($"{i}\r\n"));
        }
        engine.Receive(Data("prompt> ab"));
        engine.Clear();
        TerminalScreen screen = engine.Screen();
        Assert.Equal("prompt> ab", TextOf(screen.Rows[0]));
        Assert.True(screen.Rows[1].Cells.IsEmpty);
        Assert.Equal(new TerminalCursor(10, 0, TerminalCursorShape.Block), screen.Cursor);
        Assert.Equal(5, screen.TotalRowCount);
    }

    [Fact]
    public void ClearingScrolledLinesKeepsTheScreen()
    {
        TerminalEngine engine = MakeEngine();
        for (int i = 1; i <= 30; i++)
        {
            engine.Receive(Data($"{i}\r\n"));
        }
        engine.ClearScrolledLines();
        TerminalScreen screen = engine.Screen();
        Assert.Equal("27", TextOf(screen.Rows[0]));
        Assert.Equal(5, screen.TotalRowCount);
    }

    [Fact]
    public void BreaksLinesAgainAfterAResize()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("abcdefghij"));
        engine.Resize(new TerminalGeometry(5, 4, CellWidth, CellHeight));
        TerminalScreen screen = engine.Screen();
        Assert.Equal(4, screen.Rows.Count);
        Assert.Equal("abcde", TextOf(screen.Rows[0]));
        Assert.Equal("fghij", TextOf(screen.Rows[1]));
    }

    [Fact]
    public void TurnsKeysIntoBytes()
    {
        TerminalEngine engine = MakeEngine();

        Assert.Equal("c", Sent(engine, Key(CKey, "c")));
        Assert.Equal("C", Sent(engine, Key(CKey, "C", TerminalModifiers.Shift)));
        Assert.Equal("\u0003", Sent(engine, Key(CKey, "c", TerminalModifiers.Control)));
        Assert.Equal("\r", Sent(engine, Key(TerminalKeys.Enter)));
        Assert.Equal("\u007f", Sent(engine, Key(TerminalKeys.Backspace)));
        Assert.Equal("\u001b[3~", Sent(engine, Key(TerminalKeys.Delete)));
        Assert.Equal("\u001b[A", Sent(engine, Key(TerminalKeys.ArrowUp)));
        Assert.Equal("\u001b[1;3D", Sent(engine, Key(TerminalKeys.ArrowLeft, "", TerminalModifiers.Alt)));

        // Programs know Alt as Escape before the letter. Shift still counts.
        Assert.Equal("\u001bc", Sent(engine, Key(CKey, "c", TerminalModifiers.Alt)));
        Assert.Equal("\u001bC", Sent(engine, Key(CKey, "C", TerminalModifiers.Alt | TerminalModifiers.Shift)));

        // AltGr and Q types a sign of its own on a German keyboard.
        var special = new TerminalKeyPress('Q', "@", "q", TerminalModifiers.AltGr, IsRepeat: false);
        Assert.Equal("@", Sent(engine, special));

        // Editors ask for a different form of the arrow keys.
        engine.Receive(Data("\u001b[?1h"));
        Assert.Equal("\u001bOA", Sent(engine, Key(TerminalKeys.ArrowUp)));
    }

    [Fact]
    public void SendsNothingWhenAKeyGoesUpOrOnlyShiftIsPressed()
    {
        TerminalEngine engine = MakeEngine();
        const int shift = 0xA0;
        Assert.Equal("", Sent(engine, Key(CKey, "c") with { IsRelease = true }));
        Assert.Equal("", Sent(engine, Key(shift, "", TerminalModifiers.Shift)));
        Assert.True(TerminalKeys.IsModifier(shift));
        Assert.False(TerminalKeys.IsModifier(CKey));
    }

    /// <summary>The numbers are: key code, scan code, character, down or up, modifiers, and how often.</summary>
    [Fact]
    public void SendsWholeWindowsKeysWhenTheConsoleAsks()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("\u001b[?9001h"));

        TerminalKeyPress letter = Key(CKey, "c") with { ScanCode = 0x2E };
        Assert.Equal("\u001b[67;46;99;1;0;1_", Sent(engine, letter));
        Assert.Equal("\u001b[67;46;99;0;0;1_", Sent(engine, letter with { IsRelease = true }));
        Assert.Equal("\u001b[67;46;3;1;8;1_", Sent(engine, letter with { Modifiers = TerminalModifiers.Control }));

        TerminalKeyPress shiftEnter = Key(TerminalKeys.Enter, "", TerminalModifiers.Shift) with { ScanCode = 0x1C };
        Assert.Equal("\u001b[13;28;13;1;16;1_", Sent(engine, shiftEnter));

        TerminalKeyPress up = Key(TerminalKeys.ArrowUp) with { ScanCode = 0x48, IsExtended = true };
        Assert.Equal("\u001b[38;72;0;1;256;1_", Sent(engine, up));

        // Windows says AltGr with the right Alt key and the left Control key.
        var special = new TerminalKeyPress('Q', "@", "q", TerminalModifiers.AltGr, IsRepeat: false) { ScanCode = 0x10 };
        Assert.Equal("\u001b[81;16;64;1;9;1_", Sent(engine, special));

        // The left and the right Shift key have the same key code in what programs get.
        const int leftShift = 0xA0;
        TerminalKeyPress shift = Key(leftShift, "", TerminalModifiers.Shift) with { ScanCode = 0x2A };
        Assert.Equal("\u001b[16;42;0;1;16;1_", Sent(engine, shift));
    }

    [Theory]
    [InlineData('Q', 0x1E, false, "A")] // the key next to Caps Lock on a French keyboard
    [InlineData('Q', 0, false, "Q")]
    [InlineData(0xBA, 0, false, "Semicolon")]
    [InlineData(TerminalKeys.Home, 0x47, true, "Home")]
    [InlineData(TerminalKeys.Home, 0x47, false, "NumpadHome")]
    [InlineData(TerminalKeys.Home, 0, false, "Home")]
    [InlineData(TerminalKeys.Enter, 0x1C, true, "NumpadEnter")]
    [InlineData(0x11, 0x1D, true, "ControlRight")]
    [InlineData(0x10, 0x36, false, "ShiftRight")]
    [InlineData(0x67, 0x47, false, "Numpad7")]
    [InlineData(0x7B, 0x58, false, "F12")]
    [InlineData(0xAE, 0x2E, true, "Unidentified")] // turns the sound down
    public void KnowsWhereKeysAre(int keyCode, int scanCode, bool isExtended, string expected)
    {
        TerminalKeyPress press = Key(keyCode) with { ScanCode = scanCode, IsExtended = isExtended };
        Assert.Equal(expected, TerminalKeys.KeyFor(press).ToString());
    }

    [Fact]
    public void ReadsKeyboardMessages()
    {
        const long wasDown = 1L << 30;
        const long isUp = 1L << 31;
        const long upKey = 0x0148_0001;
        TerminalKeyPress press = TerminalKeys.ReadMessage(TerminalKeys.ArrowUp, (nint)upKey, TerminalModifiers.Shift);
        Assert.Equal(TerminalKeys.ArrowUp, press.KeyCode);
        Assert.Equal(0x48, press.ScanCode);
        Assert.True(press.IsExtended);
        Assert.False(press.IsRepeat);
        Assert.False(press.IsRelease);
        Assert.Equal("", press.Text);
        Assert.Equal(TerminalModifiers.Shift, press.Modifiers);

        Assert.True(TerminalKeys.ReadMessage(TerminalKeys.ArrowUp, (nint)(upKey | wasDown), 0).IsRepeat);
        TerminalKeyPress release = TerminalKeys.ReadMessage(TerminalKeys.ArrowUp, unchecked((nint)(upKey | wasDown | isUp)), 0);
        Assert.True(release.IsRelease);
        Assert.False(release.IsRepeat);
    }

    [Fact]
    public void AsksWindowsWhatAKeyTypes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows can tell what a key types.");
        const int spaceScanCode = 0x39;
        Assert.Equal(" ", TerminalKeys.TextOf(TerminalKeys.Space, spaceScanCode, TerminalModifiers.None));
        Assert.Equal("", TerminalKeys.TextOf(TerminalKeys.ArrowUp, 0x48, TerminalModifiers.None));
        Assert.Equal("", TerminalKeys.TextOf(TerminalKeys.Enter, 0x1C, TerminalModifiers.None));
        const int numberPad7 = 0x67;
        Assert.Equal("7", TerminalKeys.TextOf(numberPad7, 0x47, TerminalModifiers.None));
    }

    [Fact]
    public void TellsProgramsAboutTheMouseOnlyWhenTheyAsk()
    {
        TerminalEngine engine = MakeEngine();
        var click = new TerminalMouseEvent(
            TerminalMouseEventAction.Press, TerminalMouseEventButton.Left, Point(3, 1), TerminalModifiers.None);
        Assert.False(engine.IsTrackingMouse);
        Assert.Empty(engine.Bytes(click, isAnyButtonDown: true));

        engine.Receive(Data("\u001b[?1000h\u001b[?1006h"));
        Assert.True(engine.IsTrackingMouse);
        Assert.Equal(Data("\u001b[<0;4;2M"), engine.Bytes(click, isAnyButtonDown: true));
        var wheel = new TerminalMouseEvent(
            TerminalMouseEventAction.Press, TerminalMouseEventButton.WheelUp, Point(0, 0), TerminalModifiers.None);
        Assert.Equal(Data("\u001b[<64;1;1M"), engine.Bytes(wheel, isAnyButtonDown: false));
    }

    [Fact]
    public void TellsProgramsAboutTheFocusOnlyWhenTheyAsk()
    {
        TerminalEngine engine = MakeEngine();
        Assert.Empty(engine.BytesForFocus(isFocused: true));
        engine.Receive(Data("\u001b[?1004h"));
        Assert.Equal(Data("\u001b[I"), engine.BytesForFocus(isFocused: true));
        Assert.Equal(Data("\u001b[O"), engine.BytesForFocus(isFocused: false));
    }

    [Fact]
    public void SelectsByDraggingAndDoubleClicking()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("one two three\r\nsecond line"));
        engine.Screen();

        engine.StartSelection(new TerminalPoint(41, 5), repeatIntervalSeconds: 0.5);
        Assert.Null(engine.SelectedText());
        Assert.False(engine.MoveSelection(new TerminalPoint(69, 5), isBlock: false));
        engine.EndSelection();
        Assert.Equal("two", engine.SelectedText());
        Assert.Equal(new TerminalColumnRange(4, 6), engine.Screen().Rows[0].SelectedColumns);

        engine.ClearSelection();
        Assert.Null(engine.SelectedText());
        Assert.Null(engine.Screen().Rows[0].SelectedColumns);

        TerminalPoint onThree = Point(10, 0);
        for (int i = 0; i < 2; i++)
        {
            engine.StartSelection(onThree, repeatIntervalSeconds: 0.5);
            engine.EndSelection();
        }
        Assert.Equal("three", engine.SelectedText());
    }

    [Fact]
    public void ScrollsWhileSelectingPastTheTop()
    {
        TerminalEngine engine = MakeEngine();
        for (int i = 1; i <= 30; i++)
        {
            engine.Receive(Data($"{i}\r\n"));
        }
        engine.Screen();
        int rowsAbove = engine.Screen().RowsAbove;
        var aboveTop = new TerminalPoint(5, -30);

        engine.StartSelection(Point(1, 2), repeatIntervalSeconds: 0.5);
        Assert.True(engine.MoveSelection(aboveTop, isBlock: false));
        engine.ScrollSelection(aboveTop, isBlock: false);
        engine.EndSelection();
        Assert.Equal(rowsAbove - 1, engine.Screen().RowsAbove);
        Assert.StartsWith("26\n27", engine.SelectedText());
    }

    [Fact]
    public void CopiesABrokenLineAsOneLine()
    {
        TerminalEngine engine = MakeEngine(columns: 5);
        engine.Receive(Data("abcdefgh"));
        engine.SelectAll();
        Assert.Equal("abcdefgh", engine.SelectedText());
    }

    [Fact]
    public void AsksBeforePastingCommands()
    {
        TerminalEngine engine = MakeEngine();
        var sent = new ReplyRecorder();
        engine.OnReply = sent.Add;

        Assert.Equal(TerminalEnginePasteResult.Pasted, engine.Paste("ls", isAllowedToRunCommands: false));
        Assert.Equal("ls", sent.Text);
        Assert.Equal(
            TerminalEnginePasteResult.NeedsPermission, engine.Paste("one\ntwo\n", isAllowedToRunCommands: false));
        Assert.Equal("ls", sent.Text);
        Assert.Equal(TerminalEnginePasteResult.Pasted, engine.Paste("one\ntwo\n", isAllowedToRunCommands: true));
        Assert.Equal("lsone\rtwo\r", sent.Text);
        // Lines from Windows programs end with two characters, and still count as one line end.
        Assert.Equal(TerminalEnginePasteResult.Pasted, engine.Paste("three\r\n", isAllowedToRunCommands: true));
        Assert.Equal("lsone\rtwo\rthree\r", sent.Text);

        // Shells such as zsh turn on a mode that marks pasted text, so nothing runs by itself.
        engine.Receive(Data("\u001b[?2004h"));
        Assert.Equal(TerminalEnginePasteResult.Pasted, engine.Paste("a\nb", isAllowedToRunCommands: false));
        Assert.EndsWith("\u001b[200~a\nb\u001b[201~", sent.Text);
        Assert.Equal(
            TerminalEnginePasteResult.NeedsPermission,
            engine.Paste("a\u001b[201~\nrm", isAllowedToRunCommands: false));
    }

    [Fact]
    public void WaitsWhileAProgramIsDrawing()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("before"));
        engine.Screen();
        engine.Receive(Data("\u001b[?2026h\r after"));
        Assert.Equal("before", TextOf(engine.Screen().Rows[0]));
        engine.Receive(Data("\u001b[?2026l"));
        Assert.Equal(" after", TextOf(engine.Screen().Rows[0]));
    }

    [Fact]
    public void KnowsWhenAProgramTakesTheWholeScreen()
    {
        TerminalEngine engine = MakeEngine();
        engine.Receive(Data("shell"));
        Assert.False(engine.IsFullScreenProgram);
        engine.Receive(Data("\u001b[?1049h"));
        Assert.True(engine.IsFullScreenProgram);
        Assert.True(engine.UsesWheelAsArrows);
        engine.Receive(Data("\u001b[?1049l"));
        Assert.Equal("shell", TextOf(engine.Screen().Rows[0]));
    }

    /// <summary>A program can print a lot at once, and the app has to keep up.</summary>
    [Fact]
    public void ReadsLotsOfOutputQuickly()
    {
        TerminalEngine engine = MakeEngine(columns: 200, rows: 60);
        string line = "\u001b[32m" + string.Concat(Enumerable.Repeat("word ", 38)) + "\u001b[0m\r\n";
        byte[] chunk = Data(string.Concat(Enumerable.Repeat(line, 300)));
        var time = Stopwatch.StartNew();
        for (int i = 0; i < 50; i++)
        {
            engine.Receive(chunk);
            engine.Screen();
        }
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(5), $"It took {time.Elapsed}.");
    }

    /// <summary>The library frees its memory when nobody uses a terminal any more, also while others still run.</summary>
    [Fact]
    public void CleansUpTerminalsThatAreGone()
    {
        TerminalEngine engine = MakeEngine();
        for (int i = 0; i < 50; i++)
        {
            MakeEngine().Receive(Data("text"));
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        engine.Receive(Data("still here"));
        Assert.Equal("still here", TextOf(engine.Screen().Rows[0]));
    }
}

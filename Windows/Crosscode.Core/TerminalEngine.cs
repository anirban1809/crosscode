using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Crosscode.Core;

public enum TerminalEnginePasteResult
{
    Pasted,
    /// <summary>The text would run commands right away. Ask the user first.</summary>
    NeedsPermission,
    Failed
}

/// <summary>
/// Keeps track of what is on a terminal's screen.
///
/// Programs draw in a terminal by mixing special codes into the text they print, such
/// as "move to line 3" or "use red". The Ghostty library understands these codes. This
/// class wraps it, so that the rest of Crosscode never deals with the library itself.
///
/// The shell's output arrives on a background thread while the app draws on the main
/// one, so everything here waits for its turn with a lock.
/// </summary>
public sealed unsafe class TerminalEngine
{
    private readonly Lock changeLock = new();
    private readonly IntPtr terminal;
    private readonly IntPtr renderState;
    private readonly IntPtr rowReader;
    private readonly IntPtr cellReader;
    private readonly IntPtr keyEncoder;
    private readonly IntPtr keyEvent;
    private readonly IntPtr mouseEncoder;
    private readonly IntPtr mouseEvent;
    private readonly IntPtr selection;

    /// <summary>
    /// The library hands this back to the functions it calls, so they can find this object again.
    /// It is a weak one: it does not keep a terminal in memory that nobody uses any more.
    /// </summary>
    private readonly GCHandle owner;

    private TerminalGeometry geometry;
    private TerminalColors? colors;
    private TerminalScreen lastScreen = new();

    private Action<byte[]>? onReply;

    // The library calls back while the lock is held. These keep what it said until the
    // lock is free again, so that the handlers can safely use the engine.
    private readonly List<byte> waitingReply = [];
    private string? waitingTitle;

    /// <summary>
    /// Runs while a program asks for no drawing, because it is in the middle of an update.
    /// Null when it does not.
    /// </summary>
    private Stopwatch? pauseTime;

    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(1);
    private const int ScrollbackLines = 10_000;
    private const int ScrollbackBytes = 20_000_000;
    private const int EncodedInputSize = 256;
    private const int PaletteSize = 256;

    /// <summary>
    /// Bytes the terminal wants to send to the program, such as the answer to "where is the cursor?".
    /// The console of Windows asks something before it shows anything. So answers from before
    /// this was set are kept, and arrive as soon as it is set.
    /// </summary>
    public Action<byte[]>? OnReply
    {
        get => onReply;
        set
        {
            onReply = value;
            WithLibrary(() => { });
        }
    }

    /// <summary>There may be something new to draw.</summary>
    public Action? OnChange { get; set; }

    /// <summary>The running program chose a new title.</summary>
    public Action<string>? OnTitleChange { get; set; }

    public TerminalEngine(TerminalGeometry geometry)
    {
        this.geometry = geometry;
        if (!GhosttyLibrary.IsAvailable)
        {
            throw new CrosscodeError(
                "Could not start the terminal, because a part of Crosscode is missing. Install Crosscode again.");
        }
        IntPtr standard = IntPtr.Zero;
        GhosttyLibrary.TerminalNew(standard, out terminal, (ushort)geometry.Columns, (ushort)geometry.Rows);
        GhosttyLibrary.RenderStateNew(standard, out renderState);
        GhosttyLibrary.RowReaderNew(standard, out rowReader);
        GhosttyLibrary.CellReaderNew(standard, out cellReader);
        GhosttyLibrary.KeyEncoderNew(standard, out keyEncoder);
        GhosttyLibrary.KeyEventNew(standard, out keyEvent);
        GhosttyLibrary.MouseEncoderNew(standard, out mouseEncoder);
        GhosttyLibrary.MouseEventNew(standard, out mouseEvent);
        GhosttyLibrary.GestureNew(standard, out selection);
        // .NET can't see how much memory the library uses. This makes it clean up sooner.
        GC.AddMemoryPressure(ScrollbackBytes);

        IntPtr[] parts = [
            terminal, renderState, rowReader, cellReader, keyEncoder, keyEvent, mouseEncoder, mouseEvent, selection
        ];
        if (parts.Contains(IntPtr.Zero))
        {
            // The library only fails here when the computer is out of memory.
            throw new CrosscodeError("Could not start the terminal. The computer may be low on memory.");
        }
        owner = GCHandle.Alloc(this, GCHandleType.Weak);
        SetUpTerminal();
    }

    /// <summary>Runs when nothing uses this terminal any more. Freeing a part that was never made does nothing.</summary>
    ~TerminalEngine()
    {
        if (!GhosttyLibrary.IsAvailable)
        {
            return;
        }
        GhosttyLibrary.GestureFree(selection, terminal);
        GhosttyLibrary.MouseEventFree(mouseEvent);
        GhosttyLibrary.MouseEncoderFree(mouseEncoder);
        GhosttyLibrary.KeyEventFree(keyEvent);
        GhosttyLibrary.KeyEncoderFree(keyEncoder);
        GhosttyLibrary.CellReaderFree(cellReader);
        GhosttyLibrary.RowReaderFree(rowReader);
        GhosttyLibrary.RenderStateFree(renderState);
        GhosttyLibrary.TerminalFree(terminal);
        if (owner.IsAllocated)
        {
            owner.Free();
        }
        GC.RemoveMemoryPressure(ScrollbackBytes);
    }

    private void SetUpTerminal()
    {
        nuint lines = ScrollbackLines;
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.ScrollbackLines, &lines);
        // Without this the library keeps only about one page of lines.
        nuint bytes = ScrollbackBytes;
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.ScrollbackBytes, &bytes);
        if (OperatingSystem.IsWindows())
        {
            // The console of Windows keeps its own copy of the screen, without the lines that
            // scrolled away. After making the window taller, both have to agree on what is where.
            bool bringsLinesBack = false;
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.ResizeBringsLinesBack, &bringsLinesBack);
        }
        ResizeTerminal();

        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Owner, (void*)GCHandle.ToIntPtr(owner));
        delegate* unmanaged<IntPtr, IntPtr, byte*, nuint, void> reply = &LibraryReplied;
        delegate* unmanaged<IntPtr, IntPtr, void> titleChange = &LibraryChangedTitle;
        delegate* unmanaged<IntPtr, IntPtr, byte, void> pause = &LibraryPausedDrawing;
        delegate* unmanaged<IntPtr, IntPtr, GhosttySizeAnswer*, byte> sizeQuestion = &LibraryAskedForSize;
        delegate* unmanaged<IntPtr, IntPtr, GhosttyColorScheme*, byte> colorQuestion = &LibraryAskedForColorScheme;
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.OnReply, reply);
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.OnTitleChange, titleChange);
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.OnPause, pause);
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.OnSizeQuestion, sizeQuestion);
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.OnColorSchemeQuestion, colorQuestion);
    }

    // MARK: Called by the library

    [UnmanagedCallersOnly]
    private static void LibraryReplied(IntPtr terminal, IntPtr owner, byte* bytes, nuint count)
    {
        if (bytes is not null)
        {
            Find(owner)?.waitingReply.AddRange(new ReadOnlySpan<byte>(bytes, (int)count));
        }
    }

    [UnmanagedCallersOnly]
    private static void LibraryChangedTitle(IntPtr terminal, IntPtr owner)
    {
        if (Find(owner) is { } engine)
        {
            engine.waitingTitle = engine.ReadTitle();
        }
    }

    [UnmanagedCallersOnly]
    private static void LibraryPausedDrawing(IntPtr terminal, IntPtr owner, byte isPaused)
    {
        Find(owner)?.PauseDrawing(isPaused != 0);
    }

    // The next two return one when they gave an answer, and zero when they have none.

    [UnmanagedCallersOnly]
    private static byte LibraryAskedForSize(IntPtr terminal, IntPtr owner, GhosttySizeAnswer* answer)
    {
        if (Find(owner) is not { } engine || answer is null)
        {
            return 0;
        }
        answer->Columns = (ushort)engine.geometry.Columns;
        answer->Rows = (ushort)engine.geometry.Rows;
        answer->CellWidth = (uint)engine.geometry.CellWidth;
        answer->CellHeight = (uint)engine.geometry.CellHeight;
        return 1;
    }

    [UnmanagedCallersOnly]
    private static byte LibraryAskedForColorScheme(IntPtr terminal, IntPtr owner, GhosttyColorScheme* answer)
    {
        if (Find(owner)?.colors is not { } colors || answer is null)
        {
            return 0;
        }
        *answer = colors.IsDark ? GhosttyColorScheme.Dark : GhosttyColorScheme.Light;
        return 1;
    }

    private static TerminalEngine? Find(IntPtr owner)
    {
        return owner == IntPtr.Zero ? null : GCHandle.FromIntPtr(owner).Target as TerminalEngine;
    }

    /// <summary>Does something with the library while nothing else can, and then passes on what it said.</summary>
    private void WithLibrary(Action work)
    {
        WithLibrary(() =>
        {
            work();
            return true;
        });
    }

    private Result WithLibrary<Result>(Func<Result> work)
    {
        Result result;
        byte[] reply = [];
        string? title;
        Action<byte[]>? replyHandler;
        lock (changeLock)
        {
            result = work();
            replyHandler = onReply;
            if (replyHandler is not null)
            {
                reply = waitingReply.ToArray();
                waitingReply.Clear();
            }
            title = waitingTitle;
            waitingTitle = null;
        }

        if (reply.Length > 0)
        {
            replyHandler?.Invoke(reply);
        }
        if (title is not null)
        {
            OnTitleChange?.Invoke(title);
        }
        // Keeps this object, and with it the library's memory, until the work is really done.
        GC.KeepAlive(this);
        return result;
    }

    // MARK: Output from the shell

    public void Receive(byte[] output)
    {
        WithLibrary(() =>
        {
            fixed (byte* bytes = output)
            {
                GhosttyLibrary.TerminalWrite(terminal, bytes, (nuint)output.Length);
            }
        });
        OnChange?.Invoke();
    }

    private string ReadTitle()
    {
        GhosttyText title;
        if (GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.Title, &title) != GhosttyResult.Success)
        {
            return "";
        }
        return Encoding.UTF8.GetString(title.Start, (int)title.Length);
    }

    private void PauseDrawing(bool isPaused)
    {
        if (!isPaused)
        {
            pauseTime = null;
            return;
        }
        pauseTime = Stopwatch.StartNew();
        // A program that stops halfway must not leave the terminal frozen.
        var weakEngine = new WeakReference<TerminalEngine>(this);
        _ = Task.Delay(LongestPause).ContinueWith(_ =>
        {
            if (weakEngine.TryGetTarget(out TerminalEngine? engine))
            {
                engine.OnChange?.Invoke();
            }
        }, TaskScheduler.Default);
    }

    // MARK: Size and colors

    public void Resize(TerminalGeometry newGeometry)
    {
        WithLibrary(() =>
        {
            if (newGeometry == geometry)
            {
                return;
            }
            geometry = newGeometry;
            ResizeTerminal();
        });
        OnChange?.Invoke();
    }

    private void ResizeTerminal()
    {
        GhosttyLibrary.TerminalResize(
            terminal, (ushort)geometry.Columns, (ushort)geometry.Rows,
            (uint)geometry.CellWidth, (uint)geometry.CellHeight);

        var size = new GhosttyMouseSize
        {
            StructSize = (nuint)sizeof(GhosttyMouseSize),
            ScreenWidth = (uint)(geometry.Columns * geometry.CellWidth),
            ScreenHeight = (uint)(geometry.Rows * geometry.CellHeight),
            CellWidth = (uint)geometry.CellWidth,
            CellHeight = (uint)geometry.CellHeight
        };
        GhosttyLibrary.MouseEncoderSet(mouseEncoder, GhosttyMouseEncoderOption.Size, &size);
        // The mouse sends many moves inside one cell. Programs only want to hear about new cells.
        bool skipsSameCell = true;
        GhosttyLibrary.MouseEncoderSet(mouseEncoder, GhosttyMouseEncoderOption.SkipsSameCell, &skipsSameCell);
    }

    public void SetColors(TerminalColors newColors)
    {
        WithLibrary(() =>
        {
            if (newColors == colors)
            {
                return;
            }
            colors = newColors;
            GhosttyColor text = LibraryColor(newColors.Text);
            GhosttyColor background = LibraryColor(newColors.Background);
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.TextColor, &text);
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.BackgroundColor, &background);

            // Setting nothing brings back the standard list of 256 colors. Only the first
            // sixteen have names. The rest are the same in every terminal.
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Palette, null);
            GhosttyColor* palette = stackalloc GhosttyColor[PaletteSize];
            if (GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.Palette, palette) != GhosttyResult.Success)
            {
                return;
            }
            for (int i = 0; i < newColors.Named.Count; i++)
            {
                palette[i] = LibraryColor(newColors.Named[i]);
            }
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Palette, palette);
        });
        OnChange?.Invoke();
    }

    private static GhosttyColor LibraryColor(TerminalColor color)
    {
        return new GhosttyColor { Red = color.Red, Green = color.Green, Blue = color.Blue };
    }

    private static TerminalColor AppColor(GhosttyColor color) => new(color.Red, color.Green, color.Blue);

    // MARK: Reading the screen

    /// <summary>What to draw now. Only the rows that changed are read again.</summary>
    public TerminalScreen Screen()
    {
        return WithLibrary(() =>
        {
            if (pauseTime is not null && pauseTime.Elapsed < LongestPause)
            {
                return lastScreen;
            }
            if (GhosttyLibrary.RenderStateUpdate(renderState, terminal) != GhosttyResult.Success)
            {
                // Out of memory. Keep showing what was there.
                return lastScreen;
            }
            lastScreen = lastScreen with { Rows = ReadChangedRows(), Cursor = ReadCursor() };

            GhosttyScrollbar scrollbar;
            if (GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.Scrollbar, &scrollbar) == GhosttyResult.Success)
            {
                lastScreen = lastScreen with { TotalRowCount = (int)scrollbar.Total, RowsAbove = (int)scrollbar.Offset };
            }
            GhosttyLibrary.RenderStateClean(renderState);
            return lastScreen;
        });
    }

    private ValueList<TerminalRow> ReadChangedRows()
    {
        var screenColors = new GhosttyScreenColors { StructSize = (nuint)sizeof(GhosttyScreenColors) };
        GhosttyLibrary.RenderStateGet(renderState, GhosttyRenderStateData.Colors, &screenColors);
        TerminalColor text = AppColor(screenColors.Text);
        TerminalColor background = AppColor(screenColors.Background);

        TerminalRow[] rows = lastScreen.Rows.ToArray();
        if (rows.Length != geometry.Rows)
        {
            rows = new TerminalRow[geometry.Rows];
            Array.Fill(rows, new TerminalRow());
        }
        IntPtr reader = rowReader;
        GhosttyLibrary.RenderStateGet(renderState, GhosttyRenderStateData.RowReader, &reader);
        while (GhosttyLibrary.RowReaderNextChanged(rowReader, out ushort rowNumber))
        {
            if (rowNumber < rows.Length)
            {
                rows[rowNumber] = ReadRow(text, background);
            }
        }
        return rows.ToValueList();
    }

    private TerminalRow ReadRow(TerminalColor text, TerminalColor background)
    {
        TerminalColumnRange? selectedColumns = null;
        var selected = new GhosttyRowSelection { StructSize = (nuint)sizeof(GhosttyRowSelection) };
        if (GhosttyLibrary.RowGet(rowReader, GhosttyRowData.Selection, &selected) == GhosttyResult.Success)
        {
            selectedColumns = new TerminalColumnRange(selected.FirstColumn, selected.LastColumn);
        }

        IntPtr reader = cellReader;
        GhosttyLibrary.RowGet(rowReader, GhosttyRowData.Cells, &reader);
        List<TerminalCell> cells = [];
        int column = 0;
        while (GhosttyLibrary.CellReaderNext(cellReader))
        {
            if (ReadCell(column, text, background) is { } cell)
            {
                cells.Add(cell);
            }
            column += 1;
        }
        return new TerminalRow { Cells = cells.ToValueList(), SelectedColumns = selectedColumns };
    }

    /// <summary>Returns null when there is nothing to draw in this cell.</summary>
    private TerminalCell? ReadCell(int column, TerminalColor text, TerminalColor background)
    {
        ulong cell = 0;
        GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.Cell, &cell);
        var width = GhosttyCellWidth.Narrow;
        GhosttyLibrary.CellGet(cell, GhosttyCellData.Width, &width);
        if (width == GhosttyCellWidth.SecondHalf)
        {
            // It belongs to the wide character before it.
            return null;
        }

        TerminalTextStyle style = ReadStyle(text, background, out bool isHidden);
        string content = ReadText(cell);
        bool hasLine = style.IsUnderlined || style.IsStruckThrough;
        bool isBlank = content is "" or " ";
        if (isBlank && style.Background is null && !hasLine)
        {
            return null;
        }
        return new TerminalCell(
            column,
            ColumnCount: width == GhosttyCellWidth.Wide ? 2 : 1,
            Text: isHidden || isBlank ? "" : content,
            style);
    }

    private string ReadText(ulong cell)
    {
        uint character = 0;
        GhosttyLibrary.CellGet(cell, GhosttyCellData.Character, &character);
        if (character == 0 || !Rune.IsValid(character))
        {
            return "";
        }
        var kind = GhosttyCellContentKind.OneCharacter;
        GhosttyLibrary.CellGet(cell, GhosttyCellData.ContentKind, &kind);
        if (kind != GhosttyCellContentKind.SeveralCharacters)
        {
            // Most text is made of the common ones, so those are not made again for every cell.
            return character < CommonTexts.Length ? CommonTexts[character] : new Rune(character).ToString();
        }

        // A character built from several parts, such as a letter with an accent or a flag.
        uint count = 0;
        GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.CharacterCount, &count);
        uint[] parts = new uint[count];
        fixed (uint* memory = parts)
        {
            var buffer = new GhosttyCharacterBuffer { Start = memory, Size = count };
            GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.Characters, &buffer);
        }
        var text = new StringBuilder();
        foreach (uint part in parts)
        {
            if (Rune.IsValid(part))
            {
                text.Append(new Rune(part).ToString());
            }
        }
        return text.ToString();
    }

    /// <summary>The texts of the first 128 characters, which are the English letters, numbers and signs.</summary>
    private static readonly string[] CommonTexts = MakeCommonTexts();

    private static string[] MakeCommonTexts()
    {
        const int count = 128;
        string[] texts = new string[count];
        for (int i = 0; i < count; i++)
        {
            texts[i] = ((char)i).ToString();
        }
        return texts;
    }

    private TerminalTextStyle ReadStyle(TerminalColor text, TerminalColor background, out bool isHidden)
    {
        isHidden = false;
        var style = new TerminalTextStyle(text);
        GhosttyColor color;
        // This one also covers cells that a program filled with a color without any text.
        if (GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.BackgroundColor, &color) == GhosttyResult.Success)
        {
            style = style with { Background = AppColor(color) };
        }

        bool hasStyle = false;
        GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.HasStyle, &hasStyle);
        if (!hasStyle)
        {
            return style;
        }
        if (GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.TextColor, &color) == GhosttyResult.Success)
        {
            style = style with { Color = AppColor(color) };
        }

        var details = new GhosttyStyle();
        GhosttyLibrary.CellReaderGet(cellReader, GhosttyCellReaderData.Style, &details);
        GhosttyStyleFlags flags = details.Flags;
        style = style with
        {
            IsBold = flags.HasFlag(GhosttyStyleFlags.Bold),
            IsItalic = flags.HasFlag(GhosttyStyleFlags.Italic),
            IsFaint = flags.HasFlag(GhosttyStyleFlags.Faint),
            IsStruckThrough = flags.HasFlag(GhosttyStyleFlags.StruckThrough),
            // The library knows several kinds of underlines. All are drawn as a plain line.
            IsUnderlined = (flags & GhosttyStyleFlags.AnyUnderline) != 0
        };
        if (flags.HasFlag(GhosttyStyleFlags.Inverse))
        {
            style = style with { Color = style.Background ?? background, Background = style.Color };
        }
        isHidden = flags.HasFlag(GhosttyStyleFlags.Hidden);
        return style;
    }

    private TerminalCursor? ReadCursor()
    {
        var cursor = new GhosttyCursor { StructSize = (nuint)sizeof(GhosttyCursor) };
        GhosttyLibrary.RenderStateGet(renderState, GhosttyRenderStateData.Cursor, &cursor);
        if (!cursor.IsVisible || !cursor.IsInViewport)
        {
            return null;
        }
        TerminalCursorShape shape = cursor.Style switch
        {
            GhosttyCursorStyle.Bar => TerminalCursorShape.Bar,
            GhosttyCursorStyle.Underline => TerminalCursorShape.Underline,
            _ => TerminalCursorShape.Block
        };
        return new TerminalCursor(cursor.Column, cursor.Row, shape);
    }

    // MARK: Scrolling

    /// <summary>Moves toward older lines when the number is below zero.</summary>
    public void Scroll(int rowCount)
    {
        var target = new GhosttyScrollTarget { Kind = GhosttyScrollTargetKind.Rows, RowCount = rowCount };
        WithLibrary(() => { GhosttyLibrary.TerminalScroll(terminal, target); });
        OnChange?.Invoke();
    }

    public void ScrollToBottom()
    {
        var target = new GhosttyScrollTarget { Kind = GhosttyScrollTargetKind.Bottom };
        WithLibrary(() => { GhosttyLibrary.TerminalScroll(terminal, target); });
        OnChange?.Invoke();
    }

    /// <summary>
    /// Removes everything except the line with the cursor. A program that uses the whole
    /// screen draws it itself, so its screen is left alone.
    ///
    /// Not for a real shell on Windows. The console there keeps its own copy of the screen,
    /// and would go on drawing at the old place. Use <see cref="ShellConnection.ClearScreen"/>
    /// and <see cref="ClearScrolledLines"/> for that.
    /// </summary>
    public void Clear()
    {
        if (IsFullScreenProgram)
        {
            return;
        }
        // Erase the lines that scrolled away. Then remove the lines above the cursor, which
        // moves the cursor's own line to the top.
        int cursorRow = WithLibrary(() =>
        {
            ushort row = 0;
            GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.CursorRow, &row);
            return (int)row;
        });
        string codes = "\u001b[3J";
        if (cursorRow > 0)
        {
            codes += $"\u001b7\u001b[H\u001b[{cursorRow}M\u001b8\u001b[{cursorRow}A";
        }
        Receive(Encoding.UTF8.GetBytes(codes));
        ScrollToBottom();
    }

    /// <summary>Removes the lines that scrolled away, and leaves the screen as it is.</summary>
    public void ClearScrolledLines()
    {
        if (IsFullScreenProgram)
        {
            return;
        }
        Receive("\u001b[3J"u8.ToArray());
        ScrollToBottom();
    }

    // MARK: Modes that programs turn on

    /// <summary>Whether a program such as an editor has taken over the whole screen.</summary>
    public bool IsFullScreenProgram => WithLibrary(() =>
    {
        var kind = GhosttyScreenKind.Primary;
        GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.ActiveScreen, &kind);
        return kind == GhosttyScreenKind.Alternate;
    });

    /// <summary>Whether the program wants to hear about clicks itself.</summary>
    public bool IsTrackingMouse => WithLibrary(() =>
    {
        bool isTracking = false;
        GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.IsTrackingMouse, &isTracking);
        return isTracking;
    });

    /// <summary>Whether the scroll wheel should press the arrow keys, for programs such as less.</summary>
    public bool UsesWheelAsArrows
    {
        get
        {
            const ushort alternateScroll = 1007;
            return IsFullScreenProgram && WithLibrary(() => IsOn(alternateScroll));
        }
    }

    /// <summary>Only call this while the lock is held.</summary>
    private bool IsOn(ushort modeNumber)
    {
        var mode = new GhosttyMode { Number = modeNumber };
        GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.Mode, &mode);
        return mode.IsOn;
    }

    // MARK: Keyboard and mouse

    /// <summary>The bytes that this key press sends to the program. Empty when it sends nothing.</summary>
    public byte[] Bytes(TerminalKeyPress press)
    {
        return WithLibrary(() =>
        {
            bool sendsWindowsKeys = SetUpKeyEncoder();
            var action = press.IsRepeat ? GhosttyKeyAction.Repeat : GhosttyKeyAction.Press;
            if (press.IsRelease)
            {
                action = GhosttyKeyAction.Release;
            }
            GhosttyLibrary.KeyEventSetAction(keyEvent, action);
            GhosttyLibrary.KeyEventSetKey(keyEvent, TerminalKeys.KeyFor(press));
            SetWindowsKey(press);
            SetModifiers(press, sendsWindowsKeys);

            uint plainCharacter = 0;
            if (press.PlainText != "")
            {
                plainCharacter = (uint)press.PlainText.EnumerateRunes().First().Value;
            }
            GhosttyLibrary.KeyEventSetPlainCharacter(keyEvent, plainCharacter);

            // The library does not copy the text, so it has to stay in place until the end.
            byte[] text = Encoding.UTF8.GetBytes(press.Text);
            byte* buffer = stackalloc byte[EncodedInputSize];
            fixed (byte* letters = text)
            {
                GhosttyLibrary.KeyEventSetText(keyEvent, new GhosttyText { Start = letters, Length = (nuint)text.Length });
                GhosttyResult result = GhosttyLibrary.KeyEncoderEncode(
                    keyEncoder, keyEvent, buffer, EncodedInputSize, out nuint count);
                GhosttyLibrary.KeyEventSetText(keyEvent, new GhosttyText());
                return result == GhosttyResult.Success ? new ReadOnlySpan<byte>(buffer, (int)count).ToArray() : [];
            }
        });
    }

    /// <summary>Returns whether the program gets the keys in the form that Windows itself uses.</summary>
    private bool SetUpKeyEncoder()
    {
        GhosttyLibrary.KeyEncoderSetFromTerminal(keyEncoder, terminal);
        // Only the Mac version of the library looks at this. There, Alt would otherwise type special letters.
        var altMode = GhosttyAltMode.AlwaysAlt;
        GhosttyLibrary.KeyEncoderSet(keyEncoder, GhosttyKeyEncoderOption.AltMode, &altMode);

        // The console of Windows turns this mode on. Keys then reach the program with all their
        // details, so that PowerShell can tell Shift+Enter from Enter.
        const ushort windowsKeys = 9001;
        bool sendsWindowsKeys = IsOn(windowsKeys);
        GhosttyLibrary.KeyEncoderSet(keyEncoder, GhosttyKeyEncoderOption.WindowsKeys, &sendsWindowsKeys);
        return sendsWindowsKeys;
    }

    private void SetWindowsKey(TerminalKeyPress press)
    {
        var windowsKey = new GhosttyWindowsKey
        {
            KeyCode = (ushort)TerminalKeys.WithoutSide(press.KeyCode),
            ScanCode = (ushort)press.ScanCode,
            IsExtended = press.IsExtended ? (byte)1 : (byte)0
        };
        GhosttyLibrary.KeyEventSetWindowsKey(keyEvent, windowsKey);
    }

    private void SetModifiers(TerminalKeyPress press, bool sendsWindowsKeys)
    {
        GhosttyModifiers modifiers = LibraryModifiers(press.Modifiers);
        var usedModifiers = GhosttyModifiers.None;
        // Shift has already done its work when it changed what was typed.
        if (press.Text != "" && press.Text != press.PlainText)
        {
            usedModifiers = modifiers & GhosttyModifiers.Shift;
        }
        // AltGr has too. Only the form that Windows uses still mentions it, as Control and the right Alt key.
        if (press.Modifiers.HasFlag(TerminalModifiers.AltGr) && sendsWindowsKeys)
        {
            GhosttyModifiers altGr = GhosttyModifiers.Control | GhosttyModifiers.Alt;
            modifiers |= altGr | GhosttyModifiers.AltIsRight;
            usedModifiers |= altGr;
        }
        GhosttyLibrary.KeyEventSetModifiers(keyEvent, modifiers);
        GhosttyLibrary.KeyEventSetUsedModifiers(keyEvent, usedModifiers);
    }

    /// <summary>The bytes that tell the program about the mouse. Empty when it does not want to know.</summary>
    public byte[] Bytes(TerminalMouseEvent mouse, bool isAnyButtonDown)
    {
        return WithLibrary(() =>
        {
            GhosttyLibrary.MouseEncoderSetFromTerminal(mouseEncoder, terminal);
            bool isButtonDown = isAnyButtonDown;
            GhosttyLibrary.MouseEncoderSet(mouseEncoder, GhosttyMouseEncoderOption.IsAnyButtonDown, &isButtonDown);

            GhosttyLibrary.MouseEventSetAction(mouseEvent, LibraryAction(mouse.Action));
            if (mouse.Button is { } button)
            {
                GhosttyLibrary.MouseEventSetButton(mouseEvent, LibraryButton(button));
            }
            else
            {
                GhosttyLibrary.MouseEventClearButton(mouseEvent);
            }
            GhosttyLibrary.MouseEventSetModifiers(mouseEvent, LibraryModifiers(mouse.Modifiers));
            var position = new GhosttyMousePosition { X = (float)mouse.Point.X, Y = (float)mouse.Point.Y };
            GhosttyLibrary.MouseEventSetPosition(mouseEvent, position);

            byte* buffer = stackalloc byte[EncodedInputSize];
            GhosttyResult result = GhosttyLibrary.MouseEncoderEncode(
                mouseEncoder, mouseEvent, buffer, EncodedInputSize, out nuint count);
            return result == GhosttyResult.Success ? new ReadOnlySpan<byte>(buffer, (int)count).ToArray() : [];
        });
    }

    private static GhosttyMouseAction LibraryAction(TerminalMouseEventAction action)
    {
        return action switch
        {
            TerminalMouseEventAction.Press => GhosttyMouseAction.Press,
            TerminalMouseEventAction.Release => GhosttyMouseAction.Release,
            _ => GhosttyMouseAction.Move
        };
    }

    private static GhosttyMouseButton LibraryButton(TerminalMouseEventButton button)
    {
        return button switch
        {
            TerminalMouseEventButton.Left => GhosttyMouseButton.Left,
            TerminalMouseEventButton.Right => GhosttyMouseButton.Right,
            TerminalMouseEventButton.Middle => GhosttyMouseButton.Middle,
            // Terminals treat the two directions of the wheel as buttons four and five.
            TerminalMouseEventButton.WheelUp => GhosttyMouseButton.Four,
            _ => GhosttyMouseButton.Five
        };
    }

    /// <summary>Some editors save files or dim themselves when the terminal loses the keyboard.</summary>
    public byte[] BytesForFocus(bool isFocused)
    {
        const ushort focusReports = 1004;
        if (!WithLibrary(() => IsOn(focusReports)))
        {
            return [];
        }
        return Encoding.UTF8.GetBytes(isFocused ? "\u001b[I" : "\u001b[O");
    }

    private static GhosttyModifiers LibraryModifiers(TerminalModifiers modifiers)
    {
        var result = GhosttyModifiers.None;
        if (modifiers.HasFlag(TerminalModifiers.Shift))
        {
            result |= GhosttyModifiers.Shift;
        }
        if (modifiers.HasFlag(TerminalModifiers.Control))
        {
            result |= GhosttyModifiers.Control;
        }
        if (modifiers.HasFlag(TerminalModifiers.Alt))
        {
            result |= GhosttyModifiers.Alt;
        }
        if (modifiers.HasFlag(TerminalModifiers.Windows))
        {
            result |= GhosttyModifiers.Super;
        }
        return result;
    }

    // MARK: Pasting

    public TerminalEnginePasteResult Paste(string text, bool isAllowedToRunCommands)
    {
        // Text from Windows ends its lines with two characters. A terminal would see two line ends.
        string pastedText = text.Replace("\r\n", "\n");
        byte[] bytes = Encoding.UTF8.GetBytes(pastedText);
        return WithLibrary(() =>
        {
            fixed (byte* source = bytes)
            {
                bool isSafe = GhosttyLibrary.PasteIsSafe(source, (nuint)bytes.Length);
                const ushort bracketedPaste = 2004;
                // With this mode on, the program knows the text is pasted and does not run it.
                bool marksPastedText = IsOn(bracketedPaste);
                const string endOfPaste = "\u001b[201~";
                bool canEscape = pastedText.Contains(endOfPaste, StringComparison.Ordinal);
                bool runsCommands = !isSafe && (!marksPastedText || canEscape);
                if (runsCommands && !isAllowedToRunCommands)
                {
                    return TerminalEnginePasteResult.NeedsPermission;
                }

                const int roomForMarkers = 64;
                byte[] output = new byte[bytes.Length + roomForMarkers];
                fixed (byte* target = output)
                {
                    GhosttyResult result = GhosttyLibrary.PasteEncode(
                        source, (nuint)bytes.Length, marksPastedText, target, (nuint)output.Length, out nuint count);
                    if (result != GhosttyResult.Success)
                    {
                        return TerminalEnginePasteResult.Failed;
                    }
                    waitingReply.AddRange(output.AsSpan(0, (int)count));
                    return TerminalEnginePasteResult.Pasted;
                }
            }
        });
    }

    // MARK: Selecting text

    /// <summary>Starts selecting. A second quick click selects a word, and a third a whole line.</summary>
    public void StartSelection(TerminalPoint point, double repeatIntervalSeconds)
    {
        WithGestureEvent(GhosttyGestureEventType.Press, gestureEvent =>
        {
            ClearSelectionNow();
            if (!SetPlace(point, gestureEvent))
            {
                return;
            }
            const double nanosecondsPerSecond = 1_000_000_000;
            ulong time = (ulong)(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * nanosecondsPerSecond);
            GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Time, &time);
            ulong interval = (ulong)(repeatIntervalSeconds * nanosecondsPerSecond);
            GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.RepeatInterval, &interval);
            double distance = geometry.CellWidth;
            GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.RepeatDistance, &distance);
            Apply(gestureEvent);
        });
        OnChange?.Invoke();
    }

    /// <summary>
    /// Returns true when the mouse is past the top or bottom, so the text should scroll
    /// for as long as it stays there. See <see cref="ScrollSelection"/>.
    /// </summary>
    public bool MoveSelection(TerminalPoint point, bool isBlock)
    {
        bool shouldScroll = false;
        WithGestureEvent(GhosttyGestureEventType.Drag, gestureEvent =>
        {
            if (!SetPlace(point, gestureEvent))
            {
                return;
            }
            SetDragDetails(isBlock, gestureEvent);
            Apply(gestureEvent);

            var direction = GhosttyScrollDirection.None;
            GhosttyLibrary.GestureGet(selection, terminal, GhosttyGestureData.ScrollDirection, &direction);
            shouldScroll = direction != GhosttyScrollDirection.None;
        });
        OnChange?.Invoke();
        return shouldScroll;
    }

    /// <summary>Scrolls one row and selects it too.</summary>
    public void ScrollSelection(TerminalPoint point, bool isBlock)
    {
        WithGestureEvent(GhosttyGestureEventType.ScrollTick, gestureEvent =>
        {
            GhosttyCellPosition cell = CellPosition(point);
            GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Viewport, &cell);
            var position = new GhosttySurfacePosition { X = point.X, Y = point.Y };
            GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Position, &position);
            SetDragDetails(isBlock, gestureEvent);
            Apply(gestureEvent);
        });
        OnChange?.Invoke();
    }

    public void EndSelection()
    {
        WithGestureEvent(GhosttyGestureEventType.Release, gestureEvent =>
        {
            GhosttyLibrary.GestureHandle(selection, terminal, gestureEvent, null);
        });
    }

    public void SelectAll()
    {
        WithLibrary(() =>
        {
            GhosttySelection everything;
            if (GhosttyLibrary.TerminalSelectAll(terminal, &everything) == GhosttyResult.Success)
            {
                GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Selection, &everything);
            }
        });
        OnChange?.Invoke();
    }

    public void ClearSelection()
    {
        WithLibrary(ClearSelectionNow);
        OnChange?.Invoke();
    }

    /// <summary>
    /// Null when no text is selected. A long line that the terminal had to break
    /// comes back as one line.
    /// </summary>
    public string? SelectedText()
    {
        return WithLibrary(() =>
        {
            GhosttySelection selected;
            if (GhosttyLibrary.TerminalGet(terminal, GhosttyTerminalData.Selection, &selected) != GhosttyResult.Success)
            {
                return null;
            }
            GhosttyLibrary.FormatterNew(IntPtr.Zero, out IntPtr formatter, terminal);
            if (formatter == IntPtr.Zero)
            {
                return null;
            }
            bool joinsLines = true;
            GhosttyLibrary.FormatterSet(formatter, GhosttyFormatterOption.JoinsLines, &joinsLines);
            GhosttyLibrary.FormatterSet(formatter, GhosttyFormatterOption.Selection, &selected);
            GhosttyResult result = GhosttyLibrary.FormatterFormat(formatter, IntPtr.Zero, out byte* text, out nuint count);
            GhosttyLibrary.FormatterFree(formatter);
            if (result != GhosttyResult.Success || text is null)
            {
                return null;
            }
            string? selectedText = count == 0 ? null : Encoding.UTF8.GetString(text, (int)count);
            GhosttyLibrary.Free(IntPtr.Zero, text, count);
            return selectedText;
        });
    }

    private void WithGestureEvent(GhosttyGestureEventType type, Action<IntPtr> work)
    {
        WithLibrary(() =>
        {
            GhosttyLibrary.GestureEventNew(IntPtr.Zero, out IntPtr gestureEvent, type);
            if (gestureEvent == IntPtr.Zero)
            {
                // Out of memory. The selection stays as it was.
                return;
            }
            work(gestureEvent);
            GhosttyLibrary.GestureEventFree(gestureEvent);
        });
    }

    private void ClearSelectionNow()
    {
        GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Selection, null);
    }

    private void Apply(IntPtr gestureEvent)
    {
        GhosttySelection selected;
        if (GhosttyLibrary.GestureHandle(selection, terminal, gestureEvent, &selected) == GhosttyResult.Success)
        {
            GhosttyLibrary.TerminalSet(terminal, GhosttyTerminalOption.Selection, &selected);
        }
    }

    /// <summary>Returns false when there is no text cell at this point.</summary>
    private bool SetPlace(TerminalPoint point, IntPtr gestureEvent)
    {
        var cell = new GhosttyPoint { Kind = GhosttyPointKind.Viewport, Position = CellPosition(point) };
        GhosttyGridReference reference;
        if (GhosttyLibrary.TerminalGridReference(terminal, cell, &reference) != GhosttyResult.Success)
        {
            return false;
        }
        GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Reference, &reference);
        var position = new GhosttySurfacePosition { X = point.X, Y = point.Y };
        GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Position, &position);
        return true;
    }

    private void SetDragDetails(bool isBlock, IntPtr gestureEvent)
    {
        var size = new GhosttyGestureGeometry
        {
            Columns = (uint)geometry.Columns,
            CellWidth = (uint)geometry.CellWidth,
            ScreenHeight = (uint)(geometry.Rows * geometry.CellHeight)
        };
        GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.Geometry, &size);
        bool isRectangle = isBlock;
        GhosttyLibrary.GestureEventSet(gestureEvent, GhosttyGestureEventOption.IsRectangle, &isRectangle);
    }

    /// <summary>The nearest cell, also when the mouse is outside the terminal.</summary>
    private GhosttyCellPosition CellPosition(TerminalPoint point)
    {
        double column = Math.Clamp(point.X / geometry.CellWidth, 0, geometry.Columns - 1);
        double row = Math.Clamp(point.Y / geometry.CellHeight, 0, geometry.Rows - 1);
        return new GhosttyCellPosition { Column = (ushort)column, Row = (uint)row };
    }
}

using System.Windows.Documents;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>
/// A text editor with a bar to find text. The editor for code and the one for plain text are both made of this.
///
/// AvalonEdit does the difficult work, such as drawing only the lines on screen. This gives it the
/// fonts and colors of the app, and lets keys do what they do in the rest of the app.
/// </summary>
public abstract class EditorBox : View
{
    private readonly TextLock textLock = new();
    private readonly FindBar findBar;
    private readonly bool usesCodeColors;

    /// <summary>Letters that are typed after each other are undone together. This says which ones those are.</summary>
    private object? typingGroup;
    /// <summary>Where the last typed letter ended.</summary>
    private int typingEnd;
    private bool endsWithSpace;

    /// <param name="name">What a screen reader calls the text.</param>
    /// <param name="wrapsLines">Lets long lines continue on the next line, instead of scrolling to the side.</param>
    /// <param name="usesCodeColors">Draws the selection so faintly that code keeps its colors.</param>
    protected EditorBox(string name, Thickness spaceAround, bool wrapsLines, bool usesCodeColors)
    {
        this.usesCodeColors = usesCodeColors;
        TextArea = new TextArea
        {
            ReadOnlySectionProvider = textLock, IndentationStrategy = null, FocusVisualStyle = null
        };
        TextArea.Options.EnableHyperlinks = false;
        TextArea.Options.EnableEmailHyperlinks = false;
        TextArea.Options.EnableRectangularSelection = false;
        TextArea.Options.CutCopyWholeLine = false;
        TextArea.Options.InheritWordWrapIndentation = false;
        TextArea.Named(name);
        TextView.LineTransformers.Add(new ExactCharacters());
        ScrollArea = new TextScrollArea(TextArea, spaceAround);
        findBar = new FindBar(this);
        UseColors();
        ReplaceDocument("");

        var scroller = new ScrollViewer
        {
            Content = ScrollArea, CanContentScroll = true, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = wrapsLines ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto
        };
        WheelScrolling.Improve(scroller);
        Child = Ui.Column(0, findBar, scroller.Grows());

        TextArea.TextEntering += (_, input) => EnterText(input);
        CommandManager.AddPreviewExecutedHandler(TextArea, (_, command) => ReplaceCommand(command));
        DataObject.AddPastingHandler(TextArea, (_, drop) => ReceiveDroppedText(drop));
        PreviewKeyDown += (_, key) => findBar.HandleKey(key);
        Loaded += (_, _) =>
        {
            // WPF can report the same arrival twice.
            Theme.Changed -= UseColors;
            Theme.Changed += UseColors;
            // They may have changed while this was not on screen.
            UseColors();
        };
        Unloaded += (_, _) => Theme.Changed -= UseColors;
    }

    internal TextArea TextArea { get; }
    internal TextView TextView => TextArea.TextView;
    internal TextDocument Document => TextArea.Document;
    internal TextScrollArea ScrollArea { get; }

    /// <summary>All text on screen, also what was typed a moment ago.</summary>
    internal string WholeText => Document.Text;

    internal int CursorPlace => TextArea.Caret.Offset;

    internal TextSpan SelectedSpan
    {
        get
        {
            Selection selection = TextArea.Selection;
            return selection.IsEmpty
                ? new TextSpan(CursorPlace, 0)
                : new TextSpan(selection.SurroundingSegment.Offset, selection.SurroundingSegment.Length);
        }
    }

    internal bool IsEditable
    {
        get => !textLock.IsLocked;
        set
        {
            textLock.IsLocked = !value;
            UseCaretColor();
        }
    }

    // MARK: Looks

    /// <param name="lineHeight">Null for the usual height of the font.</param>
    protected void UseTextSize(double textSize, double? lineHeight)
    {
        TextArea.FontSize = textSize;
        TextArea.FontFamily = lineHeight is { } height ? MakeFont(textSize, height) : Theme.CodeFont;
    }

    /// <summary>
    /// The height of the lines can't be set, only the font. So this makes a font with
    /// the same characters, but with more space above and below them.
    /// </summary>
    private static FontFamily MakeFont(double textSize, double lineHeight)
    {
        double usualHeight = Theme.CodeFont.LineSpacing * textSize;
        double spaceAbove = (lineHeight - usualHeight) / 2;
        double baseline = spaceAbove + Theme.CodeFont.Baseline * textSize;
        var font = new FontFamily { LineSpacing = lineHeight / textSize, Baseline = baseline / textSize };
        font.FamilyMaps.Add(new FontFamilyMap { Target = Theme.CodeFont.Source });
        return font;
    }

    private void UseColors()
    {
        // The same as in the text fields of the app.
        const double usualStrength = 0.35;
        const double strengthInCode = 0.1;
        TextArea.Foreground = Theme.Brush(Theme.Ink);
        TextArea.SelectionBrush = Theme.Brush(
            usesCodeColors ? Theme.Tint.WithOpacity(strengthInCode) : Theme.Good.WithOpacity(usualStrength));
        // Without a color here, selected text keeps its own colors.
        TextArea.SelectionForeground = null;
        TextArea.SelectionBorder = null;
        TextArea.SelectionCornerRadius = 0;
        UseCaretColor();
        TextView.Redraw();
    }

    private void UseCaretColor()
    {
        TextArea.Caret.CaretBrush = IsEditable ? Theme.Brush(Theme.Ink) : Brushes.Transparent;
    }

    // MARK: Text

    /// <summary>Shows another text. The steps to undo belong to the old one, so they are gone.</summary>
    protected void ReplaceDocument(string text)
    {
        var document = new TextDocument(text);
        document.Changed += (_, change) => TextPartChanged(change);
        document.TextChanged += (_, _) =>
        {
            TextChanged();
            findBar.TextChanged();
        };
        TextArea.Document = document;
        typingGroup = null;
        findBar.TextChanged();
    }

    /// <summary>Called after each change by the user, also after an undo.</summary>
    protected abstract void TextChanged();

    /// <summary>
    /// Called for each part that changes. One change by the user, such as an undo, can be several of these.
    /// </summary>
    protected virtual void TextPartChanged(DocumentChangeEventArgs change)
    {
    }

    /// <summary>Called right before typed letters go into the text.</summary>
    protected virtual void WillType(string text)
    {
    }

    /// <summary>Called when the user typed something, but not after Return.</summary>
    protected virtual void Typed(string text)
    {
    }

    /// <summary>What Return puts into the text.</summary>
    protected virtual string TextOfReturn => LineBreak;

    /// <summary>Called for keys such as Tab. True means that they have been handled.</summary>
    protected virtual bool HandlesCommand(ICommand command) => false;

    /// <summary>The characters between two lines, the way this text already does it.</summary>
    private string LineBreak
    {
        get
        {
            DocumentLine firstLine = Document.GetLineByNumber(1);
            int length = firstLine.DelimiterLength;
            return length == 0 ? "\n" : Document.GetText(firstLine.EndOffset, length);
        }
    }

    /// <summary>
    /// Changes the text like typing does, so that the user can undo it. The cursor goes behind the new text.
    /// </summary>
    internal void Replace(TextSpan span, string newText)
    {
        TextArea.ClearSelection();
        Document.Replace(span.Start, span.Length, newText);
        TextArea.Caret.Offset = span.Start + newText.Length;
    }

    internal void Select(TextSpan span)
    {
        TextArea.Caret.Offset = span.End;
        if (span.Length == 0)
        {
            TextArea.ClearSelection();
        }
        else
        {
            TextArea.Selection = Selection.Create(TextArea, span.Start, span.End);
        }
    }

    /// <summary>Scrolls only when the cursor is not on screen yet.</summary>
    internal void ShowCursorInMiddle()
    {
        double top = ScrollArea.HeightOfLine(TextArea.Caret.Line);
        double lineHeight = TextView.DefaultLineHeight;
        double visibleHeight = ScrollArea.VisibleHeight;
        bool isVisible = top >= ScrollArea.VerticalOffset
            && top + lineHeight <= ScrollArea.VerticalOffset + visibleHeight;
        if (!isVisible)
        {
            ScrollArea.ScrollTo(top - (visibleHeight - lineHeight) / 2);
        }
        // Also scrolls to the side, for a long line.
        TextArea.Caret.BringCaretToView();
    }

    // MARK: Typing

    private void EnterText(TextCompositionEventArgs input)
    {
        // This does all of the work itself, because the editor would undo typed text letter by letter,
        // and would use the line breaks of Windows in every new file.
        input.Handled = true;
        if (!IsEditable)
        {
            return;
        }
        if (input.Text is "\n" or "\r" or "\r\n")
        {
            Replace(SelectedSpan, TextOfReturn);
            TextArea.Caret.BringCaretToView();
            return;
        }
        WillType(input.Text);
        InsertTyped(input.Text);
        TextArea.Caret.BringCaretToView();
        Typed(input.Text);
    }

    private void InsertTyped(string text)
    {
        UndoStack undoStack = Document.UndoStack;
        bool isSpace = string.IsNullOrWhiteSpace(text);
        bool isNextLetter = typingGroup is not null && undoStack.LastGroupDescriptor == typingGroup
            && TextArea.Selection.IsEmpty && CursorPlace == typingEnd;
        // Each word is one step, together with the space behind it.
        bool startsWord = endsWithSpace && !isSpace;
        if (isNextLetter && !startsWord)
        {
            undoStack.StartContinuedUndoGroup(typingGroup);
        }
        else
        {
            typingGroup = new object();
            undoStack.StartUndoGroup(typingGroup);
        }
        try
        {
            Replace(SelectedSpan, text);
        }
        finally
        {
            undoStack.EndUndoGroup();
        }
        typingEnd = CursorPlace;
        endsWithSpace = isSpace;
    }

    private void ReplaceCommand(ExecutedRoutedEventArgs command)
    {
        bool isPaste = command.Command == ApplicationCommands.Paste;
        bool isUndo = command.Command == ApplicationCommands.Undo || command.Command == ApplicationCommands.Redo;
        if (isPaste)
        {
            Paste();
            command.Handled = true;
        }
        else if (isUndo && !IsEditable)
        {
            command.Handled = true;
        }
        else if (HandlesCommand(command.Command))
        {
            command.Handled = true;
        }
    }

    private void Paste()
    {
        string text = "";
        try
        {
            text = Clipboard.GetText();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another app is using the clipboard at this moment.
        }
        if (!IsEditable || text.Length == 0)
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        Replace(SelectedSpan, WithOwnLineBreaks(text));
        TextArea.Caret.BringCaretToView();
        Pasted();
    }

    protected virtual void Pasted()
    {
    }

    /// <summary>Text from another app can end its lines in another way than this text.</summary>
    private string WithOwnLineBreaks(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", LineBreak);
    }

    /// <summary>
    /// The editor gives dropped text the line breaks of the text it lands in. A text of one line has none yet,
    /// and then the editor would use those of Windows.
    /// </summary>
    private void ReceiveDroppedText(DataObjectPastingEventArgs drop)
    {
        if (!drop.IsDragDrop || Document.LineCount > 1 || !IsEditable)
        {
            return;
        }
        if (drop.DataObject.GetData(DataFormats.UnicodeText) is string text && text.AsSpan().ContainsAny('\r', '\n'))
        {
            drop.CancelCommand();
            Replace(new TextSpan(CursorPlace, 0), WithOwnLineBreaks(text));
        }
    }

    /// <summary>Says whether the user can change the text.</summary>
    private sealed class TextLock : IReadOnlySectionProvider
    {
        public bool IsLocked { get; set; }

        public bool CanInsert(int offset) => !IsLocked;
        public IEnumerable<ISegment> GetDeletableSegments(ISegment segment) => IsLocked ? [] : [segment];
    }

    /// <summary>
    /// Code fonts can join characters, so ":=" looks like one symbol.
    /// This turns that off, because a reviewer must see the exact characters.
    /// </summary>
    private sealed class ExactCharacters : DocumentColorizingTransformer
    {
        private static readonly SeparateCharacters Characters = new();

        protected override void ColorizeLine(DocumentLine line)
        {
            ChangeLinePart(
                line.Offset, line.EndOffset, part => part.TextRunProperties.SetTypographyProperties(Characters));
        }

        private sealed class SeparateCharacters : DefaultTextRunTypographyProperties
        {
            public override bool ContextualAlternates => false;
            public override bool ContextualLigatures => false;
            public override bool StandardLigatures => false;
        }
    }
}

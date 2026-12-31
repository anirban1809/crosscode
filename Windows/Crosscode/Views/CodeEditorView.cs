using System.Globalization;
using System.Windows.Documents;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>
/// The part of the code view that handles typing, and that asks for help while the user types or points.
/// </summary>
internal sealed class CodeEditorView : LinesTextView
{
    private static readonly TimeSpan ExplanationDelay = TimeSpan.FromMilliseconds(450);
    private static readonly string[] ClosingBrackets = ["}", ")", "]"];

    private readonly CodeBrowser code;
    /// <summary>True while the editor itself changes the text, such as when it moves lines to the right.</summary>
    private bool isReplacing;
    /// <summary>Goes up with every change of the text.</summary>
    private int changeCount;
    /// <summary>The number of changes when the cursor last moved.</summary>
    private int changeCountOfLastMove;
    /// <summary>Null when the pointer has not rested anywhere yet.</summary>
    private CancellationTokenSource? waitingToExplain;
    /// <summary>The character that the pointer is on. Null next to the text.</summary>
    private int? pointedPlace;
    /// <summary>True from when the mouse button goes down in the text until it goes up again.</summary>
    private bool isPressingText;

    public CodeEditorView(CodeBrowser code)
    {
        this.code = code;
        TextArea.PreviewKeyDown += (_, key) => HandleKey(key);
        TextArea.PreviewMouseLeftButtonDown += (_, press) => PressText(press);
        TextArea.PreviewMouseLeftButtonUp += (_, _) => ReleaseText();
        TextArea.MouseMove += (_, mouse) => PointerMoved(mouse);
        TextArea.MouseLeave += (_, mouse) => PointerLeft(mouse);
        TextArea.LostKeyboardFocus += (_, _) => Help.ClosePopups();
        TextArea.Caret.PositionChanged += (_, _) => CursorMoved();
        // The editor has carried out the command by now, and says that nobody else has to. This still wants to know.
        var commandDone = new ExecutedRoutedEventHandler((_, command) => CommandDone(command.Command));
        TextArea.AddHandler(CommandManager.ExecutedEvent, commandDone, handledEventsToo: true);
        ScrollArea.Scrolled += Scrolled;
        Unloaded += (_, _) => waitingToExplain?.Cancel();
    }

    /// <summary>
    /// True while the view shows another text. Such changes are not the user's, so they are not reported.
    /// </summary>
    internal bool IsUpdating { get; set; }

    private CodeHelp Help => code.Help;

    /// <summary>Where the selection starts, or where the cursor is without a selection.</summary>
    private int Place => SelectedSpan.Start;

    // MARK: Reporting

    protected override void TextPartChanged(DocumentChangeEventArgs change)
    {
        changeCount += 1;
        base.TextPartChanged(change);
    }

    protected override void TextChanged()
    {
        if (!IsUpdating)
        {
            code.Edit(WholeText);
        }
        base.TextChanged();
    }

    protected override void SelectionChanged(bool isByUser)
    {
        TextLocation location = Document.GetLocation(Place);
        code.Cursor = new TextPosition(location.Line - 1, location.Column - 1);
        if (isByUser && !IsUpdating)
        {
            code.Select(SelectedLines);
        }
    }

    private void Scrolled()
    {
        if (IsUpdating)
        {
            return;
        }
        Help.ClosePopups();
        code.ScrollHeights[FilePath] = ScrollArea.VerticalOffset;
    }

    /// <summary>The cursor may have moved to another word. While typing, the help stays open.</summary>
    private void CursorMoved()
    {
        if (changeCount == changeCountOfLastMove && !IsUpdating && !isReplacing)
        {
            Help.ClosePopups();
        }
        changeCountOfLastMove = changeCount;
    }

    // MARK: Typing

    protected override void WillType(string text)
    {
        if (ClosingBrackets.Contains(text))
        {
            MoveLineToTheLeftBeforeBracket();
        }
    }

    protected override void Typed(string text) => Suggest(text);

    protected override void Pasted() => Help.ClosePopups();

    /// <summary>Starts the next line below the start of this one.</summary>
    protected override string TextOfReturn
    {
        get
        {
            Help.ClosePopups();
            return "\n" + Indentation.AfterReturn(TextBeforeCursor, IndentationUnit);
        }
    }

    protected override bool HandlesCommand(ICommand command)
    {
        bool isTab = command == EditingCommands.TabForward;
        bool isBackTab = command == EditingCommands.TabBackward;
        if (IsEditable && isTab)
        {
            MoveRight();
        }
        if (IsEditable && isBackTab)
        {
            string unit = IndentationUnit;
            ChangeSelectedLines(line => Indentation.RemovingOneLevel(line, unit));
        }
        return isTab || isBackTab;
    }

    private void CommandDone(ICommand command)
    {
        if (command == EditingCommands.Backspace && Help.Suggestions is not null)
        {
            Suggest(null);
        }
        if (command == ApplicationCommands.Undo || command == ApplicationCommands.Redo)
        {
            Help.ClosePopups();
        }
    }

    private void MoveRight()
    {
        string unit = IndentationUnit;
        TextSpan selection = SelectedSpan;
        bool hasSeveralLines = Document.GetText(selection.Start, selection.Length).Contains('\n');
        if (hasSeveralLines)
        {
            ChangeSelectedLines(line => line.Length == 0 ? line : unit + line);
        }
        else
        {
            ReplaceQuietly(selection, unit);
            TextArea.Caret.BringCaretToView();
        }
    }

    private string IndentationUnit => Indentation.UnitIn(code.File?.Lines ?? [], FilePath);

    /// <summary>The text of the current line, up to the cursor.</summary>
    private string TextBeforeCursor
    {
        get
        {
            int lineStart = Document.GetLineByOffset(Place).Offset;
            return Document.GetText(lineStart, Place - lineStart);
        }
    }

    /// <summary>A closing bracket at the start of a line belongs one level to the left.</summary>
    private void MoveLineToTheLeftBeforeBracket()
    {
        string textBefore = TextBeforeCursor;
        bool hasOnlyIndentation = textBefore.Length > 0 && Indentation.Leading(textBefore) == textBefore;
        if (hasOnlyIndentation && SelectedSpan.Length == 0)
        {
            var span = new TextSpan(Place - textBefore.Length, textBefore.Length);
            ReplaceQuietly(span, Indentation.RemovingOneLevel(textBefore, IndentationUnit));
        }
    }

    /// <summary>Changes the text without closing the help that is open.</summary>
    private void ReplaceQuietly(TextSpan span, string newText)
    {
        isReplacing = true;
        Replace(span, newText);
        isReplacing = false;
    }

    private void ChangeSelectedLines(Func<string, string> change)
    {
        TextSpan selection = SelectedSpan;
        int firstLine = TextLines.LineNumberAt(selection.Start);
        // A selection that ends at the very start of a line does not include that line.
        int lastCharacter = Math.Max(selection.End - 1, selection.Start);
        int lastLine = TextLines.LineNumberAt(lastCharacter);
        int start = TextLines.StartOfLine(firstLine);
        var span = new TextSpan(start, TextLines.EndOfLine(lastLine) - start);

        string oldText = Document.GetText(span.Start, span.Length);
        string newText = string.Join('\n', oldText.Split('\n').Select(change));
        if (newText == oldText)
        {
            return;
        }
        ReplaceQuietly(span, newText);
        if (selection.Length > 0)
        {
            SelectLines(new LineRange(firstLine, lastLine));
        }
        else
        {
            int movedBy = newText.Length - oldText.Length;
            Select(new TextSpan(Math.Max(selection.Start + movedBy, start), 0));
        }
    }

    // MARK: Keys

    private void HandleKey(KeyEventArgs key)
    {
        if (HandleSuggestionKey(key))
        {
            key.Handled = true;
        }
        else if (key.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Suggest(null);
            key.Handled = true;
        }
        else if (key.Key == Key.Escape)
        {
            Help.ClosePopups();
        }
    }

    /// <summary>While suggestions are open, some keys choose one of them.</summary>
    private bool HandleSuggestionKey(KeyEventArgs key)
    {
        if (Help.Suggestions is not { } suggestions || Keyboard.Modifiers != ModifierKeys.None)
        {
            return false;
        }
        switch (key.Key)
        {
            case Key.Down:
                Help.MoveSelection(1);
                return true;
            case Key.Up:
                Help.MoveSelection(-1);
                return true;
            case Key.Return or Key.Tab:
                Insert(suggestions.Matches[suggestions.SelectedIndex]);
                return true;
            case Key.Escape:
                Help.CloseSuggestions();
                return true;
            default:
                return false;
        }
    }

    // MARK: Suggestions

    /// <param name="typed">Null means that the user asked for suggestions, or removed a letter.</param>
    private void Suggest(string? typed)
    {
        if (!IsEditable || SelectedSpan.Length > 0)
        {
            return;
        }
        string word = WordBeforeCursor;
        if (typed is not null)
        {
            bool isOneCharacter = new StringInfo(typed).LengthInTextElements == 1;
            bool continuesWord = isOneCharacter && word.Length > 0 && !char.IsNumber(word, 0);
            if (!continuesWord && !Help.StartsSuggestions(typed))
            {
                Help.CloseSuggestions();
                return;
            }
        }
        int wordStart = Place - word.Length;
        Help.Suggest(word, wordStart, TextLines.PositionAt(Place), typed, () => PlaceOnScreen(wordStart));
    }

    private string WordBeforeCursor
    {
        get
        {
            string text = TextBeforeCursor;
            return text[StartOfWord(text, text.Length)..];
        }
    }

    /// <summary>Goes to the left for as long as there are letters.</summary>
    private static int StartOfWord(string text, int place)
    {
        int start = place;
        while (start > 0)
        {
            bool isSecondHalf = start > 1 && char.IsSurrogatePair(text, start - 2);
            int previous = start - (isSecondHalf ? 2 : 1);
            if (!SyntaxColorer.IsWordCharacter(text, previous))
            {
                break;
            }
            start = previous;
        }
        return start;
    }

    public void Insert(Completion completion)
    {
        if (Help.Suggestions is not { } suggestions || !IsEditable)
        {
            return;
        }
        Help.CloseSuggestions();
        int start = suggestions.WordStart;
        int end = Place;
        if (completion.Range is { } range)
        {
            start = TextLines.PlaceOf(range.Start);
            // The server can also ask to replace the rest of the word, behind the cursor.
            int lengthBehindCursor = Math.Max(range.End.Character - suggestions.Position.Character, 0);
            end = Math.Min(Place + lengthBehindCursor, Document.TextLength);
        }
        if (start > end)
        {
            return;
        }
        string textBefore = Document.GetText(0, start);
        ReplaceQuietly(new TextSpan(start, end - start), completion.NewText);
        TextArea.Caret.BringCaretToView();
        string lastCharacter = completion.NewText.Last(1);
        if (Help.StartsSuggestions(lastCharacter))
        {
            Suggest(lastCharacter);
        }
        WindowThread.Start(() => AddOtherEdits(completion, textBefore));
    }

    /// <summary>
    /// Adds what the suggestion needs elsewhere, such as an import. The user can type on in the meantime.
    /// </summary>
    private async Task AddOtherEdits(Completion completion, string textBefore)
    {
        TextDocument startDocument = Document;
        ValueList<TextEdit> edits = await Help.OtherEditsFor(completion);
        // The edits are for the text as it was. They only fit when everything above is still the same.
        bool isSameText = Document == startDocument && WholeText.StartsWith(textBefore, StringComparison.Ordinal);
        if (edits.IsEmpty || !isSameText || !IsEditable)
        {
            return;
        }
        TextSpan selection = SelectedSpan;
        TextLines lines = TextLines;
        int movedBy = 0;
        isReplacing = true;
        using (Document.RunUpdate())
        {
            // From the bottom to the top, so that the places of the other edits stay right.
            foreach (TextEdit edit in edits.OrderByDescending(edit => lines.RangeOf(edit.Range).Start))
            {
                TextSpan span = lines.RangeOf(edit.Range);
                if (span.End <= textBefore.Length)
                {
                    Document.Replace(span.Start, span.Length, edit.NewText);
                    movedBy += edit.NewText.Length - span.Length;
                }
            }
        }
        Select(new TextSpan(selection.Start + movedBy, selection.Length));
        isReplacing = false;
    }

    /// <summary>Where a character is, measured from the top left of this view.</summary>
    private Rect PlaceOnScreen(int place)
    {
        // The text may have become shorter while a server looked for its answer.
        TextLocation location = Document.GetLocation(Math.Min(place, Document.TextLength));
        Point inText = TextView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop);
        double left = TextView.TranslatePoint(new Point(0, 0), this).X + inText.X - TextView.HorizontalOffset;
        double top = ScrollArea.TranslatePoint(new Point(0, 0), this).Y
            + ScrollArea.HeightOfLine(location.Line) - ScrollArea.VerticalOffset;
        return new Rect(left, top, 1, TextView.DefaultLineHeight);
    }

    // MARK: Pointing

    private void PointerMoved(MouseEventArgs mouse)
    {
        if (Help.Explanation is not null && Help.ExplanationPlace.Contains(mouse.GetPosition(this)))
        {
            // The pointer is on the way to the card with the explanation.
            return;
        }
        int? place = CharacterAt(mouse);
        if (place is not null && place == pointedPlace)
        {
            return;
        }
        pointedPlace = place;
        waitingToExplain?.Cancel();
        Help.CloseExplanation();
        if (place is null || mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }
        code.Pointer = TextLines.PositionAt(place.Value);
        waitingToExplain = new CancellationTokenSource();
        CancellationToken cancellationToken = waitingToExplain.Token;
        WindowThread.Start(async () =>
        {
            await Task.Delay(ExplanationDelay, cancellationToken);
            if (Help.Suggestions is null)
            {
                Explain(place.Value);
            }
        });
    }

    private void PointerLeft(MouseEventArgs mouse)
    {
        waitingToExplain?.Cancel();
        pointedPlace = null;
        // The card lies on top of the code, so the pointer leaves the code when it moves into the card.
        if (!Help.ExplanationPlace.Contains(mouse.GetPosition(this)))
        {
            Help.CloseExplanation();
        }
    }

    private void Explain(int place)
    {
        if (place >= Document.TextLength)
        {
            return;
        }
        // The card opens at the start of the word, so it does not jump around inside the word.
        DocumentLine line = Document.GetLineByOffset(place);
        string lineText = Document.GetText(line);
        int placeInLine = place - line.Offset;
        bool isInWord = placeInLine < lineText.Length && SyntaxColorer.IsWordCharacter(lineText, placeInLine);
        int wordStart = isInWord ? line.Offset + StartOfWord(lineText, placeInLine) : place;
        Help.Explain(TextLines.PositionAt(place), ProblemsAt(place), PlaceOnScreen(wordStart));
    }

    /// <summary>The character under the pointer. Null next to the text.</summary>
    private int? CharacterAt(MouseEventArgs mouse)
    {
        Point point = mouse.GetPosition(TextView);
        if (point.X < 0 || point.Y < 0)
        {
            return null;
        }
        if (TextView.GetPositionFloor(point + TextView.ScrollOffset) is not { } position)
        {
            return null;
        }
        int place = Document.GetOffset(position.Location);
        bool isBehindLine = place >= Document.GetLineByNumber(position.Line).EndOffset;
        return isBehindLine ? null : place;
    }

    private void PressText(MouseButtonEventArgs press)
    {
        waitingToExplain?.Cancel();
        Help.ClosePopups();
        if (press.OriginalSource is LineNumberMargin)
        {
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && CharacterAt(press) is { } place)
        {
            TextArea.Focus();
            code.GoToDefinition(TextLines.PositionAt(place));
            press.Handled = true;
            return;
        }
        isPressingText = true;
    }

    /// <summary>
    /// A click takes away the marks of lines that were pointed out, also when the cursor was there already.
    /// </summary>
    private void ReleaseText()
    {
        if (isPressingText)
        {
            isPressingText = false;
            UseSelection();
        }
    }
}

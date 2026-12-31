using System.Globalization;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Crosscode;

/// <summary>
/// The bar above an editor to find text in it, and to replace that. Ctrl+F opens it for finding,
/// and Ctrl+H for replacing.
/// </summary>
internal sealed class FindBar : View
{
    private const double LargestFieldWidth = 340;

    private readonly EditorBox editor;
    private readonly State<bool> isOpen = new(false);
    private readonly State<bool> isReplacing = new(false);
    private readonly State<bool> matchesCase = new(false);
    private readonly State<string> searchedText = new("");
    private readonly State<string> newText = new("");
    /// <summary>What to show next to the field, such as "2 of 14".</summary>
    private readonly State<string> countText = new("");
    private readonly TextBox searchField;

    /// <summary>Where the searched text is, from top to bottom.</summary>
    private List<TextSpan> matches = [];
    /// <summary>True while this changes the text itself, which it does for many places at once.</summary>
    private bool isChangingText;

    public FindBar(EditorBox editor)
    {
        this.editor = editor;
        editor.TextView.BackgroundRenderers.Add(new MatchMarks(this));
        editor.TextArea.SelectionChanged += (_, _) => ShowCount();
        searchField = Inputs.TextBox(searchedText.Bind());
        searchField.FontSize = 13;
        searchField.PreviewKeyDown += (_, key) => HandleFieldKey(key, isReplaceField: false);

        Stack rows = Ui.Column(6, MakeFindRow(), MakeReplaceRow()).Margin(12, 7);
        Child = Ui.Column(0, rows, Ui.HorizontalLine()).ShownWhen(() => isOpen.Value);
        this.OnChange(() => (searchedText.Value, matchesCase.Value), _ => SearchedTextChanged());
    }

    // MARK: Parts

    private Stack MakeFindRow()
    {
        TextBlock count = Ui.Text("", 12, Theme.Soft).Margin(4, 0, 4, 0);
        count.Watch(text => text.Text = countText.Value);
        return Ui.Row(4,
            MakeField(searchField, "Find", searchedText).Grows(),
            count,
            MakeCaseButton(),
            Buttons.QuietIcon("chevron.up", "Previous match", () => SelectNext(isBackward: true), 12)
                .EnabledWhen(() => countText.Value.Length > 0),
            Buttons.QuietIcon("chevron.down", "Next match", () => SelectNext(isBackward: false), 12)
                .EnabledWhen(() => countText.Value.Length > 0),
            Buttons.QuietIcon("pencil", "Replace", () => isReplacing.Value = !isReplacing.Value, 12)
                .ShownWhen(() => isOpen.Value && editor.IsEditable),
            Buttons.QuietIcon("xmark", "Close", Close, 11));
    }

    private Stack MakeReplaceRow()
    {
        TextBox field = Inputs.TextBox(newText.Bind());
        field.FontSize = 13;
        field.PreviewKeyDown += (_, key) => HandleFieldKey(key, isReplaceField: true);
        return Ui.Row(4,
                MakeField(field, "Replace with", newText).Grows(),
                Buttons.Quiet("Replace", ReplaceSelectedMatch),
                Buttons.Quiet("Replace all", ReplaceAll))
            .ShownWhen(() => isReplacing.Value && isOpen.Value && editor.IsEditable);
    }

    private static Grid MakeField(TextBox field, string name, State<string> text)
    {
        TextBlock hint = Ui.Text(name, 13, Theme.Faint).IgnoringClicks()
            .Align(vertical: VerticalAlignment.Center).ShownWhen(() => text.Value.Length == 0);
        Border box = Ui.Box(Ui.Layers(hint, field.Named(name)), 7)
            .Bordered().Background(Theme.Clear).Padding(10, 0).Sized(height: 30);
        box.GotKeyboardFocus += (_, _) => box.Bordered(Theme.Faint);
        box.LostKeyboardFocus += (_, _) => box.Bordered();
        // In a wide window, the field stays on the left and does not take all of the room.
        var place = new Grid();
        place.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = LargestFieldWidth });
        place.Children.Add(box);
        return place;
    }

    private Button MakeCaseButton()
    {
        TextBlock label = Ui.Text("Aa", 12).Weight(FontWeights.Medium);
        label.Watch(text => text.Foreground(matchesCase.Value ? Theme.Ink : Theme.Faint));
        Button button = Buttons.Quiet(label, () => matchesCase.Value = !matchesCase.Value);
        return button.Tip("Match upper and lower case")
            .Watch(shown => shown.Named($"Match upper and lower case, {(matchesCase.Value ? "on" : "off")}"));
    }

    // MARK: Keys

    /// <summary>Keys that work everywhere in the editor.</summary>
    public void HandleKey(KeyEventArgs key)
    {
        bool isControl = Keyboard.Modifiers == ModifierKeys.Control;
        if (key.Key == Key.F && isControl)
        {
            Open(withReplace: false);
        }
        else if (key.Key == Key.H && isControl)
        {
            Open(withReplace: true);
        }
        else if (key.Key == Key.F3)
        {
            SelectNext(isBackward: Keyboard.Modifiers == ModifierKeys.Shift);
        }
        else
        {
            return;
        }
        key.Handled = true;
    }

    private void HandleFieldKey(KeyEventArgs key, bool isReplaceField)
    {
        if (key.Key == Key.Escape)
        {
            Close();
            key.Handled = true;
        }
        else if (key.Key == Key.Return)
        {
            if (isReplaceField)
            {
                ReplaceSelectedMatch();
            }
            else
            {
                SelectNext(isBackward: Keyboard.Modifiers == ModifierKeys.Shift);
            }
            key.Handled = true;
        }
    }

    private void Open(bool withReplace)
    {
        TextSpan selection = editor.SelectedSpan;
        string selectedText = editor.Document.GetText(selection.Start, selection.Length);
        isOpen.Value = true;
        isReplacing.Value = withReplace;
        if (selectedText.Length > 0 && !selectedText.Contains('\n'))
        {
            searchedText.Value = selectedText;
        }
        FindMatches();
        // The field can only take the keyboard once it is on screen.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            searchField.Focus();
            searchField.SelectAll();
        });
    }

    private void Close()
    {
        isOpen.Value = false;
        FindMatches();
        editor.TextArea.Focus();
    }

    // MARK: Finding

    private void SearchedTextChanged()
    {
        FindMatches();
        // Shows the first match from here on while the user types, without skipping the one that is selected.
        if (isOpen.Value && matches.Count > 0)
        {
            int start = editor.SelectedSpan.Start;
            Show(matches.Find(match => match.Start >= start) ?? matches[0]);
        }
    }

    /// <summary>Called when the text in the editor has changed.</summary>
    public void TextChanged()
    {
        if (isOpen.Value && !isChangingText)
        {
            FindMatches();
        }
    }

    private void FindMatches()
    {
        matches = isOpen.Value ? FindIn(editor.WholeText, searchedText.Value) : [];
        ShowCount();
        editor.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private List<TextSpan> FindIn(string text, string searched)
    {
        List<TextSpan> found = [];
        if (searched.Length == 0)
        {
            return found;
        }
        StringComparison comparison =
            matchesCase.Value ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int place = text.IndexOf(searched, comparison);
        while (place >= 0)
        {
            found.Add(new TextSpan(place, searched.Length));
            place = text.IndexOf(searched, place + searched.Length, comparison);
        }
        return found;
    }

    private void ShowCount()
    {
        if (!isOpen.Value || searchedText.Value.Length == 0)
        {
            countText.Value = "";
            return;
        }
        if (matches.Count == 0)
        {
            countText.Value = "No matches";
            return;
        }
        int index = IndexOfSelectedMatch();
        string count = matches.Count.ToString("N0", CultureInfo.CurrentCulture);
        countText.Value = index >= 0 ? $"{index + 1} of {count}" : count + (matches.Count == 1 ? " match" : " matches");
    }

    /// <summary>-1 when the selected text is not one of the matches.</summary>
    private int IndexOfSelectedMatch()
    {
        TextSpan selection = editor.SelectedSpan;
        int index = IndexOfFirstMatchFrom(selection.Start);
        return index < matches.Count && matches[index] == selection ? index : -1;
    }

    /// <summary>The first match that starts at this place or below it. Halves the list each time.</summary>
    private int IndexOfFirstMatchFrom(int place)
    {
        int low = 0;
        int high = matches.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (matches[middle].Start < place)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    /// <summary>Goes around: after the last match comes the first one.</summary>
    private void SelectNext(bool isBackward)
    {
        if (searchedText.Value.Length == 0)
        {
            Open(withReplace: false);
            return;
        }
        if (!isOpen.Value)
        {
            // F3 also goes on with the last search after the bar was closed.
            isOpen.Value = true;
            FindMatches();
        }
        if (matches.Count == 0)
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        TextSpan selection = editor.SelectedSpan;
        int index = isBackward
            ? IndexOfFirstMatchFrom(selection.Start) - 1
            : IndexOfFirstMatchFrom(selection.Length > 0 ? selection.Start + 1 : selection.Start);
        Show(matches[(index + matches.Count) % matches.Count]);
    }

    private void Show(TextSpan match)
    {
        editor.Select(match);
        editor.ShowCursorInMiddle();
    }

    // MARK: Replacing

    private void ReplaceSelectedMatch()
    {
        int index = IndexOfSelectedMatch();
        if (index >= 0 && editor.IsEditable)
        {
            editor.Replace(matches[index], newText.Value);
        }
        SelectNext(isBackward: false);
    }

    private void ReplaceAll()
    {
        if (matches.Count == 0 || !editor.IsEditable)
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        isChangingText = true;
        // All changes together are one step to undo.
        using (editor.Document.RunUpdate())
        {
            // From the bottom to the top, so that the places of the other matches stay right.
            foreach (TextSpan match in Enumerable.Reverse(matches))
            {
                editor.Document.Replace(match.Start, match.Length, newText.Value);
            }
        }
        isChangingText = false;
        FindMatches();
    }

    // MARK: Marks in the text

    /// <summary>Colors every match, so that the user sees them all at once.</summary>
    private sealed class MatchMarks(FindBar findBar) : IBackgroundRenderer
    {
        private const double Strength = 0.3;
        private const double CornerRadius = 2;

        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawing)
        {
            if (findBar.matches.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
            {
                return;
            }
            int firstVisible = textView.VisualLines[0].StartOffset;
            int lastVisible = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            Brush brush = Theme.Brush(Theme.YellowIcon.WithOpacity(Strength));
            for (int i = findBar.IndexOfFirstMatchFrom(firstVisible); i < findBar.matches.Count; i++)
            {
                TextSpan match = findBar.matches[i];
                if (match.End > lastVisible)
                {
                    return;
                }
                var segment = new TextSegment { StartOffset = match.Start, Length = match.Length };
                foreach (Rect area in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                {
                    drawing.DrawRoundedRectangle(brush, null, area, CornerRadius, CornerRadius);
                }
            }
        }
    }
}

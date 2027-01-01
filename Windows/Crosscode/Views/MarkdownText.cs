namespace Crosscode;

/// <summary>For messages where the app wants to know what the user selected.</summary>
/// <param name="Ranges">The selected characters. It is empty when nothing is selected.</param>
/// <param name="OnChange">Gets the new ranges, and the text in them.</param>
/// <param name="OnAdd">Makes the user's next message about the selected text.</param>
/// <param name="OnHandOff">Starts a new chat about the selected text.</param>
public sealed record MarkdownSelection(
    Func<ValueList<TextSpan>> Ranges, Action<ValueList<TextSpan>, string> OnChange, Action OnAdd, Action OnHandOff);

/// <summary>For messages where the names of files are links.</summary>
/// <param name="Names">Gives null until the files are known.</param>
public sealed record MarkdownFileLinks(Func<FileNames?> Names, Action<FileLink> OnOpen);

/// <summary>Shows a message with its formatting. The user can select any part of it.</summary>
public sealed class MarkdownText : View
{
    private readonly MarkdownSelection? selection;
    /// <summary>For what floats over the text. It takes no space itself.</summary>
    private readonly Canvas floating = new();
    /// <summary>Most messages never need one, so it is made for the first selection.</summary>
    private SelectionBar? selectionBar;

    /// <summary>
    /// Without a text size, it follows the setting for chats.
    /// When it is animated, new text appears bit by bit.
    /// </summary>
    public MarkdownText(
        Func<string> text, double? textSize = null, MarkdownSelection? selection = null,
        MarkdownFileLinks? fileLinks = null, bool isAsNarrowAsText = false, Func<bool>? isAnimated = null)
    {
        this.selection = selection;
        var textView = new MarkdownTextView
        {
            IsAsNarrowAsText = isAsNarrowAsText,
            IsAnimated = isAnimated ?? (() => false),
            OnSelect = selection?.OnChange,
            OnMoveSelectionBar = selection is null ? null : MoveSelectionBar,
            OnOpenFile = fileLinks?.OnOpen
        };
        // Tells the tip where the link is.
        floating.Children.Add(textView.LinkMarker);
        textView.Watch(view => view.Show(text(), textSize ?? AppSettings.ChatTextSize, fileLinks?.Names()));
        if (selection is not null)
        {
            textView.Watch(view => view.ShowSelection(selection.Ranges()));
        }

        Child = Ui.Layers(textView, floating);
        // Lines up the text itself with what is above and below it.
        this.Margin(-MarkdownTextView.SideSpace, 0);
    }

    /// <summary>Null hides the options for the selected text.</summary>
    private void MoveSelectionBar(Point? place)
    {
        if (place is not { } topLeft)
        {
            if (selectionBar is not null)
            {
                selectionBar.Visibility = Visibility.Collapsed;
            }
            return;
        }
        if (selectionBar is null)
        {
            selectionBar = new SelectionBar(selection!.OnAdd, selection.OnHandOff);
            floating.Children.Add(selectionBar);
        }
        selectionBar.Visibility = Visibility.Visible;
        Canvas.SetLeft(selectionBar, topLeft.X);
        Canvas.SetTop(selectionBar, topLeft.Y);
    }
}

/// <summary>Plain output of a command, in a box that scrolls.</summary>
public sealed class CodeBlock : View
{
    private const double TallestBox = 320;

    public CodeBlock(Func<string> text)
    {
        // One text for all lines, so that the user can select more than one of them.
        TextBlock output = Ui.CodeText("", 12.5, Theme.Ink).Selectable();
        output.TextTrimming = TextTrimming.None;
        output.LineHeight = 18;
        output.HorizontalAlignment = HorizontalAlignment.Left;
        output.Watch(shown => shown.Text = text());

        ScrollViewer scroll = Ui.Scroll(output.Margin(Layout.CardMargin, 12)).MaxHeight(TallestBox);
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        WheelScrolling.Improve(scroll);
        Child = Ui.Box(scroll, Layout.CardCorner).Background(Theme.CodeBlock).Bordered(Theme.Line);
    }
}

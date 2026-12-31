namespace Crosscode;

/// <summary>A large box for plain text. Long lines continue on the next line.</summary>
public sealed class PlainTextEditor : EditorBox
{
    private readonly Bound<string> text;
    /// <summary>True while this puts another text into the box, which the owner of the text knows already.</summary>
    private bool isUpdating;

    /// <param name="takesKeyboard">Lets the user type in it right away.</param>
    public PlainTextEditor(
        string name, Bound<string> text, Func<double> textSize, bool takesKeyboard = true,
        Func<bool>? isEditable = null)
        : base(name, new Thickness(24, 16, 24, 16), wrapsLines: true, usesCodeColors: false)
    {
        this.text = text;
        this.Watch(_ => UseTextSize(textSize(), lineHeight: null));
        this.Watch(_ => IsEditable = isEditable?.Invoke() ?? true);
        this.Watch(_ => Show(text.Value));
        if (takesKeyboard)
        {
            TextArea.FocusedAtStart();
        }
    }

    private void Show(string newText)
    {
        if (newText == WholeText)
        {
            return;
        }
        isUpdating = true;
        ReplaceDocument(newText);
        isUpdating = false;
    }

    protected override void TextChanged()
    {
        if (!isUpdating)
        {
            text.Value = WholeText;
        }
    }
}

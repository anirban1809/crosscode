namespace Crosscode;

/// <summary>Shows the open file with line numbers. The user can edit it, and select lines.</summary>
public sealed class CodeTextView : View
{
    private readonly CodeBrowser code;
    private readonly Func<bool> canEdit;
    private readonly CodeEditorView editor;
    /// <summary>The version of the text that was last put into the view.</summary>
    private int shownVersion;

    public CodeTextView(CodeBrowser code, Func<bool> canEdit)
    {
        this.code = code;
        this.canEdit = canEdit;
        editor = new CodeEditorView(code);
        Child = editor;
        this.Watch(_ => Update());
        this.OnChange(() => code.ChosenSuggestion, InsertSuggestion);
    }

    private void Update()
    {
        if (code.File is not { } file)
        {
            return;
        }
        editor.IsUpdating = true;
        editor.UseSize(AppSettings.CodeTextSize);
        editor.IsEditable = canEdit();
        bool isOtherFile = editor.FilePath != file.Path;
        if (isOtherFile || shownVersion != code.TextVersion)
        {
            editor.Show(file.Text, file.Path);
            shownVersion = code.TextVersion;
        }
        editor.Mark(code.Help.Problems);
        bool hasOtherSelection = editor.SelectedLines != code.SelectedLines;
        if (hasOtherSelection)
        {
            editor.PointOut(code.SelectedLines);
        }
        editor.IsUpdating = false;

        // Not while updating, because the code browser has to remember the new place.
        if (hasOtherSelection && code.SelectedLines is { } lines)
        {
            editor.ScrollArea.WhenSized(() => editor.ShowInMiddle(lines));
        }
        else if (isOtherFile)
        {
            double height = code.ScrollHeights.GetValueOrDefault(file.Path);
            editor.ScrollArea.WhenSized(() => editor.ScrollArea.ScrollTo(height));
        }
    }

    /// <summary>The user clicked a suggestion, which is the same as choosing it with the keyboard.</summary>
    private void InsertSuggestion(Completion? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }
        code.ChosenSuggestion = null;
        editor.TextArea.Focus();
        editor.Insert(suggestion);
    }
}

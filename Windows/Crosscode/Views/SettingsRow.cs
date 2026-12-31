namespace Crosscode;

/// <summary>Rows of settings below each other. The title is empty when the title of the page says enough.</summary>
public sealed class SettingsSection : View
{
    public SettingsSection(string title, params UIElement?[] rows)
    {
        TextBlock? titleText = null;
        if (title.Length > 0)
        {
            titleText = Ui.Text(title, 15).Weight(FontWeights.SemiBold).Margin(0, 0, 0, 14);
        }
        Child = Ui.Column(0, titleText, Ui.HorizontalLine(), Ui.Column(0, rows));
    }
}

/// <summary>One setting: its name at the left, and the control that changes it at the right.</summary>
public sealed class SettingsRow : View
{
    public SettingsRow(string title, UIElement control, string details = "") : this(title, control, () => details)
    {
    }

    /// <summary>For details that can change. Nothing is shown while they are empty.</summary>
    public SettingsRow(string title, UIElement control, Func<string> details)
    {
        const double detailsSize = 12.5;
        const int mostLines = 2;
        TextBlock detailsText = Ui.Paragraph("", detailsSize, Theme.Soft);
        detailsText.TextTrimming = TextTrimming.CharacterEllipsis;
        detailsText.MaxHeight = detailsText.LineHeight * mostLines;
        detailsText.Watch(shown =>
        {
            shown.Text = details();
            shown.Visibility = shown.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        });

        Stack texts = Ui.Column(4, Ui.Text(title), detailsText);
        Border row = Ui.Box(Ui.Row(20, texts.Grows(), control)).Padding(0, 12).MinHeight(60);
        Child = Ui.Column(0, row, Ui.HorizontalLine());
    }
}

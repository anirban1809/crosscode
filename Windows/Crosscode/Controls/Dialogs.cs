using System.Windows.Media.Effects;

namespace Crosscode;

/// <summary>Dialogs that lie over the whole window.</summary>
public static class Dialogs
{
    /// <summary>Darkens the window and shows a dialog in the middle of it.</summary>
    public static UIElement Layer(UIElement dialog)
    {
        const double cornerRadius = 16;
        // Keeps clicks away from the page behind the dialog. The window can still be moved.
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)) };
        TopBar moveArea = new(null) { VerticalAlignment = VerticalAlignment.Top };

        var clipped = new Border { Child = dialog };
        clipped.SizeChanged += (_, change) =>
            clipped.Clip = new RectangleGeometry(new Rect(change.NewSize), cornerRadius - 1, cornerRadius - 1);
        Border card = Ui.Box(clipped, cornerRadius).Bordered().Background(Theme.Window)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        card.Effect = new DropShadowEffect { BlurRadius = 50, ShadowDepth = 12, Direction = 270, Opacity = 0.35 };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        // Otherwise typing would still go to the message box behind the dialog.
        card.Focusable = true;
        card.FocusVisualStyle = null;
        card.Loaded += (_, _) =>
        {
            if (!card.IsKeyboardFocusWithin)
            {
                card.Focus();
            }
        };
        return Ui.Layers(shade, moveArea, card);
    }

    public static UIElement Question(Question question)
    {
        var text = new State<string>(question.StartText);
        void Close() => App.Overlays.Question = null;
        bool CanConfirm() => question.FieldLabel is null || text.Value.Trim().Length > 0;

        FrameworkElement? field = null;
        if (question.FieldLabel is not null)
        {
            field = Inputs.LabeledField(question.FieldLabel, "", text.Bind()).FocusedAtStart();
        }
        Button confirm = Buttons.Main(question.ConfirmTitle, () =>
        {
            Close();
            question.OnConfirm(text.Value.Trim());
        }, isPrimary: true, question.IsDestructive).EnabledWhen(CanConfirm);
        // Return must not delete anything by accident.
        confirm.IsDefault = !question.IsDestructive;

        Button? otherButton = null;
        if (question.OtherChoice is { } otherChoice)
        {
            otherButton = Buttons.Main(otherChoice.Title, () =>
            {
                Close();
                otherChoice.Action();
            });
        }
        return Pages.Sheet(
            question.Title,
            Ui.Column(22,
                question.Message.Length > 0 ? Ui.Paragraph(question.Message, color: Theme.Soft) : null, field),
            Ui.Spacer(), Buttons.Main("Cancel", Close).PressedByEscape(), otherButton, confirm);
    }

    public static UIElement Error(string message, Action onClose)
    {
        ScrollViewer text = Ui.Scroll(Ui.Paragraph(message).Selectable()).MaxHeight(360);
        return Pages.Sheet(
            "Something went wrong", text,
            Ui.Spacer(), Buttons.Main("OK", onClose, isPrimary: true).PressedByReturn().PressedByEscape());
    }
}

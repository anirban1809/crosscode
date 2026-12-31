using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace Crosscode;

/// <summary>The buttons of the app. Their looks are in Styles.xaml.</summary>
public static class Buttons
{
    /// <summary>The usual button. The main action on a screen is primary, which fills it in.</summary>
    public static Button Main(string title, Action action, bool isPrimary = false, bool isDestructive = false)
    {
        return Main(new TextBlock { Text = title }, action, isPrimary, isDestructive).Named(title);
    }

    public static Button Main(UIElement label, Action action, bool isPrimary = false, bool isDestructive = false)
    {
        string style = "MainButton";
        if (isPrimary)
        {
            style = isDestructive ? "DestructiveButton" : "PrimaryButton";
        }
        return Make(style, label, action);
    }

    /// <summary>A button without a border. A background appears under the pointer.</summary>
    public static Button Quiet(UIElement label, Action action) => Make("QuietButton", label, action);

    public static Button Quiet(string title, Action action) => Quiet(new TextBlock { Text = title }, action).Named(title);

    /// <summary>A quiet button with only a picture. Its name is for the tip and for screen readers.</summary>
    public static Button QuietIcon(string icon, string name, Action action, double size = 14, double thickness = 1.6)
    {
        return Quiet(Ui.Icon(icon, size, thickness), action).Named(name).Tip(name);
    }

    /// <summary>A button without any look, for rows and cards that act as a button.</summary>
    public static Button Plain(UIElement label, Action action) => Make("PlainButton", label, action);

    /// <summary>Underlined text that acts as a button.</summary>
    public static Button TextLink(string title, Action action, double size = Ui.NormalTextSize)
    {
        var label = new TextBlock(new Underline(new Run(title))) { FontWeight = FontWeights.Medium, FontSize = size };
        return Make("TextLink", label, action).Named(title);
    }

    /// <summary>A small button that adds one more to the list above it.</summary>
    public static Button Add(string title, Action action)
    {
        Button button = Quiet(Ui.Row(7, Ui.Icon("plus", 12, 1.6), new TextBlock { Text = title }), action).Named(title);
        // Lines up the plus sign with the list.
        return button.Margin(-8, 0, 0, 0).Align(HorizontalAlignment.Left);
    }

    public static T EnabledWhen<T>(this T control, Func<bool> condition) where T : FrameworkElement
    {
        return control.Watch(changed => changed.IsEnabled = condition());
    }

    /// <summary>The Return key presses this button in a dialog.</summary>
    public static Button PressedByReturn(this Button button)
    {
        button.IsDefault = true;
        return button;
    }

    /// <summary>The Escape key presses this button in a dialog.</summary>
    public static Button PressedByEscape(this Button button)
    {
        button.IsCancel = true;
        return button;
    }

    private static Button Make(string style, UIElement label, Action action)
    {
        var button = new Button { Content = label };
        button.SetResourceReference(FrameworkElement.StyleProperty, style);
        button.Click += (_, click) =>
        {
            // A button inside another one, such as in a row, must not press both.
            click.Handled = true;
            action();
        };
        return button;
    }
}

using System.Windows.Media.Effects;

namespace Crosscode;

/// <summary>What the user can do with text that they selected in a chat. It floats next to that text.</summary>
public sealed class SelectionBar : View
{
    private static readonly Size BarSize = new(322, 38);
    /// <summary>The space between the bar and the selected text.</summary>
    private const double Gap = 6;

    public SelectionBar(Action onAdd, Action onHandOff)
    {
        Button add = Buttons.Quiet(MakeLabel("Add to this chat", "text.quote"), onAdd)
            .Named("Add to this chat").Tip("Your next message here will be about this text");
        Button handOff = Buttons.Quiet(MakeLabel("Hand off to new chat", "arrow.turn.down.right"), onHandOff)
            .Named("Hand off to new chat").Tip("Starts a sub-session about this text, below this session");
        Stack buttons = Ui.Row(2, add, Ui.VerticalLine().Sized(1, 18), handOff)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        Border bar = Ui.Box(buttons, 10).Background(Theme.Raised).Bordered();
        bar.Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Direction = 270, Opacity = 0.16 };
        Child = bar;
        Cursor = Cursors.Arrow;
        this.Sized(BarSize.Width, BarSize.Height).Named("Selected text");
    }

    private static Stack MakeLabel(string title, string icon)
    {
        return Ui.Row(6, Ui.Icon(icon, 12), Ui.Text(title, 13, Theme.Ink));
    }

    /// <summary>The top left corner of the bar: below the selected text, or above it when there is no room below.</summary>
    public static Point Place(Rect firstLine, Rect lastLine, Rect visibleArea)
    {
        double below = lastLine.Bottom + Gap;
        double above = firstLine.Top - Gap - BarSize.Height;
        double lowestTop = visibleArea.Bottom - Gap - BarSize.Height;
        bool isOnScreen = lastLine.Bottom > visibleArea.Top && firstLine.Top < visibleArea.Bottom;

        double top = below;
        if (isOnScreen && below > lowestTop)
        {
            // A selection that is taller than the window has no room above it either.
            top = above >= visibleArea.Top ? above : lowestTop;
        }
        double rightmostLeft = visibleArea.Right - Gap - BarSize.Width;
        double left = Math.Max(Math.Min(lastLine.Left, rightmostLeft), visibleArea.Left + Gap);
        return new Point(left, top);
    }
}

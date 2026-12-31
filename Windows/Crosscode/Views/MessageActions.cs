using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>A message with small buttons below it. They appear when the pointer is over the message.</summary>
public sealed class MessageWithActions : View
{
    /// <param name="isAlwaysShown">Gives true when the buttons stay visible without the pointer.</param>
    /// <param name="isHidden">Gives true while the message is not complete yet.</param>
    /// <param name="onRewind">Null when the user can never go back to this message.</param>
    /// <param name="canRewind">Gives false while the user can't go back, for example because the agent works.</param>
    public MessageWithActions(
        Func<string> text, bool isUserMessage, UIElement message, Func<bool>? isAlwaysShown = null,
        Func<bool>? isHidden = null, Action? onRewind = null, Func<bool>? canRewind = null)
    {
        var isHovered = new State<bool>(false);
        var hasKeyboard = new State<bool>(false);
        Button? rewindButton = null;
        if (onRewind is not null)
        {
            rewindButton = Buttons.QuietIcon("arrow.uturn.backward", "Rewind to this message", onRewind);
            rewindButton.ShownWhen(() => canRewind?.Invoke() ?? true);
        }
        Stack actions = Ui.Row(0, rewindButton, MakeCopyButton(text))
            .Sized(height: Layout.MessageActionsHeight)
            // Lines up the picture in the button with the text, not the edge of the button.
            .Margin(isUserMessage ? 0 : -8, 0, 0, 0)
            .Align(isUserMessage ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        actions.IsKeyboardFocusWithinChanged += (_, _) => hasKeyboard.Value = actions.IsKeyboardFocusWithin;
        actions.Opacity = 0;
        bool wasShown = false;
        actions.Watch(row =>
        {
            bool isIncomplete = isHidden?.Invoke() ?? false;
            // The Tab key must not stop at a button that can't be used yet.
            row.IsEnabled = !isIncomplete;
            bool isShown = !isIncomplete && (isHovered.Value || hasKeyboard.Value || (isAlwaysShown?.Invoke() ?? false));
            row.IsHitTestVisible = isShown;
            if (isShown != wasShown)
            {
                wasShown = isShown;
                Fades.FadeTo(row, isShown ? 1 : 0, seconds: 0.12);
            }
        });

        // The options for selected text can reach over the buttons.
        Panel.SetZIndex(message, 1);
        Child = Ui.Box(Ui.Column(0, message, actions)).Background(Theme.Clear).TrackHover(isHovered);
        // The buttons take the place of the usual space above the next message. It is there even
        // while they are hidden, so nothing moves when they appear.
        this.Margin(0, 0, 0, -Layout.MessageSpacing);
    }

    /// <summary>Copies a message. Shows a check mark for a moment, because copying has no other visible result.</summary>
    private static Button MakeCopyButton(Func<string> text)
    {
        var isCopied = new State<bool>(false);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            isCopied.Value = false;
        };
        Button button = Buttons.Quiet(Ui.Icon("doc.on.doc").Watch(icon =>
            // Both pictures have the same width, so the button does not change its size.
            icon.Name = isCopied.Value ? "checkmark" : "doc.on.doc"), () =>
        {
            if (!TextClipboard.Copy(text()))
            {
                return;
            }
            isCopied.Value = true;
            // A second click starts the wait again.
            timer.Stop();
            timer.Start();
        });
        button.Tip("Copy");
        return button.Watch(shown => shown.Named(isCopied.Value ? "Copied" : "Copy message"));
    }
}

/// <summary>Asks whether to go back to an earlier message, and says which files that changes.</summary>
public static class RewindQuestion
{
    private const int MaxShownFiles = 5;

    public static async Task<Question> Make(Guid messageId, ChatSession session, AppModel model)
    {
        ValueList<string> files = [];
        string aboutFiles = "No files have to change for this.";
        try
        {
            files = await model.FilesToRewind(messageId, session.Id);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            aboutFiles = $"Your files stay as they are. {error.Message}";
        }
        return Make(messageId, session, files, aboutFiles, model);
    }

    public static Question Make(
        Guid messageId, ChatSession session, IReadOnlyList<string> files, string aboutFiles, AppModel model)
    {
        const string aboutChat = "This message and everything after it leave the chat. "
            + "You get the message back in the box, to change it or send it again.";
        if (files.Count == 0)
        {
            return new Question
            {
                Title = "Rewind to this message?",
                Message = aboutChat + "\n\n" + aboutFiles,
                ConfirmTitle = "Rewind",
                IsDestructive = true,
                OnConfirm = _ => model.Rewind(messageId, session.Id, restoresFiles: false)
            };
        }

        string fileList = string.Join("\n", files.Take(MaxShownFiles));
        if (files.Count > MaxShownFiles)
        {
            fileList += $"\nand {files.Count - MaxShownFiles} more";
        }
        string filesTitle = files.Count == 1 ? "This file" : $"These {files.Count} files";
        return new Question
        {
            Title = "Rewind to this message?",
            Message = aboutChat + $"\n\n{filesTitle} can also go back to how they were before it. "
                + "Your own later edits in them are then lost too.\n\n" + fileList,
            ConfirmTitle = "Chat and files",
            IsDestructive = true,
            OtherChoice = new OtherChoice(
                "Only the chat", () => model.Rewind(messageId, session.Id, restoresFiles: false)),
            OnConfirm = _ => model.Rewind(messageId, session.Id, restoresFiles: true)
        };
    }
}

/// <summary>Small changes that happen gradually, so that the user notices them.</summary>
internal static class Fades
{
    private const double UsualSeconds = 0.25;

    public static bool AreOn => SystemParameters.ClientAreaAnimation && !App.Model.UsesSampleData;

    public static void FadeTo(UIElement view, double opacity, double seconds = UsualSeconds)
    {
        if (!AreOn)
        {
            view.BeginAnimation(UIElement.OpacityProperty, null);
            view.Opacity = opacity;
            return;
        }
        view.BeginAnimation(UIElement.OpacityProperty, MakeAnimation(opacity, seconds));
    }

    public static DoubleAnimation MakeAnimation(double end, double seconds = UsualSeconds)
    {
        return new DoubleAnimation(end, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
    }

    /// <summary>One line of text. When it changes, the old text fades into the new one.</summary>
    public static FrameworkElement Text(
        Func<string> text, double size, ThemeColor color, FontWeight? weight = null)
    {
        var place = new Grid();
        TextBlock? current = null;
        return place.Watch(_ =>
        {
            string newText = text();
            if (current?.Text == newText)
            {
                return;
            }
            TextBlock? earlier = current;
            current = Ui.Text(newText, size, color).Weight(weight ?? FontWeights.Normal);
            place.Children.Add(current);
            if (earlier is null)
            {
                return;
            }
            if (!AreOn)
            {
                place.Children.Remove(earlier);
                return;
            }
            current.Opacity = 0;
            FadeTo(current, 1);
            DoubleAnimation leaving = MakeAnimation(0);
            leaving.Completed += (_, _) => place.Children.Remove(earlier);
            earlier.BeginAnimation(UIElement.OpacityProperty, leaving);
        });
    }
}

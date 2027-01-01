using System.Globalization;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Crosscode;

/// <summary>Fields, switches and other controls that change a value.</summary>
public static class Inputs
{
    /// <summary>
    /// A text field with a border. With more than one line, it gets higher when the text is long.
    /// </summary>
    public static FrameworkElement Field(
        string label, string example, Bound<string> text, bool usesCodeFont = false, bool isSecret = false,
        int maxLines = 1)
    {
        Control field = isSecret ? SecretBox(text) : TextBox(text, maxLines);
        field.FontSize = usesCodeFont ? 12.5 : Ui.NormalTextSize;
        TextBlock hint = Ui.Text(example, field.FontSize, Theme.Faint)
            .Align(vertical: VerticalAlignment.Top).IgnoringClicks()
            .ShownWhen(() => text.Value.Length == 0);
        if (usesCodeFont)
        {
            field.UsingCodeFont();
            hint.UsingCodeFont();
        }
        bool hasManyLines = maxLines > 1;
        if (!hasManyLines)
        {
            hint.VerticalAlignment = VerticalAlignment.Center;
        }
        Border box = Ui.Box(Ui.Layers(hint, field.Named(label)), Layout.RowCorner)
            .Bordered().Padding(12, hasManyLines ? 10 : 0).MinHeight(38);
        box.Background = Brushes.Transparent;
        box.Cursor = Cursors.IBeam;
        // A click next to the text also starts typing.
        box.MouseLeftButtonDown += (_, _) => field.Focus();
        box.GotKeyboardFocus += (_, _) => box.Bordered(Theme.Faint);
        box.LostKeyboardFocus += (_, _) => box.Bordered();
        return box;
    }

    /// <summary>A text field with its name above it, used in the sheets.</summary>
    public static FrameworkElement LabeledField(string label, string example, Bound<string> text)
    {
        return Ui.Column(9, Ui.Text(label).Weight(FontWeights.Medium), Field(label, example, text));
    }

    /// <summary>Only the text field itself, without a border. It makes new lines for long text, but Return does not.</summary>
    public static TextBox TextBox(Bound<string> text, int maxLines = 1)
    {
        var box = new TextBox { FontSize = Ui.NormalTextSize };
        if (maxLines > 1)
        {
            box.TextWrapping = TextWrapping.Wrap;
            box.MaxLines = maxLines;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        box.Watch(shown =>
        {
            string newText = text.Value;
            if (shown.Text != newText)
            {
                shown.Text = newText;
                shown.CaretIndex = newText.Length;
            }
        });
        box.TextChanged += (_, _) =>
        {
            if (text.Read() != box.Text)
            {
                text.Value = box.Text;
            }
        };
        return box;
    }

    /// <summary>Shows dots instead of the text.</summary>
    private static PasswordBox SecretBox(Bound<string> text)
    {
        var box = new PasswordBox();
        box.Watch(shown =>
        {
            if (shown.Password != text.Value)
            {
                shown.Password = text.Value;
            }
        });
        box.PasswordChanged += (_, _) => text.Value = box.Password;
        return box;
    }

    /// <summary>Puts the keyboard in the first field of this view as soon as it is on screen.</summary>
    public static T FocusedAtStart<T>(this T view) where T : FrameworkElement
    {
        view.Loaded += (_, _) => WindowThread.Post(() =>
        {
            if (view is Control)
            {
                view.Focus();
            }
            else
            {
                view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        });
        return view;
    }

    /// <summary>Shows all choices next to each other, for when there are only two or three.</summary>
    public static FrameworkElement ChoiceBar<T>(
        string name, IReadOnlyList<T> choices, Bound<T> selection, Func<T, string> title, double height = 34)
    {
        const double edge = 3;
        Stack bar = Ui.Row(edge);
        foreach (T choice in choices)
        {
            TextBlock text = Ui.Text(title(choice), 13).Align(HorizontalAlignment.Center, VerticalAlignment.Center);
            double innerHeight = height - edge * 2;
            Border background = Ui.Box(text, innerHeight / 2).Padding(14, 0).Sized(height: innerHeight);
            background.Watch(box =>
            {
                bool isSelected = EqualityComparer<T>.Default.Equals(choice, selection.Value);
                box.Background(isSelected ? Theme.RaisedChoice : Theme.Clear);
                text.Foreground(isSelected ? Theme.Ink : Theme.Soft);
                text.FontWeight = isSelected ? FontWeights.Medium : FontWeights.Normal;
            });
            bar.Children.Add(Buttons.Plain(background, () => selection.Value = choice).Named(title(choice)));
        }
        return Ui.Box(bar, height / 2).Background(Theme.Track).Padding(edge, edge).Named(name);
    }

    public static Button Switch(string name, Bound<bool> isOn)
    {
        const double width = 40;
        const double height = 24;
        const double knobSize = 18;
        const double knobMargin = 3;
        var knobPlace = new TranslateTransform();
        Ellipse knob = new Ellipse
        {
            Width = knobSize, Height = knobSize, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(knobMargin, 0, 0, 0), RenderTransform = knobPlace
        }.Fill(Theme.SwitchKnob);
        Border track = Ui.Box(knob, height / 2).Sized(width, height);
        Button button = Buttons.Plain(track, () => isOn.Value = !isOn.Value);
        button.VerticalAlignment = VerticalAlignment.Center;
        bool isFirstTime = true;
        track.Watch(box =>
        {
            bool isOnNow = isOn.Value;
            box.Background(isOnNow ? Theme.Good : Theme.SwitchOff);
            button.Named($"{name}, {(isOnNow ? "on" : "off")}");
            double place = isOnNow ? width - knobSize - knobMargin * 2 : 0;
            // Only a change by the user moves the knob slowly.
            var duration = TimeSpan.FromSeconds(isFirstTime ? 0 : 0.15);
            knobPlace.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(place, duration));
            isFirstTime = false;
        });
        return button;
    }

    /// <summary>The small box at the start of a row that can be chosen.</summary>
    public static FrameworkElement CheckMark(Func<bool> isOn)
    {
        Icon mark = Ui.Icon("checkmark", 11, 2.2).Foreground(Theme.OnInk).Align(HorizontalAlignment.Center);
        Border box = Ui.Box(mark, 5).Sized(18, 18).Align(vertical: VerticalAlignment.Center);
        return box.Watch(shown =>
        {
            bool isOnNow = isOn();
            shown.Background(isOnNow ? Theme.Ink : Theme.Clear).Bordered(isOnNow ? Theme.Ink : Theme.Border, 1.5);
            mark.Visibility = isOnNow ? Visibility.Visible : Visibility.Hidden;
        });
    }

    /// <summary>A number with a minus and a plus button.</summary>
    public static FrameworkElement SizeControl(
        string name, Bound<double> size, double smallest, double largest, double step = 0.5, string unit = "")
    {
        void Change(double amount) => size.Value = Math.Clamp(size.Value + amount, smallest, largest);
        Button minus = Buttons.Quiet(Ui.Icon("minus", 12, 1.8), () => Change(-step))
            .Named($"Smaller {name}").EnabledWhen(() => size.Value > smallest).Margin(2, 0);
        Button plus = Buttons.Quiet(Ui.Icon("plus", 12, 1.8), () => Change(step))
            .Named($"Larger {name}").EnabledWhen(() => size.Value < largest).Margin(2, 0);
        TextBlock number = Ui.Text("").Sized(width: 48);
        number.TextAlignment = TextAlignment.Center;
        number.Watch(shown => shown.Text = size.Value.ToString("0.##", CultureInfo.CurrentCulture) + unit);
        return Ui.Box(Ui.Row(0, minus, number, plus), Layout.RowCorner).Bordered().Sized(height: 34).Named(name);
    }

    /// <summary>Turns while the app is busy.</summary>
    public static FrameworkElement Spinner(double size = 14)
    {
        const double thickness = 1.6;
        const double secondsPerTurn = 0.9;
        double radius = (size - thickness) / 2;
        double middle = size / 2;
        // An open circle that starts at the top and goes 252 degrees around.
        const double endAngle = 0.7 * 2 * Math.PI;
        var end = new Point(middle + radius * Math.Sin(endAngle), middle - radius * Math.Cos(endAngle));
        var arc = new ArcSegment(end, new Size(radius, radius), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true);
        var figure = new PathFigure(new Point(middle, middle - radius), [arc], closed: false);
        var turn = new RotateTransform(0, middle, middle);
        System.Windows.Shapes.Path spinner = new System.Windows.Shapes.Path
        {
            Data = new PathGeometry([figure]), Width = size, Height = size,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = turn,
            VerticalAlignment = VerticalAlignment.Center
        }.Stroke(Theme.Soft, thickness).Named("Working");
        var animation = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(secondsPerTurn))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(animation, 30);
        spinner.IsVisibleChanged += (_, _) =>
            turn.BeginAnimation(RotateTransform.AngleProperty, spinner.IsVisible ? animation : null);
        return spinner;
    }

    /// <summary>Lets a view fade in and move up a little when it first appears. Without animation, it is there right away.</summary>
    public static T Entrance<T>(this T view, bool isAnimated, double delaySeconds = 0) where T : FrameworkElement
    {
        const double durationSeconds = 0.35;
        const double startOffset = 8;
        // The user can turn off animations in the settings of Windows.
        if (!isAnimated || !SystemParameters.ClientAreaAnimation)
        {
            return view;
        }
        var place = new TranslateTransform(0, startOffset);
        view.RenderTransform = place;
        view.Opacity = 0;
        bool hasStarted = false;
        view.Loaded += (_, _) =>
        {
            if (hasStarted)
            {
                return;
            }
            hasStarted = true;
            DoubleAnimation Animate(double end) => new(end, TimeSpan.FromSeconds(durationSeconds))
            {
                BeginTime = TimeSpan.FromSeconds(delaySeconds), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            view.BeginAnimation(UIElement.OpacityProperty, Animate(1));
            place.BeginAnimation(TranslateTransform.YProperty, Animate(0));
        };
        return view;
    }
}

using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Shapes;

namespace Crosscode;

/// <summary>
/// Short names for making views in code. Each of the methods at the bottom changes a view and
/// returns it, so that a view reads from top to bottom like this:
///
///     Ui.Row(8,
///         Ui.Icon("folder", 13),
///         Ui.Text("Projects").Weight(FontWeights.Medium).Shrinks())
///         .Padding(12, 6)
/// </summary>
public static class Ui
{
    public const double NormalTextSize = 13.5;

    // MARK: Making views

    /// <summary>Views next to each other, in the middle of the row's height. Null entries are left out.</summary>
    public static Stack Row(double spacing, params UIElement?[] views)
    {
        var row = new Stack { IsRow = true, Spacing = spacing };
        foreach (UIElement? view in views)
        {
            if (view is null)
            {
                continue;
            }
            bool hasOwnPlace = view.ReadLocalValue(FrameworkElement.VerticalAlignmentProperty) != DependencyProperty.UnsetValue;
            if (view is FrameworkElement element && !hasOwnPlace)
            {
                element.VerticalAlignment = VerticalAlignment.Center;
            }
            row.Children.Add(view);
        }
        return row;
    }

    /// <summary>Views below each other, each as wide as the column. Null entries are left out.</summary>
    public static Stack Column(double spacing, params UIElement?[] views)
    {
        var column = new Stack { Spacing = spacing };
        foreach (UIElement? view in views)
        {
            if (view is not null)
            {
                column.Children.Add(view);
            }
        }
        return column;
    }

    /// <summary>Views on top of each other. The last one is in front.</summary>
    public static Grid Layers(params UIElement?[] views)
    {
        var layers = new Grid();
        foreach (UIElement? view in views)
        {
            if (view is not null)
            {
                layers.Children.Add(view);
            }
        }
        return layers;
    }

    /// <summary>One line of text that ends in dots when there is not enough room.</summary>
    public static TextBlock Text(string text, double size = NormalTextSize, ThemeColor? color = null)
    {
        var view = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        return color is null ? view : view.Foreground(color);
    }

    /// <summary>Text that goes on in the next line.</summary>
    public static TextBlock Paragraph(string text, double size = NormalTextSize, ThemeColor? color = null)
    {
        TextBlock view = Text(text, size, color);
        view.TextWrapping = TextWrapping.Wrap;
        view.TextTrimming = TextTrimming.None;
        view.LineHeight = Math.Round(size * 1.45);
        return view;
    }

    public static TextBlock CodeText(string text, double size = 12.5, ThemeColor? color = null)
    {
        return Text(text, size, color).UsingCodeFont();
    }

    /// <summary>One of the pictures in Icons.cs.</summary>
    public static Icon Icon(string name, double size = 14, double thickness = 1.5)
    {
        return new Icon { Name = name, Width = size, Height = size, Thickness = thickness };
    }

    /// <summary>Takes the space that is left in a row or column.</summary>
    public static FrameworkElement Spacer() => new FrameworkElement().Grows();

    public static Rectangle HorizontalLine(ThemeColor? color = null)
    {
        var line = new Rectangle { Height = 1, SnapsToDevicePixels = true };
        line.SetResourceReference(Shape.FillProperty, Theme.ResourceKey(color ?? Theme.Line));
        return line;
    }

    public static Rectangle VerticalLine()
    {
        var line = new Rectangle { Width = 1, SnapsToDevicePixels = true };
        line.SetResourceReference(Shape.FillProperty, Theme.ResourceKey(Theme.Line));
        return line;
    }

    /// <summary>A box around a view, with round corners.</summary>
    public static Border Box(UIElement? content, double cornerRadius = 0) => new()
    {
        Child = content, CornerRadius = new CornerRadius(cornerRadius), SnapsToDevicePixels = true
    };

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false
    };

    // MARK: Changing views

    public static T Grows<T>(this T view) where T : UIElement
    {
        view.SetValue(Stack.GrowsProperty, true);
        return view;
    }

    public static T Shrinks<T>(this T view) where T : UIElement
    {
        view.SetValue(Stack.ShrinksProperty, true);
        return view;
    }

    public static T Foreground<T>(this T view, ThemeColor color) where T : FrameworkElement
    {
        view.SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(color));
        return view;
    }

    public static Border Background(this Border box, ThemeColor color)
    {
        box.SetResourceReference(Border.BackgroundProperty, Theme.ResourceKey(color));
        return box;
    }

    public static T Background<T>(this T panel, ThemeColor color) where T : Panel
    {
        panel.SetResourceReference(Panel.BackgroundProperty, Theme.ResourceKey(color));
        return panel;
    }

    public static Border Bordered(this Border box, ThemeColor? color = null, double thickness = 1)
    {
        box.BorderThickness = new Thickness(thickness);
        box.SetResourceReference(Border.BorderBrushProperty, Theme.ResourceKey(color ?? Theme.Border));
        return box;
    }

    public static T Fill<T>(this T shape, ThemeColor color) where T : Shape
    {
        shape.SetResourceReference(Shape.FillProperty, Theme.ResourceKey(color));
        return shape;
    }

    public static T Stroke<T>(this T shape, ThemeColor color, double thickness) where T : Shape
    {
        shape.StrokeThickness = thickness;
        shape.SetResourceReference(Shape.StrokeProperty, Theme.ResourceKey(color));
        return shape;
    }

    public static TextBlock Weight(this TextBlock text, FontWeight weight)
    {
        text.FontWeight = weight;
        return text;
    }

    public static TextBlock Selectable(this TextBlock text)
    {
        TextSelection.Enable(text);
        return text;
    }

    public static T UsingCodeFont<T>(this T view) where T : FrameworkElement
    {
        view.SetValue(TextElement.FontFamilyProperty, Theme.CodeFont);
        // Code fonts can join characters, so ":=" looks like one symbol.
        // Turn that off, because a reviewer must see the exact characters.
        view.SetValue(Typography.ContextualAlternatesProperty, false);
        view.SetValue(Typography.StandardLigaturesProperty, false);
        return view;
    }

    /// <summary>Space outside the view. This is also how to get space inside a row or column.</summary>
    public static T Margin<T>(this T view, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        view.Margin = new Thickness(left, top, right, bottom);
        return view;
    }

    public static T Margin<T>(this T view, double horizontal, double vertical) where T : FrameworkElement
    {
        return view.Margin(horizontal, vertical, horizontal, vertical);
    }

    /// <summary>Space inside a box.</summary>
    public static Border Padding(this Border box, double left, double top, double right, double bottom)
    {
        box.Padding = new Thickness(left, top, right, bottom);
        return box;
    }

    public static Border Padding(this Border box, double horizontal, double vertical)
    {
        return box.Padding(horizontal, vertical, horizontal, vertical);
    }

    public static T Sized<T>(this T view, double? width = null, double? height = null) where T : FrameworkElement
    {
        view.Width = width ?? double.NaN;
        view.Height = height ?? double.NaN;
        return view;
    }

    public static T MaxWidth<T>(this T view, double width) where T : FrameworkElement
    {
        view.MaxWidth = width;
        return view;
    }

    public static T MaxHeight<T>(this T view, double height) where T : FrameworkElement
    {
        view.MaxHeight = height;
        return view;
    }

    public static T MinWidth<T>(this T view, double width) where T : FrameworkElement
    {
        view.MinWidth = width;
        return view;
    }

    public static T MinHeight<T>(this T view, double height) where T : FrameworkElement
    {
        view.MinHeight = height;
        return view;
    }

    public static T Align<T>(this T view, HorizontalAlignment? horizontal = null, VerticalAlignment? vertical = null)
        where T : FrameworkElement
    {
        if (horizontal is not null)
        {
            view.HorizontalAlignment = horizontal.Value;
        }
        if (vertical is not null)
        {
            view.VerticalAlignment = vertical.Value;
        }
        return view;
    }

    /// <summary>The name that a screen reader says.</summary>
    public static T Named<T>(this T view, string name) where T : DependencyObject
    {
        AutomationProperties.SetName(view, name);
        return view;
    }

    /// <summary>Shows the view only while the condition is true. It takes no space otherwise.</summary>
    public static T ShownWhen<T>(this T view, Func<bool> condition) where T : FrameworkElement
    {
        return view.Watch(shown => shown.Visibility = condition() ? Visibility.Visible : Visibility.Collapsed);
    }

    /// <summary>Lets clicks through to what is behind the view.</summary>
    public static T IgnoringClicks<T>(this T view) where T : UIElement
    {
        view.IsHitTestVisible = false;
        return view;
    }

    /// <summary>
    /// Keeps the state in step with whether the pointer is over the view. The view needs
    /// a background to notice the pointer everywhere, and Theme.Clear is enough.
    /// </summary>
    public static T TrackHover<T>(this T view, State<bool> isHovered) where T : UIElement
    {
        view.MouseEnter += (_, _) => isHovered.Value = true;
        view.MouseLeave += (_, _) => isHovered.Value = false;
        return view;
    }
}

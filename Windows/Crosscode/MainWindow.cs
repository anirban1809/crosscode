using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace Crosscode;

/// <summary>The only window of the app, with its frame, its keyboard shortcuts and its zoom.</summary>
public sealed class MainWindow : Window
{
    private static readonly Size StandardSize = new(1440, 900);

    private bool mayCloseWithUnsavedSkills;
    private bool mayCloseWithUnsavedCode;

    public MainWindow()
    {
        Title = "Crosscode";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app-icon.png"));
        FontFamily = Theme.TextFont;
        FontSize = Ui.NormalTextSize;
        UseLayoutRounding = true;
        SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(Theme.Ink));
        SetResourceReference(BackgroundProperty, Theme.ResourceKey(Theme.Window));
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        PutInPlace();
        Content = MakeContent();
        AppCommands.AddShortcuts(this);
        App.Overlays.StartListening(this);

        Activated += (_, _) => UpdateFromDisk();
        // The user may go on with the same file in another app.
        Deactivated += (_, _) => App.Model.Code.Save();
        Closing += (_, closing) => closing.Cancel = !CanClose();
    }

    private FrameworkElement MakeContent()
    {
        // The content is laid out for a window of normal size, and then scaled to fill the real one.
        var scale = new ScaleTransform();
        Grid zoomed = Ui.Layers(new MainView(), App.Overlays.Layer);
        zoomed.LayoutTransform = scale;
        zoomed.Watch(_ =>
        {
            scale.ScaleX = Zoom.Scale;
            scale.ScaleY = Zoom.Scale;
            Rect screen = SystemParameters.WorkArea;
            MinWidth = Math.Min(Layout.SmallestWindow.Width * Zoom.Scale, screen.Width);
            MinHeight = Math.Min(Layout.SmallestWindow.Height * Zoom.Scale, screen.Height);
        });

        var isMaximizeHovered = new State<bool>(false);
        Button minimize = WindowButton("M5,12 H19", "Minimize", () => WindowState = WindowState.Minimized);
        Button maximize = WindowButton("M6,6 H18 V18 H6 Z", "Maximize", () => WindowFrame.ToggleMaximized(this));
        Button close = WindowButton("M6,6 L18,18 M18,6 L6,18", "Close", Close, isClose: true);
        maximize.Watch(button => ((Border)button.Content).Background(isMaximizeHovered.Value ? Theme.Hover : Theme.Clear));
        WindowFrame.Use(this, maximize, isMaximizeHovered);
        StackPanel windowButtons = new()
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Children = { minimize, maximize, close }
        };

        Grid all = Ui.Layers(zoomed, windowButtons);
        // Windows makes a maximized window a little larger than the screen, so its edges must stay empty.
        StateChanged += (_, _) =>
        {
            bool isMaximized = WindowState == WindowState.Maximized;
            all.Margin = isMaximized ? SystemParameters.WindowResizeBorderThickness : default;
            string restoreShape = "M5,8.5 H15.5 V19 H5 Z M8.5,8.5 V5 H19 V15.5 H15.5";
            SetShape(maximize, isMaximized ? restoreShape : "M6,6 H18 V18 H6 Z");
            maximize.Named(isMaximized ? "Restore" : "Maximize");
        };
        return all;
    }

    private static Button WindowButton(string shape, string name, Action action, bool isClose = false)
    {
        const double shapeSize = 24;
        var picture = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(shape), Width = shapeSize, Height = shapeSize,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            LayoutTransform = new ScaleTransform(0.72, 0.72)
        }.Stroke(Theme.Ink, 1.3);
        Border area = Ui.Box(picture).Background(Theme.Clear)
            .Sized(Layout.WindowButtonsWidth / 3, Layout.WindowButtonsHeight);
        area.MouseEnter += (_, _) =>
        {
            if (isClose)
            {
                // The red that Windows uses for every Close button.
                area.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
                picture.Stroke = Brushes.White;
            }
            else
            {
                area.Background(Theme.Hover);
            }
        };
        area.MouseLeave += (_, _) =>
        {
            area.Background(Theme.Clear);
            picture.Stroke(Theme.Ink, 1.3);
        };
        Button button = Buttons.Plain(area, action).Named(name);
        // Other apps on Windows also leave these out when the user moves with the Tab key.
        button.IsTabStop = false;
        return button;
    }

    private static void SetShape(Button button, string shape)
    {
        var picture = (System.Windows.Shapes.Path)((Border)button.Content).Child;
        picture.Data = Geometry.Parse(shape);
    }

    // MARK: Place on the screen

    private void PutInPlace()
    {
        Width = Math.Min(StandardSize.Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(StandardSize.Height, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (AppSettings.WindowPlace is not { } place || !IsOnScreen(place))
        {
            return;
        }
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = place.Left;
        Top = place.Top;
        Width = place.Width;
        Height = place.Height;
        if (place.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>The screen where the window was may not be connected any more.</summary>
    private static bool IsOnScreen(WindowPlace place)
    {
        const double smallestVisiblePart = 100;
        var screens = new Rect(
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Rect visiblePart = Rect.Intersect(screens, new Rect(place.Left, place.Top, place.Width, place.Height));
        return !visiblePart.IsEmpty && visiblePart.Width > smallestVisiblePart && visiblePart.Height > smallestVisiblePart;
    }

    private void RememberPlace()
    {
        Rect place = RestoreBounds;
        if (!place.IsEmpty)
        {
            AppSettings.WindowPlace = new WindowPlace(
                place.Left, place.Top, place.Width, place.Height, WindowState == WindowState.Maximized);
        }
    }

    // MARK: Coming back and closing

    /// <summary>The user may have edited files in another app.</summary>
    private static void UpdateFromDisk()
    {
        AppModel model = App.Model;
        model.ReloadFiles();
        model.ReloadCode();
        model.SkillBrowser.ReloadDocument();
        model.ReloadPluginPreview();
        WindowThread.Start(() => model.ReloadBranches());
    }

    /// <summary>Asks what to do with edits that are not saved. The answer closes the window again.</summary>
    private bool CanClose()
    {
        AppModel model = App.Model;
        if (model.SkillBrowser.HasUnsavedEdits && !mayCloseWithUnsavedSkills)
        {
            App.Overlays.Question = new Question
            {
                Title = "You have unsaved edits in your skills",
                ConfirmTitle = "Save",
                OnConfirm = _ => SaveSkillsAndClose(),
                OtherChoice = new OtherChoice("Quit without saving", () =>
                {
                    mayCloseWithUnsavedSkills = true;
                    Close();
                })
            };
            return false;
        }
        if (!mayCloseWithUnsavedCode && !model.Code.Save())
        {
            App.Overlays.Question = new Question
            {
                Title = "Your edits are not saved",
                Message = model.Code.SaveProblem ?? "",
                ConfirmTitle = "Save my version",
                OnConfirm = _ =>
                {
                    if (model.Code.Save(replacesOtherVersion: true))
                    {
                        Close();
                    }
                },
                OtherChoice = new OtherChoice("Quit without saving", () =>
                {
                    mayCloseWithUnsavedCode = true;
                    Close();
                })
            };
            return false;
        }
        RememberPlace();
        return true;
    }

    private void SaveSkillsAndClose()
    {
        try
        {
            App.Model.SkillBrowser.SaveAll();
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            App.Model.ErrorMessage = error.Message;
            return;
        }
        Close();
    }
}

using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Crosscode;

/// <summary>
/// Saves a picture of the app's own window, filled with sample data:
///
///     Crosscode.exe --screenshot C:\path\to\file.png --scene steps --set appearance=dark
///
/// Add `--terminal right` or `--terminal below` to also show the terminal there, and `--small` for
/// the smallest window. Add `--set colorScheme=nord` for another color scheme.
/// See screenshots.ps1, which takes all of them.
/// </summary>
public sealed class Screenshot
{
    private static readonly Size StandardSize = new(1440, 900);
    /// <summary>Screens show two pixels or more for each unit of size, so the picture looks sharp there.</summary>
    private const double PixelsPerUnit = 2;
    private const double StandardDotsPerInch = 96;

    private readonly string file;
    private readonly SampleDataScene scene;
    private readonly Size size;
    /// <summary>Null means that the terminal stays hidden.</summary>
    private readonly TerminalPlace? terminalPlace;

    private Screenshot(string file, SampleDataScene scene, Size size, TerminalPlace? terminalPlace)
    {
        this.file = file;
        this.scene = scene;
        this.size = size;
        this.terminalPlace = terminalPlace;
    }

    /// <summary>Null when the app was started in the normal way.</summary>
    public static Screenshot? Requested()
    {
        if (ValueAfter("--screenshot") is not { } path)
        {
            return null;
        }
        bool isKnownScene = Enum.TryParse(ValueAfter("--scene"), ignoreCase: true, out SampleDataScene scene);
        bool hasTerminal = Enum.TryParse(ValueAfter("--terminal"), ignoreCase: true, out TerminalPlace place);
        bool isSmall = Environment.GetCommandLineArgs().Contains("--small");
        // After this, the settings of the user are not saved again when the app closes.
        AppSettings.UseForThisLaunch(nameof(AppSettings.TerminalPlace), place.ToString());
        return new Screenshot(
            path, isKnownScene ? scene : SampleDataScene.Chat, isSmall ? Layout.SmallestWindow : StandardSize,
            hasTerminal ? place : null);
    }

    private static string? ValueAfter(string name)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(arguments, name);
        bool hasValue = index >= 0 && index + 1 < arguments.Length;
        return hasValue ? arguments[index + 1] : null;
    }

    /// <summary>Shows the window, saves the picture, and closes the app. The exit code is 1 when it fails.</summary>
    public void Take(MainWindow window)
    {
        WindowThread.Start(async () =>
        {
            int exitCode = 0;
            try
            {
                await TakePicture(window);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Screenshot failed: {error.Message}");
                exitCode = 1;
            }
            SampleData.RemoveFiles();
            Application.Current.Shutdown(exitCode);
        });
    }

    private async Task TakePicture(MainWindow window)
    {
        AppModel model = App.Model;
        // The pictures show the short version of the usage in the sidebar.
        AppSettings.ShowsEachAgent = false;
        // Before the terminal moves, because it only remembers its place for real sessions.
        model.Terminals.SampleOutput = SampleData.TerminalOutput;
        SampleData.Fill(model, scene);
        if (terminalPlace is { } place)
        {
            model.Terminals.Move(place);
        }
        FrameworkElement content = Show(window);

        // The views need some time to appear, before a menu can open next to its button.
        await WaitUntilIdle(TimeSpan.FromSeconds(1));
        OpenWhatIsOnTop(model);
        // Plugins run in a program of their own, which needs time to start.
        await WaitUntilIdle(TimeSpan.FromSeconds(2));
        // Otherwise the picture could show the blinking line in the message box.
        Keyboard.ClearFocus();
        await WaitUntilIdle(TimeSpan.FromMilliseconds(300));
        if (model.ErrorMessage is { } problem)
        {
            // No scene shows an error on purpose, and this one would cover the rest of the window.
            throw new CrosscodeError(problem);
        }
        Save(content);
    }

    /// <summary>
    /// Shows the window outside the screen. Its content gets the full size of the picture,
    /// also when the screen of this computer is smaller than that.
    /// </summary>
    private FrameworkElement Show(MainWindow window)
    {
        const double placeOutsideScreen = -10_000;
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        content.Width = size.Width;
        content.Height = size.Height;
        // A canvas is the one panel that does not cut off what is larger than itself.
        window.Content = new Canvas { Children = { content } };

        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = placeOutsideScreen;
        window.Top = placeOutsideScreen;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        return content;
    }

    private static async Task WaitUntilIdle(TimeSpan smallestTime)
    {
        await Task.Delay(smallestTime);
        // This has the lowest priority, so layout and drawing are done when it runs.
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Opens the menu, question or dialog of the scene.</summary>
    private void OpenWhatIsOnTop(AppModel model)
    {
        switch (scene)
        {
            case SampleDataScene.Models or SampleDataScene.OpenRouter:
                App.Overlays.OpenByName(ModelButton.MenuName);
                break;
            case SampleDataScene.WorkPlace:
                App.Overlays.OpenByName(WorkPlaceMenu.MenuName);
                break;
            case SampleDataScene.Branches:
                App.Overlays.OpenByName(BranchMenu.MenuName);
                break;
            case SampleDataScene.Context:
                App.Overlays.OpenByName(ContextMeter.MenuName);
                break;
            case SampleDataScene.Effort:
                App.Overlays.OpenByName(EffortMenu.MenuName);
                break;
            case SampleDataScene.Permissions:
                App.Overlays.OpenByName(PermissionMenu.MenuName);
                break;
            case SampleDataScene.AddMenu:
                App.Overlays.OpenByName(Composer.AddMenuName);
                break;
            case SampleDataScene.Rewind:
                App.Overlays.Question = SampleData.RewindQuestionFor(model);
                break;
            case SampleDataScene.PluginInstall when model.Plugins.Preview.Package is { } package:
                model.Plugins.Installation = new PluginBrowserInstallation(package);
                break;
            case SampleDataScene.Commands when model.SelectedSession is { } session:
                model.Drafts[session.Id] = "/";
                break;
            case SampleDataScene.PluginMentions when model.SelectedSession is { } session:
                model.Drafts[session.Id] = "@";
                break;
        }
    }

    private void Save(FrameworkElement content)
    {
        var bitmap = new RenderTargetBitmap(
            (int)(size.Width * PixelsPerUnit), (int)(size.Height * PixelsPerUnit),
            StandardDotsPerInch * PixelsPerUnit, StandardDotsPerInch * PixelsPerUnit, PixelFormats.Pbgra32);

        // The background belongs to the window, and only its content is drawn below.
        var background = new DrawingVisual();
        using (DrawingContext drawing = background.RenderOpen())
        {
            drawing.DrawRectangle(Theme.Brush(Theme.Window), pen: null, new Rect(size));
        }
        bitmap.Render(background);
        bitmap.Render(content);

        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using FileStream stream = File.Create(file);
        encoder.Save(stream);
    }
}

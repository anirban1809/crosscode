using System.Windows.Threading;

namespace Crosscode;

/// <summary>Starts the app and holds the objects that all views share.</summary>
public sealed class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static Overlays Overlays { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs start)
    {
        base.OnStartup(start);
        DispatcherUnhandledException += ShowUnexpectedError;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Styles/Styles.xaml")
        });
        Theme.Start();
        DraftImage.PictureConverter = new PictureConverter();
        Overlays = new Overlays();
        Model = new AppModel();

        var window = new MainWindow();
        MainWindow = window;
#if DEBUG
        if (Screenshot.Requested() is { } screenshot)
        {
            screenshot.Take(window);
            return;
        }
#endif
        window.Show();
        Model.Start();
    }

    /// <summary>A mistake in the app must not close it, because the user would lose what they typed.</summary>
    private static void ShowUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs problem)
    {
        if (Model is null)
        {
            return;
        }
        problem.Handled = true;
        Model.ErrorMessage = $"Something unexpected went wrong in Crosscode. You can go on working.\n\n{problem.Exception.Message}";
        System.Diagnostics.Debug.WriteLine(problem.Exception);
    }

    protected override void OnExit(ExitEventArgs exit)
    {
        // Without this, agents would keep working after Crosscode closes.
        Model?.StopEverything();
        AppSettings.SaveNow();
        base.OnExit(exit);
    }
}

/// <summary>A part of the window. It makes its content in its constructor, and that content updates itself.</summary>
public abstract class View : Decorator
{
}

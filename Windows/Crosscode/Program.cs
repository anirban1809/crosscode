namespace Crosscode;

/// <summary>The first thing that runs.</summary>
public static class Program
{
    private const string SettingOption = "--set";

    [STAThread]
    public static void Main(string[] arguments)
    {
        // The app starts itself a second time for each open plugin. That copy has no window.
        if (arguments.Contains(PluginHelper.Argument))
        {
            PluginHelper.Run();
            return;
        }
        for (int i = 0; i + 1 < arguments.Length; i++)
        {
            string[] parts = arguments[i + 1].Split('=', 2);
            if (arguments[i] == SettingOption && parts.Length == 2)
            {
                // Example: --set appearance=dark
                AppSettings.UseForThisLaunch(parts[0], parts[1]);
            }
        }
        var app = new App();
        app.Run();
    }
}

namespace Crosscode;

/// <summary>Shows what a plugin may do, and asks whether to install it.</summary>
public sealed class InstallPluginView : View
{
    private static AppModel Model => App.Model;

    private readonly PluginPackage package;
    private readonly PluginVersion? earlierVersion;
    private readonly bool isUpdate;
    private readonly State<string> note = new("");

    public InstallPluginView(PluginBrowserInstallation installation)
    {
        const double tallestList = 420;
        package = installation.Package;
        earlierVersion = installation.EarlierVersion;
        // An installed plugin with the same id may have been added or removed outside the app.
        Model.ReloadPlugins();
        isUpdate = Model.InstalledPlugin(package.Manifest.Id) is not null;

        TextBlock? explanation = null;
        if (FindExplanation() is { } text)
        {
            explanation = Ui.Paragraph(text, color: Theme.Soft);
        }
        FrameworkElement? noteField = null;
        if (isUpdate && earlierVersion is null)
        {
            noteField = Inputs.Field("What changed", "What changed? You can leave this empty", note.Bind());
        }
        // A plugin with many commands must not push the buttons off the screen.
        ScrollViewer permissions = Ui.Scroll(new PluginPermissionList(package)).MaxHeight(tallestList);
        Child = Pages.Sheet(
            FindTitle(),
            Ui.Column(22, explanation, noteField, permissions),
            Ui.Spacer(),
            Buttons.Main("Cancel", () => Model.Plugins.Installation = null).PressedByEscape(),
            Buttons.Main(FindConfirmTitle(), () => Model.Install(package, FindNote()), isPrimary: true)
                .PressedByReturn());
    }

    private string FindTitle()
    {
        string name = package.Manifest.Name;
        if (earlierVersion is not null)
        {
            return $"Go back to {earlierVersion.NameInSentence} of \"{name}\"?";
        }
        return isUpdate ? $"Update \"{name}\"?" : $"Install \"{name}\"?";
    }

    private string FindConfirmTitle()
    {
        if (earlierVersion is not null)
        {
            return "Go back";
        }
        return isUpdate ? "Update" : "Install";
    }

    /// <summary>Goes with the version, so that the user can tell the versions apart later.</summary>
    private string FindNote()
    {
        return earlierVersion is null ? note.Value : $"Went back to {earlierVersion.NameInSentence}";
    }

    /// <summary>Null when there is nothing to explain.</summary>
    private string? FindExplanation()
    {
        if (earlierVersion is not null)
        {
            return "What the plugin saved stays, and so do its other versions. Its draft does not change.";
        }
        if (!isUpdate)
        {
            return null;
        }
        const string explanation = "This takes the place of the version that you have. What it saved stays.";
        string? newNumber = package.Manifest.PluginVersion;
        string? currentNumber = Model.InstalledPlugin(package.Manifest.Id)?.Package?.Manifest.PluginVersion;
        if (newNumber is null || currentNumber is null)
        {
            return explanation;
        }
        if (newNumber == currentNumber)
        {
            return $"{explanation} Both have the version number {newNumber}.";
        }
        return $"{explanation} You have version {currentNumber}, and this is version {newNumber}.";
    }
}

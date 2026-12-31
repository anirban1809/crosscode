using System.Runtime.InteropServices;

namespace Crosscode;

/// <summary>Shows the exact install command, and runs it only after the user agrees.</summary>
public sealed class InstallView : View
{
    private static AppModel Model => App.Model;

    public InstallView()
    {
        Child = Dynamic.Show(ShownPhase, _ => Model.Installation is { } installation ? MakeSheet(installation) : null);
    }

    /// <summary>
    /// While the installer runs, only the line that it said last changes, and the dialog can stay.
    /// Null right before the dialog closes.
    /// </summary>
    private static object? ShownPhase()
    {
        InstallationPhase? phase = Model.Installation?.Phase;
        return phase is InstallationPhase.Running ? typeof(InstallationPhase.Running) : phase;
    }

    private static FrameworkElement MakeSheet(Installation installation)
    {
        InstallRecipe recipe = installation.Recipe;
        List<UIElement?> bottomRow =
        [
            Buttons.TextLink("Official instructions", () => WebPage.Open(recipe.InstructionsPage), 13),
            Ui.Spacer()
        ];
        bottomRow.AddRange(MakeButtons(installation));
        return Pages.Sheet(TitleOf(installation), MakeContent(installation), [.. bottomRow]);
    }

    // MARK: Texts

    private static string TitleOf(Installation installation)
    {
        string name = installation.Recipe.Target.Name;
        return installation.Phase switch
        {
            InstallationPhase.Asking => $"Install {name}?",
            InstallationPhase.NeedsProgram needed => $"Install {needed.Program.Name} first",
            InstallationPhase.Running => $"Installing {name}",
            InstallationPhase.Finished => $"{name} is installed",
            _ => $"{name} was not installed"
        };
    }

    /// <summary>What the command does to this computer.</summary>
    private static string EffectOf(InstallTarget target)
    {
        if (target is not InstallTarget.LanguageServer server)
        {
            return "It downloads the program into your user folder and may add that folder to your search path. "
                + "It doesn't need an administrator password.";
        }
        // These come with an installer of their own, which can put files outside the user's folder.
        bool usesWindowsInstaller = server.Kind.Installation.NeededProgram.Program == "winget";
        if (usesWindowsInstaller)
        {
            return "It downloads the program from the internet. Windows may ask you to allow the installation.";
        }
        return "It downloads the program from the internet. It doesn't need an administrator password.";
    }

    // MARK: Content

    private static UIElement MakeContent(Installation installation)
    {
        InstallRecipe recipe = installation.Recipe;
        switch (installation.Phase)
        {
            case InstallationPhase.Asking:
                return Ui.Column(22,
                    Ui.Paragraph("Crosscode will run this install command in PowerShell:"),
                    new CommandText(recipe.Command),
                    Ui.Paragraph(EffectOf(recipe.Target), color: Theme.Soft));
            case InstallationPhase.NeedsProgram needed:
                string program = needed.Program.Name;
                return Ui.Paragraph(
                    $"The {recipe.Target.Name} is installed with {program}, which is not on this computer. "
                    + $"Install {program} from its website, then try again.");
            case InstallationPhase.Running:
                return MakeProgress();
            case InstallationPhase.Failed failed:
                return Ui.Scroll(Ui.Paragraph(failed.Reason).Selectable()).MaxHeight(140);
            default:
                return Ui.Paragraph(recipe.Target is InstallTarget.Harness
                    ? "If you haven't used it on this computer before, sign in first."
                    : "Crosscode is starting it for the open file. The first time can take a moment.");
        }
    }

    private static Stack MakeProgress()
    {
        const int mostLines = 2;
        TextBlock lastLine = Ui.Paragraph("", color: Theme.Soft);
        lastLine.TextTrimming = TextTrimming.CharacterEllipsis;
        lastLine.MaxHeight = lastLine.LineHeight * mostLines;
        lastLine.Watch(text =>
        {
            if (Model.Installation?.Phase is InstallationPhase.Running running)
            {
                text.Text = running.Line;
            }
        });
        return Ui.Row(10, Inputs.Spinner(), lastLine.Grows());
    }

    // MARK: Buttons

    private static List<Button> MakeButtons(Installation installation)
    {
        switch (installation.Phase)
        {
            case InstallationPhase.Asking:
                return
                [
                    Buttons.Main("Cancel", Model.CloseInstallation).PressedByEscape(),
                    Buttons.Main("Install", Model.ConfirmInstallation, isPrimary: true)
                ];
            case InstallationPhase.NeedsProgram needed:
                return
                [
                    Buttons.Main("Close", Model.CloseInstallation).PressedByEscape(),
                    Buttons.Main("Open website", () => WebPage.Open(needed.Program.Page), isPrimary: true)
                ];
            case InstallationPhase.Running:
                return [Buttons.Main("Stop", Model.CloseInstallation)];
            case InstallationPhase.Failed:
                return
                [
                    Buttons.Main("Close", Model.CloseInstallation).PressedByEscape(),
                    Buttons.Main("Try again", Model.ConfirmInstallation, isPrimary: true)
                ];
            default:
                return MakeFinishedButtons(installation.Recipe.Target);
        }
    }

    private static List<Button> MakeFinishedButtons(InstallTarget target)
    {
        List<Button> buttons = [];
        if (target is InstallTarget.Harness harness)
        {
            buttons.Add(Buttons.Main("Sign in", () =>
            {
                CloseFinishedInstallation(target);
                Model.SignIn(harness.Kind);
            }));
        }
        buttons.Add(Buttons.Main("Done", () => CloseFinishedInstallation(target), isPrimary: true).PressedByReturn());
        return buttons;
    }

    private static void CloseFinishedInstallation(InstallTarget target)
    {
        Model.CloseInstallation();
        if (target is InstallTarget.Harness)
        {
            Model.RefreshHarnesses();
        }
    }
}

/// <summary>A command with a button that copies it.</summary>
public sealed class CommandText : View
{
    public CommandText(string command)
    {
        TextBlock text = Ui.Paragraph(command, 12.5).UsingCodeFont().Selectable();
        Button copyButton = Buttons.Plain(Ui.Icon("doc.on.doc", 17).Foreground(Theme.Soft), () => Copy(command))
            .Named("Copy command").Tip("Copy");
        Child = Ui.Box(Ui.Row(10, text.Grows(), copyButton), 8).Background(Theme.CodeBlock).Padding(12, 12);
    }

    private static void Copy(string command)
    {
        try
        {
            Clipboard.SetText(command);
        }
        catch (ExternalException)
        {
            App.Model.ErrorMessage = "Another app is using the clipboard right now. Try to copy the command again.";
        }
    }
}

/// <summary>Opens pages in the user's browser.</summary>
internal static class WebPage
{
    public static void Open(Uri page)
    {
        // Windows would start a program for some other kinds of addresses.
        if (page.Scheme != Uri.UriSchemeHttps && page.Scheme != Uri.UriSchemeHttp)
        {
            return;
        }
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true };
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            App.Model.ErrorMessage = $"Windows could not open your browser. The address is:\n\n{page.AbsoluteUri}";
        }
    }
}

namespace Crosscode;

/// <summary>Everything in the window: the sidebar, the page that is open, and any dialog over them.</summary>
public sealed class MainView : View
{
    private static AppModel Model => App.Model;

    public MainView()
    {
        var windowWidth = new State<double>(0);
        var sidebarWidth = new Bound<double>(() => AppSettings.SidebarWidth, value => AppSettings.SidebarWidth = value);

        SidebarView sidebar = new();
        sidebar.Watch(view => view.Width = Math.Min(
            sidebarWidth.Value, Math.Max(windowWidth.Value * Layout.LargestSidebarShare, Layout.SmallestSidebarWidth)));
        Stack parts = Ui.Row(0,
            sidebar.Align(vertical: VerticalAlignment.Stretch),
            new ResizableLine(
                ResizedSide.Left, sidebarWidth, () => (Layout.SmallestSidebarWidth, Layout.LargestSidebarWidth))
                .Align(vertical: VerticalAlignment.Stretch),
            MakePage().Align(vertical: VerticalAlignment.Stretch).Grows());
        // Also keeps the Return and Escape keys for the dialog.
        parts.Watch(view => view.IsEnabled = !IsShowingDialog);
        parts.SizeChanged += (_, change) => windowWidth.Value = change.NewSize.Width;

        Child = Ui.Layers(
            Pages.TintedBackground(Theme.Window, isGlowAtTopRight: true),
            parts,
            Dynamic.Show(FindDialog, MakeDialog));

        this.OnChange(() => Model.Page, _ => App.Overlays.ClosePopup());
        this.Watch(_ => App.Overlays.IsShowingDialog = IsShowingDialog);
    }

    // MARK: Dialogs

    private static bool IsShowingDialog => FindDialog() is not null;

    /// <summary>
    /// What the open dialog is about, or null when there is none. An error comes first,
    /// because it may be about the dialog behind it.
    /// </summary>
    private static object? FindDialog()
    {
        if (Model.ErrorMessage is { } errorMessage)
        {
            return errorMessage;
        }
        if (App.Overlays.Question is { } question)
        {
            return question;
        }
        if (Model.Plugins.Installation is { } installation)
        {
            return installation;
        }
        if (Model.Installation is not null)
        {
            // The dialog follows the installation itself, so it must not be made again at each step.
            return typeof(InstallView);
        }
        if (Model.AgentSignIn.Phase is not null)
        {
            return typeof(SignInView);
        }
        return Model.Sheet == AppSheet.NewProject ? typeof(NewProjectView) : null;
    }

    private static UIElement? MakeDialog(object? subject)
    {
        UIElement? dialog = subject switch
        {
            string errorMessage => Dialogs.Error(errorMessage, () => Model.ErrorMessage = null),
            Question question => Dialogs.Question(question),
            PluginBrowserInstallation installation => new InstallPluginView(installation),
            Type type when type == typeof(InstallView) => new InstallView(),
            Type type when type == typeof(SignInView) => new SignInView(),
            Type type when type == typeof(NewProjectView) => new NewProjectView(),
            _ => null
        };
        return dialog is null ? null : Dialogs.Layer(dialog);
    }

    // MARK: Pages

    private static Dynamic MakePage()
    {
        return Dynamic.Show(PageKey, _ => PageFor(Model.Page));
    }

    /// <summary>Conversations share one place, so that the terminal next to them stays when the user opens another one.</summary>
    private static object PageKey()
    {
        return Model.Page is AppPage.NewSession or AppPage.Session ? typeof(TerminalSplit) : Model.Page;
    }

    private static UIElement? PageFor(AppPage page)
    {
        switch (page)
        {
            case AppPage.Projects:
                return new ProjectsView();
            case AppPage.Environment environmentPage:
                return new EnvironmentView(environmentPage.ProjectId, environmentPage.WorkEnvironment);
            case AppPage.ImportProjects:
                return new ImportView();
            case AppPage.Skills:
                return new SkillsView();
            case AppPage.Plugins:
                return new PluginsView();
            case AppPage.NewPlugin:
                return new NewPluginView();
            case AppPage.Plugin pluginPage:
                return new PluginPage(pluginPage.Id);
            case AppPage.PluginInfo infoPage:
                return new PluginInfoView(infoPage.Id);
            case AppPage.PluginDraft draftPage:
                if (Model.PluginDraft(draftPage.Id) is { } draft && Model.Session(draft.SessionId) is { } session)
                {
                    return new PluginBuilder(draft.Id, Model.LiveSession(session.Id));
                }
                return null;
            case AppPage.Settings settingsPage:
                return new SettingsView(settingsPage.Page);
            default:
                return new TerminalSplit(MakeConversations());
        }
    }

    private static Dynamic MakeConversations()
    {
        return Dynamic.Show(() => (Model.View, SessionId: Model.View == MainViewKind.Chat ? Model.SelectedSession?.Id : null), shown =>
        {
            if (shown.View == MainViewKind.Code)
            {
                return new CodeView();
            }
            // Another session gets a new view, so that the chat starts at its own latest message.
            return shown.SessionId is { } sessionId ? new SessionView(Model.LiveSession(sessionId)) : new NewSessionView();
        });
    }
}

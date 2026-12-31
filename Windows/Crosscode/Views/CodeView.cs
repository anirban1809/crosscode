using System.Windows.Shapes;

namespace Crosscode;

/// <summary>Code on the left, and a chat on the right. Selecting lines starts a new thread about them.</summary>
public sealed class CodeView : View
{
    private static AppModel Model => App.Model;

    public CodeView()
    {
        var chatWidth = new Bound<double>(
            () => AppSettings.CodeChatWidth, width => AppSettings.CodeChatWidth = width);
        Dynamic left = Dynamic.Show(
            () => Model.AreChangesOnScreen ? Model.SelectedSession?.Id : null,
            sessionId => sessionId is null ? new CodeReader() : new ChangesPanel(Model.LiveSession(sessionId.Value)));
        // Selected lines come first. The open thread comes back when they are cleared.
        Child = new SideBySide(left, () => true, chatWidth, () => Dynamic.Show(
            () => Model.AttachedCode is null ? Model.SelectedSession?.Id : null,
            sessionId => sessionId is null ? new NewThread() : new Conversation(Model.LiveSession(sessionId.Value))));
    }
}

/// <summary>The start of a thread, with the earlier threads of this project above it.</summary>
internal sealed class NewThread : View
{
    private static AppModel Model => App.Model;
    private static CodeBrowser Code => App.Model.Code;

    public NewThread()
    {
        TextBlock title = Ui.Text("New thread", 14.5).Weight(FontWeights.SemiBold);
        Composer composer = MakeComposer();
        // Room for the names of the menus runs out in a narrow panel.
        var choices = new FirstThatFits(
            MakeChoices(showsBranch: true, showsWorkPlace: true),
            MakeChoices(showsBranch: true, showsWorkPlace: false),
            MakeChoices(showsBranch: false, showsWorkPlace: false));
        Child = Ui.Column(0,
            new TopBar(
                Ui.Row(8, title, Ui.Spacer(), new TerminalButton()),
                leftMargin: Layout.SidePanelMargin, rightMargin: 14),
            Ui.HorizontalLine(),
            MakeThreads().Grows(),
            composer.Margin(Layout.SidePanelMargin, 12, Layout.SidePanelMargin, 0),
            choices.Margin(Layout.SidePanelMargin, 10));
    }

    private static Project? CurrentProject() => Model.Project(Code.Place?.ProjectId);

    private static Composer MakeComposer()
    {
        bool hasQuotedText = Watcher.WithoutWatching(() => Model.NewSession.Handoff is not null);
        return new Composer
        {
            Message = new Bound<string>(
                () => Model.NewSession.Message,
                text => Model.NewSession = Model.NewSession with { Message = text }),
            Images = new Bound<ValueList<DraftImage>>(
                () => Model.NewSession.Images,
                images => Model.NewSession = Model.NewSession with { Images = images }),
            Placeholder = Placeholder,
            Agent = () => Model.NewSessionAgent,
            AttachedCode = () => Model.AttachedCode,
            AttachedText = () => Model.NewSession.Handoff?.Quote,
            // Otherwise the keyboard stays in the code, so that copying selected lines works.
            TakesFocus = hasQuotedText,
            CanSend = () => Code.Place is not null && Model.IsAgentReady,
            MinLines = 2,
            OnChooseAgent = agent => Model.NewSession = Model.NewSession with { Agent = agent },
            OnSend = () => Model.StartNewSession(),
            OnOpenPlugin = mention => Model.StartNewSession(mention),
            OnDetachCode = () => Code.Select(null),
            OnDetachText = () => Model.DiscardHandoff()
        };
    }

    private static string Placeholder()
    {
        if (Model.NewSession.Handoff is not null)
        {
            return "Say what to do with the selected text";
        }
        if (Model.AttachedCode is { } selection)
        {
            return $"Ask about {selection.Place}";
        }
        if (Model.OpenedFile is { } openFile)
        {
            return $"Ask about {FileTree.NameOf(openFile.Path)}";
        }
        return "Ask about this project";
    }

    private static Stack MakeChoices(bool showsBranch, bool showsWorkPlace)
    {
        var permissionMenu = new PermissionMenu(
            () => Model.NewSessionAgent, () => Model.NewSessionMode, () => Model.NewSessionPermissionMode,
            mode => Model.NewSession = Model.NewSession with { PermissionMode = mode }, opensAbove: true);
        return Ui.Row(8,
            permissionMenu,
            Ui.Spacer(),
            new BranchMenu(CurrentProject, opensAbove: true, showsName: showsBranch),
            new WorkPlaceMenu(CurrentProject, opensAbove: true, showsName: showsWorkPlace));
    }

    // MARK: Earlier threads

    private static ValueList<ListedSession> EarlierThreads()
    {
        Guid? projectId = Code.Place?.ProjectId;
        return Model.Library.Sessions.Where(session => session.ProjectId == projectId).ToValueList()
            .WithSubSessionsBelowMainSessions();
    }

    private static ScrollViewer MakeThreads()
    {
        // An agent at work changes its session many times a second. The list only has to know which ones there are.
        var threads = new State<ValueList<(Guid Id, bool IsSubSession)>>([]);
        TextBlock heading = Ui.Paragraph("", 12.5, Theme.Soft).Margin(8, 0, 8, 6);
        heading.Watch(text => text.Text = threads.Value.IsEmpty
            ? "Select lines in the code to start a thread about them."
            : "Earlier threads");
        Stack rows = Ui.Column(3);
        rows.ForEach(
            () => threads.Value, thread => thread,
            thread => new SessionRow(Model.LiveSession(thread.Value.Id), thread.Value.IsSubSession));
        Stack content = Ui.Column(3, heading, rows).Margin(16, 18);
        ScrollViewer scroller = Ui.Scroll(content);
        return scroller.Watch(_ =>
            threads.Value = EarlierThreads().Select(listed => (listed.Session.Id, listed.IsSubSession)).ToValueList());
    }
}

/// <summary>One file. The user can edit it, and select lines in it.</summary>
internal sealed class CodeReader : View
{
    private static AppModel Model => App.Model;
    private static CodeBrowser Code => App.Model.Code;

    public CodeReader()
    {
        Dynamic saveProblem = Dynamic.Show(
            () => Code.SaveProblem, problem => problem is null ? null : MakeSaveProblemBar(problem));
        Dynamic serverOffer = Dynamic.Show(
            () => Code.Help.OfferedServer, server => server is null ? null : MakeServerOfferBar(server));
        Dynamic content = Dynamic.Show(() => Code.File is not null, hasFile => hasFile ? MakeEditor() : MakeNote());
        // No green glow behind code, so its colors stay easy to tell apart.
        Child = Ui.Box(Ui.Column(0,
            MakeTopBar(), Ui.HorizontalLine(), saveProblem, serverOffer, content.Grows())).Background(Theme.Window);
    }

    // MARK: Top bar

    private static TopBar MakeTopBar()
    {
        TextBlock readOnlyNote = Ui.Text("Read only", 12.5, Theme.Soft);
        FrameworkElement readOnlyArea = new WindowMovingArea(readOnlyNote).Tip(() => ReadOnlyReason() ?? "")
            .ShownWhen(() => ReadOnlyReason() is not null);
        TextBlock hint = Ui.Text("Select lines to start a thread", 12.5, Theme.Faint).ShownWhen(ShowsHint);
        // The tabs leave the rest of the bar free, so that dragging there moves the window.
        Stack bar = Ui.Row(8,
            new FileTabBar().Shrinks(), Ui.Spacer(), readOnlyArea, hint.Shrinks(), new CodeHelpButton());
        return new TopBar(bar, leftMargin: 14, rightMargin: 14);
    }

    private static bool ShowsHint()
    {
        // More than one tab needs the whole top bar.
        bool hasRoom = Code.Tabs.Paths.Count == 1;
        return ReadOnlyReason() is null && hasRoom && Code.File is not null && !Code.IsAskingAboutSelection;
    }

    /// <summary>Null when the user can edit the file.</summary>
    private static string? ReadOnlyReason()
    {
        if (Code.File?.ReadOnlyReason is { } reason)
        {
            return reason;
        }
        return Model.IsAgentUsingCodeFolder
            ? "An agent is working in this folder. You can edit when it is done."
            : null;
    }

    // MARK: The code

    private static Grid MakeEditor()
    {
        CodeTextView textView = new CodeTextView(Code, () => ReadOnlyReason() is null).RightClickMenu(MakeMenu);
        var help = new CodeHelpLayer(Code.Help, suggestion => Code.ChosenSuggestion = suggestion);
        Grid layers = Ui.Layers(textView, help);
        layers.ClipToBounds = true;
        return layers;
    }

    private static TextBlock MakeNote()
    {
        TextBlock note = Ui.Paragraph("", 13.5, Theme.Soft)
            .Margin(Layout.SidePanelMargin, Layout.SidePanelMargin).Align(vertical: VerticalAlignment.Center);
        note.TextAlignment = TextAlignment.Center;
        return note.Watch(text =>
            text.Text = Code.FileProblem ?? "Choose a file on the left, or search for some code.");
    }

    private static List<MenuItem> MakeMenu()
    {
        List<MenuItem> items = [];
        if (Code.File is not { } file)
        {
            return items;
        }
        if (Code.SelectedLines is { } selectedLines)
        {
            CodeSelection selection = file.Selection(selectedLines);
            items.Add(new MenuItem($"Copy {selection.Place}", () => TextClipboard.Copy(selection.Text)));
        }
        if (Code.Help.CanFindDefinitions)
        {
            // The pointer moves to the menu, so remember where it was.
            TextPosition pointer = Code.Pointer;
            items.Add(new MenuItem("Go to definition", () => Code.GoToDefinition(pointer)));
        }
        if (Code.CanGoBack)
        {
            items.Add(new MenuItem("Go back", Code.GoBack));
        }
        items.Add(new MenuItem("Copy file path", () => TextClipboard.Copy(file.Path)));
        items.Add(new MenuItem("Show in File Explorer", () => Model.ShowInExplorer(file)));
        return items;
    }

    // MARK: Bars above the code

    /// <summary>Asks what to do with edits that could not be saved.</summary>
    private static Border MakeSaveProblemBar(string problem)
    {
        return MakeBar(problem,
            Buttons.Main("Discard my edits", Code.DiscardEdits),
            Buttons.Main("Save my version", () => Code.Save(replacesOtherVersion: true)));
    }

    /// <summary>Offers to install the language server that the open file needs.</summary>
    private static Border MakeServerOfferBar(LanguageServerKind server)
    {
        string name = server.LanguageName;
        return MakeBar($"Install the {name} language server to see mistakes and suggestions.",
            Buttons.Main("Don't ask again", () => Code.Help.HideServerOfferFor(server)),
            Buttons.Main("Install...", () => Model.OfferInstallation(server)).Named($"Install {name} language server"));
    }

    private static Border MakeBar(string text, Button firstButton, Button secondButton)
    {
        Stack content = Ui.Row(10, Ui.Paragraph(text, 13).Margin(0, 0, 12, 0).Grows(), firstButton, secondButton)
            .Margin(Layout.SidePanelMargin, 9, 14, 9);
        return Ui.Box(Ui.Column(0, content, Ui.HorizontalLine(Theme.NoteLine))).Background(Theme.Note);
    }
}

/// <summary>Shows what the language server is doing. Its menu lists the problems in the file.</summary>
internal sealed class CodeHelpButton : View
{
    private static CodeBrowser Code => App.Model.Code;
    private static ValueList<CodeProblem> Problems => Code.Help.Problems;

    public CodeHelpButton()
    {
        const double dotSize = 7;
        Ellipse dot = new() { Width = dotSize, Height = dotSize };
        dot.Watch(mark =>
        {
            ThemeColor? color = DotColor();
            mark.Visibility = color is null ? Visibility.Collapsed : Visibility.Visible;
            mark.Fill(color ?? Theme.Clear);
        });
        Stack label = Ui.Row(6, dot, Menus.Label(() => null, Title));
        Child = Menus.MenuButton("Language server", label, MakeItems, width: 420, alignsRight: true);
        this.ShownWhen(() => Code.Help.Status is not CodeHelpStatus.None);
    }

    private static string Title()
    {
        switch (Code.Help.Status)
        {
            case CodeHelpStatus.NotInstalled { Kind: var kind }:
                return $"No help for {kind.LanguageName}";
            case CodeHelpStatus.Starting { LanguageName: var languageName }:
                return $"Starting {languageName}";
            case CodeHelpStatus.Failed:
                return "Language server stopped";
            case CodeHelpStatus.Ready { ServerName: var serverName }:
                if (Problems.IsEmpty)
                {
                    return serverName;
                }
                return Problems.Count == 1 ? "1 problem" : $"{Problems.Count} problems";
            default:
                return "";
        }
    }

    /// <summary>The color of the worst problem. Null when there is nothing to warn about.</summary>
    private static ThemeColor? DotColor()
    {
        if (Code.Help.Status is CodeHelpStatus.Failed)
        {
            return Theme.Bad;
        }
        if (Code.Help.Status is not CodeHelpStatus.Ready || Problems.IsEmpty)
        {
            return null;
        }
        // The worst kind has the lowest number.
        return Problems.Min(problem => problem.Severity).Color();
    }

    private static List<MenuItem> MakeItems()
    {
        switch (Code.Help.Status)
        {
            case CodeHelpStatus.Starting { LanguageName: var languageName }:
                return [MenuItem.Heading($"Reading the {languageName} code of this project")];
            case CodeHelpStatus.NotInstalled { Kind: var kind }:
                return
                [
                    MenuItem.Heading($"The {kind.LanguageName} language server is not installed"),
                    new MenuItem("Install...", () => App.Model.OfferInstallation(kind)),
                    new MenuItem("Look for it again", Code.Help.RestartServer)
                ];
            case CodeHelpStatus.Failed { Reason: var reason }:
                return [new MenuItem("Start it again", Code.Help.RestartServer) { Details = reason }];
            case CodeHelpStatus.Ready { ServerName: var serverName }:
                return MakeProblemItems(serverName);
            default:
                return [];
        }
    }

    private static List<MenuItem> MakeProblemItems(string serverName)
    {
        List<MenuItem> items = [];
        foreach (CodeProblem problem in Problems)
        {
            string firstLine = problem.Message.Split('\n')[0];
            int lineNumber = problem.LineNumber;
            items.Add(new MenuItem(firstLine, () => Code.ShowLine(lineNumber)) { Details = $"Line {lineNumber}" });
        }
        items.Add(Problems.IsEmpty ? MenuItem.Heading($"{serverName} found no problems") : MenuItem.Line());
        items.Add(new MenuItem($"Restart {serverName}", Code.Help.RestartServer));
        return items;
    }
}

using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Crosscode;

/// <summary>The chat view of a session, with its changes on the right.</summary>
public sealed class SessionView : View
{
    public SessionView(Func<ChatSession> session)
    {
        var changesWidth = new Bound<double>(
            () => AppSettings.ChangesWidth, width => AppSettings.ChangesWidth = width);
        Child = new SideBySide(
            new Conversation(session),
            () => App.Model.IsShowingChanges || App.Model.Plugins.IsPanelOpen,
            changesWidth,
            () => Dynamic.Show<bool>(
                () => App.Model.Plugins.IsPanelOpen,
                isPanelOpen => isPanelOpen ? new PluginPanel() : new ChangesPanel(session)));
    }
}

/// <summary>The messages of one session, with the box to answer. Both views use it.</summary>
public sealed class Conversation : View
{
    private static AppModel Model => App.Model;

    private readonly Func<ChatSession> session;
    private readonly Guid sessionId;
    /// <summary>The app makes a new conversation when the user changes to the other view.</summary>
    private readonly bool isInCodeView = App.Model.View == MainViewKind.Code;

    public Conversation(Func<ChatSession> session)
    {
        this.session = session;
        sessionId = session().Id;
        Child = Ui.Column(0,
            MakeTopBar(),
            Ui.HorizontalLine(),
            new ChatView(session).Grows(),
            MakePermissionCard(),
            MakeComposer(),
            MakeBottomRow());
    }

    // MARK: Top bar

    private TopBar MakeTopBar()
    {
        Button? backButton = null;
        if (isInCodeView)
        {
            backButton = Buttons.QuietIcon("chevron.left", "All threads", () => Model.OpenNewSession(), 14, 2);
        }
        TextBlock place = Ui.Text("", 13, Theme.Soft).Watch(text => text.Text = Place());
        var titles = new FirstThatFits(Ui.Row(10, MakeTitle(), place), Ui.Row(0, MakeTitle().Shrinks()));
        var titleArea = new WindowMovingArea(titles).Tip(WorkPlace);

        Stack changesLabel = Ui.Row(7,
            new TextBlock { Text = "Changes" }, new ChangeCounts(() => ChangedFilesList.From(Model.Files)));
        Button changesButton = Buttons.Main(changesLabel, () => Model.ShowChanges()).Named("Changes")
            .ShownWhen(HasChangesButton);
        Stack content = Ui.Row(10,
            backButton, titleArea.Shrinks(), Ui.Spacer(), changesButton, new TerminalButton());
        return new TopBar(content, leftMargin: isInCodeView ? 12 : Layout.ColumnMargin, rightMargin: 14);
    }

    private TextBlock MakeTitle()
    {
        return Ui.Text("", 14.5).Weight(FontWeights.SemiBold).Watch(text => text.Text = session().Title);
    }

    /// <summary>The code view has less room, so there the button waits until there is something to see.</summary>
    private bool HasChangesButton()
    {
        // A plugin that the user is making shows its files next to the chat.
        if (Model.AreChangesOnScreen || Model.PluginDraftOf(sessionId) is not null)
        {
            return false;
        }
        return !isInCodeView || !Model.Files.IsEmpty;
    }

    private string WorkPlace()
    {
        if (session().Workspace is not { } workspace)
        {
            return "";
        }
        return workspace.IsProjectFolder ? "Works in your project folder" : workspace.BranchName;
    }

    private string Place()
    {
        ChatSession shownSession = session();
        string projectName = Model.Project(shownSession.ProjectId)?.Name ?? "Removed project";
        return Model.EnvironmentFor(shownSession) is { } environment
            ? $"{projectName}, {environment.Name}"
            : projectName;
    }

    // MARK: Below the messages

    private Dynamic MakePermissionCard()
    {
        ValueList<PermissionRequest> Requests() => Model.PermissionRequests[sessionId] ?? [];

        Dynamic card = Dynamic.Show(() => Requests().FirstOrDefault(), request =>
        {
            if (request is null)
            {
                return null;
            }
            return new PermissionCard(
                request, () => Math.Max(Requests().Count - 1, 0),
                answer => Model.Answer(request, answer, sessionId));
        });
        return card.MaxWidth(Layout.ColumnWidth).Margin(Layout.ColumnMargin, 12, Layout.ColumnMargin, 0);
    }

    private Composer MakeComposer()
    {
        var composer = new Composer
        {
            Message = new Bound<string>(
                () => Model.Drafts[sessionId] ?? "", message => Model.Drafts[sessionId] = message),
            Images = new Bound<ValueList<DraftImage>>(
                () => Model.DraftImages[sessionId] ?? [], images => Model.DraftImages[sessionId] = images),
            Placeholder = Placeholder,
            Agent = () => session().Agent,
            AttachedCode = () => Model.RewoundCode[sessionId],
            AttachedText = () => Model.AttachedText[sessionId],
            IsWorking = () => Model.IsWorking(sessionId),
            OnChooseAgent = agent => Model.SetAgent(agent, sessionId),
            OnSend = Send,
            OnOpenPlugin = mention => Model.OpenInChat(mention, sessionId),
            OnStop = () => Model.Stop(sessionId),
            OnDetachCode = () => Model.DetachRewoundCode(sessionId),
            OnDetachText = () => Model.DetachText(sessionId)
        };
        return composer.MaxWidth(Layout.ColumnWidth).Margin(Layout.ColumnMargin, 12, Layout.ColumnMargin, 0);
    }

    private void Send()
    {
        string message = Model.Drafts[sessionId] ?? "";
        ValueList<DraftImage> images = Model.DraftImages[sessionId] ?? [];
        QuotedText? quote = Model.AttachedText[sessionId];
        CodeSelection? code = Model.RewoundCode[sessionId];
        Model.Drafts[sessionId] = null;
        Model.DraftImages[sessionId] = null;
        Model.ClearSelectedText(sessionId);
        Model.DetachText(sessionId);
        Model.DetachRewoundCode(sessionId);
        OpenFile? openFile = quote is null && code is null ? Model.OpenedFile : null;
        Model.Send(message, sessionId, images, code, quote, openFile);
    }

    private Stack MakeBottomRow()
    {
        var permissionMenu = new PermissionMenu(
            () => session().Agent, () => session().Mode, () => session().PermissionMode ?? PermissionModes.Standard,
            mode => Model.SetPermissionMode(mode, sessionId), opensAbove: true)
            // The agent already works with the mode it started with.
            .EnabledWhen(() => !Model.IsWorking(sessionId));
        // Nothing is known before the first answer.
        Dynamic contextMeter = Dynamic.When(
            () => session().ContextUsage is not null, () => new ContextMeter(ContextUsageNow));
        return Ui.Row(0, permissionMenu, Ui.Spacer(), contextMeter)
            // The buttons have 8 points of space around their text, which lines it up with the box above.
            .MaxWidth(Layout.ColumnWidth - 16)
            .Margin(Layout.ColumnMargin + 8, 10, Layout.ColumnMargin + 8, 10);
    }

    /// <summary>The meter goes away together with the usage, but may ask once more before that.</summary>
    private ContextUsage ContextUsageNow() => session().ContextUsage ?? new ContextUsage(0, 0);

    private string Placeholder()
    {
        ChatSession shownSession = session();
        bool isStepByStep = shownSession.Mode == SessionMode.Steps;
        if (!isStepByStep || shownSession.ActivePlan is not { CurrentStepIndex: { } stepIndex } plan)
        {
            return $"Reply to {shownSession.Agent.Harness.Name()}";
        }
        if (plan.Steps[stepIndex].Status == StepStatus.Review)
        {
            return $"Ask for a change to step {stepIndex + 1}, or accept it";
        }
        return $"Start step {stepIndex + 1} above, or ask for a different plan";
    }
}

/// <summary>
/// Moves the window like the bar around it. The bar itself belongs to Windows, which does not tell the app
/// when the pointer is over it, so a tip can only show up on a part like this one.
/// </summary>
internal sealed class WindowMovingArea : ContentControl
{
    private const int TitleBarButtonDown = 0x00A1;
    private const int TitleBarPart = 2;

    public WindowMovingArea(UIElement content)
    {
        Content = content;
        IsTabStop = false;
        FocusVisualStyle = null;
        VerticalAlignment = VerticalAlignment.Center;
        // Catches the pointer between the texts as well.
        var background = new FrameworkElementFactory(typeof(Border));
        background.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        background.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        Template = new ControlTemplate(typeof(ContentControl)) { VisualTree = background };
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs mouse)
    {
        base.OnMouseLeftButtonDown(mouse);
        if (Window.GetWindow(this) is not { } window)
        {
            return;
        }
        mouse.Handled = true;
        if (mouse.ClickCount == 2)
        {
            WindowFrame.ToggleMaximized(window);
            return;
        }
        // Windows then acts as if its own title bar was pressed. DragMove of WPF can't move a maximized window.
        IntPtr handle = new WindowInteropHelper(window).Handle;
        ReleaseCapture();
        SendMessage(handle, TitleBarButtonDown, TitleBarPart, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr part, IntPtr place);
}

/// <summary>How many lines were added and removed in all of these files together.</summary>
public sealed class ChangeCounts : View
{
    public ChangeCounts(Func<ValueList<ChangedFile>> files)
    {
        TextBlock added = Ui.CodeText("", 12.5, Theme.Good).Weight(FontWeights.Medium);
        TextBlock removed = Ui.CodeText("", 12.5, Theme.Bad).Weight(FontWeights.Medium);
        Child = Ui.Row(6, added, removed);
        this.Shows(files, shownFiles =>
        {
            ShowCount(added, "+", shownFiles.Sum(file => file.AddedCount));
            ShowCount(removed, "-", shownFiles.Sum(file => file.RemovedCount));
        });
    }

    private static void ShowCount(TextBlock text, string sign, int count)
    {
        text.Text = sign + count;
        text.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

internal static class ChangedFilesList
{
    public static ValueList<ChangedFile> From(ValueList<FileDiff> files)
    {
        return files.Select(file => new ChangedFile(file)).ToValueList();
    }
}

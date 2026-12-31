using System.Windows.Threading;

namespace Crosscode;

/// <summary>The messages in a session, with the newest at the bottom.</summary>
public sealed class ChatView : View
{
    /// <summary>Enough to fill a large window. The others follow right after it is on screen.</summary>
    private const int MessagesAtStart = 24;
    private const int MessagesPerStep = 12;

    private static AppModel Model => App.Model;

    private readonly Guid sessionId;
    private readonly Func<ChatSession> session;
    private readonly ChatStatus status = new();
    /// <summary>The messages from before this view was opened. Only what comes later is animated.</summary>
    private readonly HashSet<Guid> earlierMessages = [];
    /// <summary>False while the messages from before are put on screen.</summary>
    private bool isOpen;
    /// <summary>
    /// How many of the oldest messages are not on screen yet. A long chat would otherwise take a moment to open.
    /// </summary>
    private readonly State<int> hiddenCount = new(0);
    private CancellationTokenSource fileNamesReading = new();

    public ChatView(Func<ChatSession> session)
    {
        this.session = session;
        ChatSession startSession = Watcher.WithoutWatching(session);
        sessionId = startSession.Id;
        foreach (ChatItem item in startSession.Items)
        {
            earlierMessages.Add(item.Id);
        }
        if (!Model.UsesSampleData)
        {
            hiddenCount.Value = Math.Max(startSession.Items.Count - MessagesAtStart, 0);
        }
        // The messages read this, so it has to be right before they are made.
        this.Watch(_ => status.Update(this.session(), Model));

        Stack messages = Ui.Column(Layout.MessageSpacing);
        messages.ForEach(ShownItems, item => item.Id, MakeMessage);
        messages.ShownWhen(() => !this.session().Items.IsEmpty);
        // The options for text in the last message can reach over what comes after it.
        Panel.SetZIndex(messages, 1);
        Stack content = Ui.Column(Layout.MessageSpacing, messages, MakeEnd());
        Border margins = Ui.Box(content)
            .Padding(Layout.ColumnMargin, 32)
            .MaxWidth(Layout.ColumnWidth + Layout.ColumnMargin * 2);
        Child = new ChatScroller(margins, messages);

        Loaded += (_, _) => Open();
        Unloaded += (_, _) => fileNamesReading.Cancel();
        // An agent can add and remove files, so they are listed again when it starts and when it is done.
        this.OnChange(() => status.IsWorking, _ => LoadFileNames());
    }

    private void Open()
    {
        isOpen = true;
        LoadFileNames();
        ShowOlderMessages();
    }

    private void LoadFileNames()
    {
        fileNamesReading.Cancel();
        fileNamesReading = new CancellationTokenSource();
        CancellationToken cancellationToken = fileNamesReading.Token;
        WindowThread.Start(() => Model.LoadFileNames(sessionId, cancellationToken));
    }

    // MARK: Messages

    private IEnumerable<ChatItem> ShownItems() => session().Items.Skip(hiddenCount.Value);

    /// <summary>Adds a few at a time, whenever the window has nothing else to do.</summary>
    private void ShowOlderMessages()
    {
        if (hiddenCount.Value == 0)
        {
            return;
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (IsLoaded)
            {
                hiddenCount.Value = Math.Max(hiddenCount.Value - MessagesPerStep, 0);
                ShowOlderMessages();
            }
        });
    }

    private UIElement MakeMessage(State<ChatItem> item)
    {
        Guid id = item.Value.Id;
        bool isNew = !earlierMessages.Contains(id);
        Dynamic view = ChatItemView.Make(session, item, status, isNew);
        // The options for selected text can reach over the next message.
        return view.Watch(shown => Panel.SetZIndex(shown, Model.SelectedText[sessionId]?.ItemId == id ? 1 : 0));
    }

    // MARK: After the last message

    private enum EndKind
    {
        Nothing,
        Activity,
        Suggestions
    }

    private Dynamic MakeEnd()
    {
        return Dynamic.Show(FindEnd, kind => kind switch
        {
            EndKind.Activity => MakeActivity().Entrance(isOpen && Fades.AreOn),
            EndKind.Suggestions => MakeSuggestions().Entrance(isOpen && Fades.AreOn),
            _ => null
        });
    }

    private EndKind FindEnd()
    {
        if (Model.VisibleActivityOf(sessionId) is not null)
        {
            return EndKind.Activity;
        }
        return Suggestions().IsEmpty ? EndKind.Nothing : EndKind.Suggestions;
    }

    private FrameworkElement MakeActivity()
    {
        Dynamic progress = Dynamic.When(() => ChecklistFurtherUp() is not null, () =>
        {
            Checklist lastChecklist = ChecklistFurtherUp()!;
            return new ChecklistProgress(() =>
            {
                // The list can be gone for a moment before this view is.
                lastChecklist = ChecklistFurtherUp() ?? lastChecklist;
                return lastChecklist;
            });
        });
        string lastActivity = "";
        FrameworkElement activity = Fades.Text(() =>
        {
            lastActivity = Model.VisibleActivityOf(sessionId) ?? lastActivity;
            return lastActivity;
        }, Ui.NormalTextSize, Theme.Soft);
        return Ui.Column(8, progress, Ui.Row(9, Inputs.Spinner(), activity.Shrinks()).Sized(height: 20));
    }

    /// <summary>
    /// The checklist of the current work, once newer messages have moved it up.
    /// Null while it is still at the end of the chat, where everyone can see it.
    /// </summary>
    private Checklist? ChecklistFurtherUp()
    {
        ValueList<ChatItem> items = session().Items;
        if (items.LastOrDefault()?.Content is ChatItemContent.Checklist)
        {
            return null;
        }
        return items.LatestChecklist();
    }

    /// <summary>Hidden once there is text in the message box, so that a suggestion never replaces what the user typed.</summary>
    private ValueList<string> Suggestions()
    {
        bool hasDraft = !string.IsNullOrEmpty(Model.Drafts[sessionId]);
        return hasDraft ? [] : Model.Suggestions[sessionId] ?? [];
    }

    /// <summary>What the user may want to ask next. A click puts it in the message box.</summary>
    private Stack MakeSuggestions()
    {
        return Ui.Column(8).ForEach(Suggestions, suggestion => suggestion, suggestion => MakeSuggestion(suggestion.Value));
    }

    private Button MakeSuggestion(string suggestion)
    {
        var isHovered = new State<bool>(false);
        Icon arrow = Ui.Icon("arrow.turn.down.right", 12).Foreground(Theme.Soft)
            .Margin(0, 4, 0, 0).Align(vertical: VerticalAlignment.Top);
        Border box = Ui.Box(Ui.Row(9, arrow, Ui.Paragraph(suggestion).Shrinks()), 10)
            .Bordered().Padding(14, 9).TrackHover(isHovered)
            .Watch(view => view.Background(isHovered.Value ? Theme.Hover : Theme.Raised));
        Button button = Buttons.Plain(box, () => Model.UseSuggestion(suggestion, sessionId))
            .Named(suggestion).Align(HorizontalAlignment.Left);
        System.Windows.Automation.AutomationProperties.SetHelpText(button, "Puts this in the message box");
        return button;
    }
}

/// <summary>
/// What the messages need to know about their session. It is found once for all of them, because
/// the session changes for every few words that an agent writes.
/// </summary>
internal sealed class ChatStatus : Observable
{
    public bool IsWorking { get => Get(field); private set => Set(ref field, value); }
    public bool CanRewind { get => Get(field); private set => Set(ref field, value); }
    /// <summary>The last entry that is not a plugin.</summary>
    public Guid? LatestItemId { get => Get(field); private set => Set(ref field, value); }
    /// <summary>The newest reply shows its copy button without the pointer, so that people know it exists.</summary>
    public Guid? LatestReplyId { get => Get(field); private set => Set(ref field, value); }

    public void Update(ChatSession session, AppModel model)
    {
        IsWorking = model.IsWorking(session.Id);
        CanRewind = model.CanRewind(session);
        LatestItemId = session.Items.LatestMessage()?.Id;
        // Set only once, because every message looks at it again when it changes.
        LatestReplyId = session.Items.LastOrDefault(item => item.Content is ChatItemContent.Agent)?.Id;
    }
}

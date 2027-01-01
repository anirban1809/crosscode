using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace Crosscode;

/// <summary>The box where the user writes to the agent, with the permissions and the model below it.</summary>
public sealed class Composer : View
{
    public const string AddMenuName = "Add to your message";

    private const double CornerRadius = Layout.MessageBoxCorner;
    private const double TextSize = 14.5;
    private const int MaxLines = 10;
    private const double CommandListWidth = 460;
    private const double CommandListHeight = 330;

    private static AppModel Model => App.Model;

    public required Bound<string> Message { get; init; }
    public required Bound<ValueList<DraftImage>> Images { get; init; }
    public required Func<string> Placeholder { get; init; }
    public required Func<AgentChoice?> Agent { get; init; }
    /// <summary>Null where the user can't choose what the agent may do.</summary>
    public PermissionChoice? Permissions { get; init; }
    /// <summary>Lines of code that the message is about.</summary>
    public Func<CodeSelection?> AttachedCode { get; init; } = () => null;
    /// <summary>Text from the conversation that the message is about.</summary>
    public Func<QuotedText?> AttachedText { get; init; } = () => null;
    /// <summary>True when the user can start typing right away.</summary>
    public bool TakesFocus { get; init; } = true;
    public Func<bool> IsWorking { get; init; } = () => false;
    public Func<bool> CanSend { get; init; } = () => true;
    public int MinLines { get; init; } = 1;
    /// <summary>False when there is more room below the box.</summary>
    public bool OpensListsAbove { get; init; } = true;
    public required Action<AgentChoice> OnChooseAgent { get; init; }
    public required Action OnSend { get; init; }
    /// <summary>Shows a plugin in the chat. Null where there is no chat for it.</summary>
    public Action<PluginMention>? OnOpenPlugin { get; init; }
    public Action OnStop { get; init; } = () => { };
    public Action OnDetachCode { get; init; } = () => { };
    public Action OnDetachText { get; init; } = () => { };

    private readonly State<bool> isDraggingOver = new(false);
    private readonly State<bool> isReadingImages = new(false);
    private TextBox field = null!;
    /// <summary>The open list of commands and skills. Null when there is none.</summary>
    private Popup? commandList;
    private string earlierMessage = "";
    private bool hasAppeared;

    protected override void OnInitialized(EventArgs start)
    {
        base.OnInitialized(start);
        // The properties above are only known now, and not yet in the constructor.
        field = MakeField();
        earlierMessage = Watcher.WithoutWatching(Message.Read);
        Child = MakeBox();

        this.OnChange(AttachedText, quote =>
        {
            if (quote is not null)
            {
                StartTyping();
            }
        });
        this.OnChange(Message.Read, ReactToNewMessage);
        Loaded += (_, _) => TakeFocusAtStart();
        Unloaded += (_, _) => CloseCommandList();
    }

    private Grid MakeBox()
    {
        Border fieldPlace = Ui.Box(Ui.Layers(MakePlaceholder(), field));
        fieldPlace.Background = Brushes.Transparent;
        fieldPlace.Cursor = Cursors.IBeam;
        // A click next to the text also starts typing.
        fieldPlace.MouseLeftButtonDown += (_, _) => field.Focus();
        fieldPlace.Watch(place => place.Padding(Layout.CardMargin, HasAttachment() ? 2 : 16, Layout.CardMargin, 0));

        Stack parts = Ui.Column(14,
            Dynamic.Show(AttachedCode, code => code is null ? null : MakeCodePill(code)),
            Dynamic.Show(AttachedText, quote => quote is null ? null : MakeTextPill(quote)),
            Dynamic.When(() => !Images.Value.IsEmpty, () => new DraftImageRow(Images.Read, RemoveImage)),
            fieldPlace,
            // The plus sign lines up with the text, and the round button with the corner of the box.
            MakeButtons().Margin(8, 0, 8, 8));
        Border box = Ui.Box(parts, CornerRadius).Background(Theme.Raised).Bordered();
        return Ui.Layers(
            MakeShadow(),
            box,
            MakeDropHint().ShownWhen(() => isDraggingOver.Value),
            new ImageDropArea(isHovering => isDraggingOver.Value = isHovering, AddImages, AddPaths));
    }

    /// <summary>An effect on the box itself would also blur its text, so the shadow has a view of its own.</summary>
    private static Border MakeShadow()
    {
        Border shadow = Ui.Box(null, CornerRadius).Background(Theme.Raised).IgnoringClicks();
        shadow.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.07 };
        return shadow;
    }

    private bool HasAttachment()
    {
        return AttachedCode() is not null || AttachedText() is not null || !Images.Value.IsEmpty;
    }

    // MARK: The text field

    private TextBox MakeField()
    {
        var box = new TextBox
        {
            FontSize = TextSize,
            TextWrapping = TextWrapping.Wrap,
            // Without this, WPF would only paste the first line of a longer text.
            AcceptsReturn = true,
            MinLines = MinLines,
            MaxLines = MaxLines,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        box.Named("Message");
        box.Watch(shown => AutomationProperties.SetHelpText(shown, Placeholder()));
        box.Watch(shown =>
        {
            string newText = Message.Value;
            if (TextOf(shown) != newText)
            {
                shown.Text = newText;
                shown.CaretIndex = shown.Text.Length;
            }
        });
        box.TextChanged += (_, _) =>
        {
            string newText = TextOf(box);
            if (Message.Read() != newText)
            {
                Message.Value = newText;
            }
        };
        box.PreviewKeyDown += (_, key) =>
        {
            // While the user composes a Chinese, Japanese or Korean word, Return accepts that word.
            // WPF then calls the key ImeProcessed, so it does not send. Shift+Return makes a new line.
            bool sends = key.Key == Key.Return && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (sends)
            {
                key.Handled = true;
                Send();
            }
        };
        AcceptPastedImages(box);
        return box;
    }

    /// <summary>Windows ends a line with two characters. The rest of the app uses only the second one.</summary>
    private static string TextOf(TextBox box) => box.Text.Replace("\r\n", "\n");

    private TextBlock MakePlaceholder()
    {
        return Ui.Text("", TextSize, Theme.Faint)
            .Align(vertical: VerticalAlignment.Top)
            .IgnoringClicks()
            .Watch(text => text.Text = Placeholder())
            .ShownWhen(() => Message.Value.Length == 0);
    }

    private void TakeFocusAtStart()
    {
        if (TakesFocus && !hasAppeared)
        {
            // Until the page around it is ready, the field can't take the keyboard.
            WindowThread.Post(() => field.Focus());
        }
        hasAppeared = true;
    }

    private void StartTyping()
    {
        WindowThread.Post(() =>
        {
            field.Focus();
            field.CaretIndex = field.Text.Length;
            field.ScrollToEnd();
        });
    }

    private void ReactToNewMessage(string message)
    {
        string messageBefore = earlierMessage;
        earlierMessage = message;
        // The user did not type this. It comes from a suggestion or a dropped file.
        if (!field.IsKeyboardFocusWithin && message.Length > 0)
        {
            StartTyping();
        }
        ShowMatchingCommands();
        if (message.StartsWith('/') && !messageBefore.StartsWith('/'))
        {
            FindSkills();
        }
    }

    // MARK: Commands

    /// <summary>
    /// Lists the commands and skills that start with what the user typed.
    /// Closes the list when there are none.
    /// </summary>
    private void ShowMatchingCommands()
    {
        string message = Message.Value;
        List<MenuItem> items = [];
        foreach (SlashCommand command in SlashCommands.SuggestionsFor(message))
        {
            items.Add(new MenuItem(command.TypedText(), () => Run(command)) { Details = command.Explanation() });
        }
        foreach (PluginManifest plugin in Model.PluginSuggestionsFor(message))
        {
            items.Add(new MenuItem(plugin.TypedText, () => Open(plugin)) { Details = plugin.Description });
        }
        if (OnOpenPlugin is not null)
        {
            foreach (PluginManifest plugin in Model.MentionSuggestionsFor(message))
            {
                items.Add(new MenuItem(plugin.MentionText, () => Mention(plugin)) { Details = plugin.Description });
            }
        }
        if (Agent() is { } agent)
        {
            foreach (Skill skill in SkillUse.SuggestionsFor(message, Model.UsableSkillsFor(agent.Harness)))
            {
                items.Add(new MenuItem(skill.TypedText, () => StartMessage(skill)) { Details = skill.Details });
            }
        }
        if (items.Count == 0 || !IsVisible)
        {
            CloseCommandList();
            return;
        }
        // The box gets higher while the user types, so the list must not close when it moves.
        App.Overlays.OpenMenu(
            items, opener: null, App.Overlays.PlaceOf(this), CommandListWidth, OpensListsAbove,
            allowsTyping: true, maxHeight: CommandListHeight);
        commandList = App.Overlays.Popup;
    }

    /// <summary>Finding the skills takes a moment, so the commands are shown first.</summary>
    private void FindSkills()
    {
        WindowThread.Start(async () =>
        {
            string messageBefore = Message.Value;
            await Model.ReloadSkills();
            // Does not open the list again after the user closed it.
            bool hasTypedMore = Message.Value != messageBefore;
            if (IsCommandListOpen || hasTypedMore)
            {
                ShowMatchingCommands();
            }
        });
    }

    private bool IsCommandListOpen => commandList is not null && ReferenceEquals(App.Overlays.Popup, commandList);

    private void CloseCommandList()
    {
        if (IsCommandListOpen)
        {
            App.Overlays.ClosePopup();
        }
        commandList = null;
    }

    /// <summary>The user can still say what the skill is for.</summary>
    private void StartMessage(Skill skill)
    {
        Message.Value = skill.TypedText + " ";
        StartTyping();
    }

    /// <summary>
    /// The user can still say what the plugin is for. Once the whole name is there, Return uses it right away.
    /// </summary>
    private void Mention(PluginManifest plugin)
    {
        if (Message.Value.ToLowerInvariant() == plugin.MentionText)
        {
            Send();
            return;
        }
        Message.Value = plugin.MentionText + " ";
        StartTyping();
    }

    /// <summary>
    /// The plugin to show in the chat for this message. Null when the message is for the agent.
    /// </summary>
    private PluginMention? PluginToShow()
    {
        if (OnOpenPlugin is null || Model.PluginMentionIn(Message.Value) is not { OpensInChat: true } mention)
        {
            return null;
        }
        return mention;
    }

    private void Open(PluginManifest plugin)
    {
        Message.Value = "";
        Model.OpenPlugin(plugin.Id);
    }

    /// <summary>Pictures and selected text stay, because they are for the next message to the agent.</summary>
    private void Run(SlashCommand command)
    {
        Message.Value = "";
        Model.RunCommand(command);
    }

    // MARK: Sending

    private bool IsReady()
    {
        string message = Message.Value;
        if (SlashCommands.FindIn(message) is not null)
        {
            // Crosscode does this itself, so it does not matter what the agent is doing.
            return true;
        }
        if (Model.PluginTypedAs(message) is not null || PluginToShow() is not null)
        {
            return true;
        }
        bool hasText = !string.IsNullOrWhiteSpace(message);
        return hasText && CanSend() && !IsWorking() && !isReadingImages.Value;
    }

    private void Send()
    {
        string message = Message.Value;
        if (SlashCommands.FindIn(message) is { } command)
        {
            CloseCommandList();
            Run(command);
        }
        else if (Model.PluginTypedAs(message) is { } plugin)
        {
            CloseCommandList();
            Open(plugin);
        }
        else if (PluginToShow() is { } mention)
        {
            CloseCommandList();
            Message.Value = "";
            OnOpenPlugin?.Invoke(mention);
        }
        else if (IsReady())
        {
            OnSend();
        }
    }

    // MARK: Pictures and files

    /// <summary>
    /// A text field only pastes text. This also covers the Paste command in its right-click menu.
    /// </summary>
    private void AcceptPastedImages(TextBox box)
    {
        CommandManager.AddPreviewCanExecuteHandler(box, (_, question) =>
        {
            if (question.Command == ApplicationCommands.Paste && ReadClipboard() is not null)
            {
                question.CanExecute = true;
                question.Handled = true;
            }
        });
        CommandManager.AddPreviewExecutedHandler(box, (_, command) =>
        {
            if (command.Command == ApplicationCommands.Paste && ReadClipboard() is { } data)
            {
                command.Handled = true;
                DroppedContent.Accept(data, AddImages, AddPaths);
            }
        });
    }

    /// <summary>Null when there is only text, or nothing that Crosscode can use.</summary>
    private static IDataObject? ReadClipboard()
    {
        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            return data is not null && DroppedContent.CanPaste(data) ? data : null;
        }
        catch (ExternalException)
        {
            // Another app is using the clipboard at this moment. The user can paste again.
            return null;
        }
    }

    private void RemoveImage(DraftImage image)
    {
        Images.Value = Images.Value.RemovingWhere(other => other.Id == image.Id);
    }

    private void AddImages(IReadOnlyList<DroppedImage> droppedImages)
    {
        WindowThread.Start(async () =>
        {
            isReadingImages.Value = true;
            try
            {
                await ReadImages(droppedImages);
            }
            finally
            {
                isReadingImages.Value = false;
            }
        });
    }

    private async Task ReadImages(IReadOnlyList<DroppedImage> droppedImages)
    {
        foreach (DroppedImage droppedImage in droppedImages)
        {
            if (Images.Value.Count >= DraftImage.MaxImagesPerMessage)
            {
                Model.ErrorMessage = $"A message can have at most {DraftImage.MaxImagesPerMessage} pictures.";
                return;
            }
            try
            {
                // Making a large picture smaller must not hold up the window.
                DraftImage image = await Task.Run(droppedImage.MakeDraft);
                Images.Value = Images.Value.Adding(image);
            }
            catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
            {
                Model.ErrorMessage = error.Message;
            }
        }
    }

    /// <summary>An agent can open other files itself, so it only needs to know where they are.</summary>
    private void AddPaths(IReadOnlyList<string> paths)
    {
        string message = Message.Value;
        if (message.Length > 0 && !char.IsWhiteSpace(message[^1]))
        {
            message += " ";
        }
        Message.Value = message + string.Join(" ", paths) + " ";
    }

    private static Border MakeDropHint()
    {
        TextBlock text = Ui.Text("Drop to add to your message", 14, Theme.Ink).Weight(FontWeights.Medium)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center);
        return Ui.Box(text, CornerRadius)
            .Background(Theme.Raised.WithOpacity(0.92)).Bordered(Theme.Accent, 2).IgnoringClicks();
    }

    // MARK: Buttons

    private Stack MakeButtons()
    {
        // Next to an open side panel, the box can be too narrow for all the names.
        var menus = new FirstThatFits(
            MakeMenus(showsModel: true, showsEffort: true, showsPermission: true),
            MakeMenus(showsModel: true, showsEffort: false, showsPermission: true),
            MakeMenus(showsModel: true, showsEffort: false, showsPermission: false),
            MakeMenus(showsModel: false, showsEffort: false, showsPermission: false));
        return Ui.Row(0, MakeAddMenu().Margin(0, 0, 2, 0), menus.Grows(), MakeSendButton().Margin(10, 0, 0, 0));
    }

    private Button MakeAddMenu()
    {
        return Menus.MenuButton(
            AddMenuName, Ui.Icon("plus", 16, 1.5), MakeAddItems, width: 270, opensAbove: OpensListsAbove)
            .Tip(AddMenuName);
    }

    private List<MenuItem> MakeAddItems()
    {
        // The last two only work at the start of a message.
        bool canStartWithName = Message.Value.Length == 0;
        List<MenuItem> items =
        [
            new MenuItem("Pictures or files...", ChooseFiles) { Details = "You can also drop them here" },
            new MenuItem("Command or skill", () => Message.Value = "/")
            {
                Details = "The same as typing /", IsEnabled = canStartWithName
            }
        ];
        if (OnOpenPlugin is not null && Model.MentionSuggestionsFor("@").Any())
        {
            items.Add(new MenuItem("Plugin", () => Message.Value = "@")
            {
                Details = "The same as typing @", IsEnabled = canStartWithName
            });
        }
        return items;
    }

    /// <summary>This window belongs to Windows.</summary>
    private void ChooseFiles()
    {
        var dialog = new OpenFileDialog { Title = "Add pictures or files", Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            DroppedContent.AcceptFiles(dialog.FileNames, AddImages, AddPaths);
        }
        StartTyping();
    }

    private Stack MakeMenus(bool showsModel, bool showsEffort, bool showsPermission)
    {
        FrameworkElement? permissionMenu = null;
        if (Permissions is not null)
        {
            permissionMenu = new PermissionMenu(Agent, Permissions, showsPermission, opensAbove: OpensListsAbove)
                // The agent already works with the mode it started with.
                .EnabledWhen(() => !IsWorking());
        }
        // After choosing a model, the user goes on writing. The search field of the list had the keyboard.
        var modelButton = new ModelButton(
            Agent, OnChooseAgent, showsModel, opensAbove: OpensListsAbove, onClose: StartTyping);
        var effortMenu = new EffortMenu(Agent, OnChooseAgent, showsEffort, opensAbove: OpensListsAbove);
        return Ui.Row(2,
            permissionMenu,
            Ui.Spacer(),
            modelButton.EnabledWhen(() => !IsWorking()),
            effortMenu.EnabledWhen(() => !IsWorking()));
    }

    private Dynamic MakeSendButton()
    {
        return Dynamic.Show(IsWorking, isWorking => isWorking ? MakeStopButton() : MakeReadyButton());
    }

    private Button MakeStopButton()
    {
        Border circle = MakeCircle(Ui.Icon("stop.fill", 13)).Background(Theme.Ink).Foreground(Theme.OnInk);
        return Buttons.Plain(circle, OnStop).Named("Stop").Tip("Stop");
    }

    private Border MakeReadyButton()
    {
        Border circle = MakeCircle(Ui.Icon("arrow.up", 16, 2));
        Button button = Buttons.Plain(circle, Send).Named("Send");
        circle.Shows(IsReady, isReady =>
        {
            button.IsEnabled = isReady;
            circle.Background(isReady ? Theme.Ink : Theme.Track);
            circle.Foreground(isReady ? Theme.OnInk : Theme.Faint);
        });
        // A disabled button does not notice the pointer, so the place around it shows the tip.
        Border place = Ui.Box(button).Background(Theme.Clear);
        return place.Tip("Send");
    }

    private static Border MakeCircle(Icon icon)
    {
        const double size = 32;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return Ui.Box(icon, size / 2).Sized(size, size);
    }

    // MARK: What the message is about

    private Border MakeCodePill(CodeSelection selection)
    {
        var descriptions = new FirstThatFits(
            MakeCodeDescription(selection, showsFileName: true), MakeCodeDescription(selection, showsFileName: false));
        Stack row = Ui.Row(8, descriptions.Grows(), MakeClearButton(OnDetachCode));
        return Ui.Box(row, 10).Background(Theme.SelectedCode)
            .Padding(12, 0, 6, 0).Sized(height: 36).Margin(10, 10, 10, 0);
    }

    private static Stack MakeCodeDescription(CodeSelection selection, bool showsFileName)
    {
        TextBlock? fileName = null;
        if (showsFileName)
        {
            fileName = Ui.Text(FileTree.NameOf(selection.Path), 13, Theme.Ink).Weight(FontWeights.Medium);
        }
        return Ui.Row(8,
            Ui.Icon("text.alignleft", 13).Foreground(Theme.Soft),
            fileName,
            Ui.Text(selection.Place, 13, Theme.Soft).Shrinks());
    }

    /// <summary>The start of the selected text, in a pill that is as wide as the text.</summary>
    private Border MakeTextPill(QuotedText quote)
    {
        const double height = 30;
        const int maxCharacters = 60;
        Stack row = Ui.Row(7,
            Ui.Icon("text.quote", 13).Foreground(Theme.Soft),
            Ui.Text(quote.Excerpt(maxCharacters), 13, Theme.Ink).Named($"Selected text: {quote.Text}").Shrinks(),
            MakeClearButton(OnDetachText));
        return Ui.Box(row, height / 2).Background(Theme.SelectedCode)
            .Padding(12, 0, 4, 0).Sized(height: height)
            .Align(HorizontalAlignment.Left).Margin(12, 12, 12, 0);
    }

    private static Button MakeClearButton(Action action)
    {
        const double size = 24;
        Icon icon = Ui.Icon("xmark", 11, 1.8).Foreground(Theme.Soft).Align(HorizontalAlignment.Center);
        Border label = Ui.Box(icon).Background(Theme.Clear).Sized(size, size);
        return Buttons.Plain(label, action).Named("Remove from this message").Tip("Remove from this message");
    }
}

/// <summary>Shows the chosen agent and model. Opens the list of all of them.</summary>
public sealed class ModelButton : View
{
    public const string MenuName = "Agent and model";
    private const double ListWidth = 440;
    private const double ListHeight = 640;

    private readonly Func<AgentChoice?> agent;

    public ModelButton(
        Func<AgentChoice?> agent, Action<AgentChoice> onChoose, bool showsModel = true, bool hasBorder = false,
        bool opensAbove = false, Action? onClose = null)
    {
        this.agent = agent;
        TextBlock agentName = new TextBlock().Foreground(Theme.Ink)
            .Watch(text => text.Text = AgentName() ?? "Choose an agent");
        var modelName = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        modelName.Watch(text =>
        {
            text.Text = ModelName() ?? "";
            bool isShown = showsModel && text.Text.Length > 0;
            text.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        });
        Stack label = Ui.Row(6, agentName, modelName.Shrinks(), Ui.Icon("chevron.down", 10, 1.6));

        Button button = Menus.PopupButton(MenuName, label, opener => App.Overlays.Open(new Popup
        {
            Opener = opener, Anchor = App.Overlays.PlaceOf(opener), Width = ListWidth, OpensAbove = opensAbove,
            AlignsRight = true, MaxHeight = ListHeight, HasSearchField = true, OnClose = onClose ?? (() => { }),
            // The list only makes the rows that fit in this height.
            Content = MakeList(onChoose).MaxHeight(ListHeight)
        }), hasBorder);
        Child = button.Shows(
            () => $"{MenuName}: {AgentName() ?? "None"} {ModelName()}", description => button.Named(description));
    }

    private ModelPicker MakeList(Action<AgentChoice> onChoose)
    {
        return new ModelPicker(
            agent,
            onChoose: choice =>
            {
                App.Overlays.ClosePopup();
                onChoose(choice);
            },
            onInstall: kind =>
            {
                App.Overlays.ClosePopup();
                App.Model.OfferInstallation(kind);
            },
            onSignIn: kind =>
            {
                App.Overlays.ClosePopup();
                App.Model.SignIn(kind);
            });
    }

    private string? AgentName() => agent()?.Harness.Name();

    private string? ModelName()
    {
        if (agent() is not { } choice)
        {
            return null;
        }
        return App.Model.Harness(choice.Harness)?.ModelWithId(choice.ModelId)?.ShortName;
    }
}

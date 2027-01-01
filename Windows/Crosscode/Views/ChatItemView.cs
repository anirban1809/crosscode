namespace Crosscode;

/// <summary>One entry of a chat, such as a message, a list of actions or a plan.</summary>
internal sealed class ChatItemView
{
    /// <summary>The widest message of the user.</summary>
    private const double UserColumnWidth = 560;

    private static AppModel Model => App.Model;

    private readonly Func<ChatSession> session;
    private readonly Guid sessionId;
    private readonly State<ChatItem> item;
    private readonly Guid itemId;
    private readonly ChatStatus status;
    /// <summary>
    /// False for an entry from before the chat was opened, until it is on screen. An answer that an
    /// agent is still writing then appears at once, and only the words after that come bit by bit.
    /// </summary>
    private bool isAnimated;

    private ChatItemView(Func<ChatSession> session, State<ChatItem> item, ChatStatus status, bool isNew)
    {
        this.session = session;
        this.item = item;
        this.status = status;
        sessionId = session().Id;
        itemId = item.Value.Id;
        isAnimated = isNew && Fades.AreOn;
    }

    public static Dynamic Make(Func<ChatSession> session, State<ChatItem> item, ChatStatus status, bool isNew)
    {
        var maker = new ChatItemView(session, item, status, isNew);
        Dynamic view = Dynamic.Show(maker.FindKey, _ => maker.MakeEntry());
        view.Loaded += (_, _) => maker.isAnimated = Fades.AreOn;
        return view;
    }

    /// <summary>
    /// Entries that change while the agent works update themselves, so for those only the kind counts.
    /// Null when there is nothing to show.
    /// </summary>
    private object? FindKey()
    {
        ChatItemContent content = item.Value.Content;
        switch (content)
        {
            case ChatItemContent.User or ChatItemContent.Agent or ChatItemContent.Tools or ChatItemContent.Checklist:
                return content.GetType();
            case ChatItemContent.Plan:
                return FindPlan() is null ? null : content;
            default:
                return content;
        }
    }

    /// <summary>The entry itself, with a button below it when it ends an answer.</summary>
    private UIElement? MakeEntry()
    {
        if (MakeContent() is not { } content)
        {
            return null;
        }
        if (item.Value.IsFromUser)
        {
            return content;
        }
        // The options for selected text can reach over the button.
        Panel.SetZIndex(content, 1);
        return Ui.Column(0, content, Dynamic.When(EndsFinishedAnswer, () => new AnswerActions(TextOfReply)));
    }

    /// <summary>An answer that the agent is still working on has no button yet.</summary>
    private bool EndsFinishedAnswer()
    {
        bool isInProgress = status.IsWorking && status.LastItemId == itemId;
        return !isInProgress && status.RepliesByEndOfAnswer.ContainsKey(itemId);
    }

    private string TextOfReply()
    {
        if (!status.RepliesByEndOfAnswer.TryGetValue(itemId, out Guid replyId))
        {
            return "";
        }
        ChatItem? reply = session().Items.FirstOrDefault(entry => entry.Id == replyId);
        return reply?.Content is ChatItemContent.Agent message ? new ChecklistText(message.Text).OtherText : "";
    }

    private UIElement? MakeContent()
    {
        switch (item.Value.Content)
        {
            case ChatItemContent.User:
                return MakeUserMessage();
            case ChatItemContent.Images images:
                return new SentImages(images.Pictures);
            case ChatItemContent.Code code:
                return MakeSelectedCode(code.Selection);
            case ChatItemContent.OpenFile file:
                return MakeOpenFile(file.Path);
            case ChatItemContent.Quote quote:
                return MakeQuote(quote.Quoted);
            case ChatItemContent.Agent:
                return MakeAgentMessage();
            case ChatItemContent.Tools:
                bool IsInProgress() => status.IsWorking && status.LatestItemId == itemId;
                return new ToolList(
                    Latest<ChatItemContent.Tools, ValueList<ToolUse>>(tools => tools.Uses),
                    () => session().Items.ChangedFilesByToolsNear(itemId), MakeFileLinks(),
                    IsInProgress, () => isAnimated);
            case ChatItemContent.Checklist:
                return new ChecklistView(Latest<ChatItemContent.Checklist, Checklist>(list => list.List))
                    .Entrance(isAnimated);
            case ChatItemContent.Plan:
                return MakePlan();
            case ChatItemContent.Changes changes:
                return MakeChanges(changes.Files).Entrance(isAnimated);
            case ChatItemContent.Check check:
                return MakeCheck(check.Result).Entrance(isAnimated);
            case ChatItemContent.Plugin plugin:
                return new PluginInChat(session, item.Value, plugin.Use).Entrance(isAnimated);
            case ChatItemContent.Notice notice:
                return Ui.Paragraph(notice.Text, 13, Theme.Soft).Selectable().Entrance(isAnimated);
            case ChatItemContent.Problem problem:
                return MakeProblem(problem.Text).Entrance(isAnimated);
            case ChatItemContent.SignInNeeded need:
                Button signIn = Buttons.Main(
                    need.Harness.SignInTitle(), () => Model.SignIn(need.Harness, session()), isPrimary: true);
                return Ui.Column(14, MakeProblem(need.Message), signIn.Align(HorizontalAlignment.Left))
                    .Entrance(isAnimated);
            default:
                return null;
        }
    }

    /// <summary>
    /// Reads the newest version of this entry. When it has just become something else, the view is about
    /// to go away, and gets what it had before.
    /// </summary>
    private Func<TValue> Latest<TContent, TValue>(Func<TContent, TValue> read) where TContent : ChatItemContent
    {
        TContent latest = (TContent)item.Value.Content;
        return () =>
        {
            latest = item.Value.Content as TContent ?? latest;
            return read(latest);
        };
    }

    // MARK: Messages

    private UserMessageWithActions MakeUserMessage()
    {
        Func<string> text = Latest<ChatItemContent.User, string>(message => message.Text);
        Border bubble = Ui.Box(new MarkdownText(text, selection: MakeSelection(), isAsNarrowAsText: true), Layout.CardCorner)
            .Background(Theme.Bubble).Padding(Layout.CardMargin, 11)
            .MaxWidth(UserColumnWidth).Shrinks();
        return new UserMessageWithActions(text, bubble, AskToRewind, () => status.CanRewind);
    }

    private MarkdownText MakeAgentMessage()
    {
        // A checklist in the text moves to its own entry once the message is complete.
        Func<string> text = Latest<ChatItemContent.Agent, string>(message => new ChecklistText(message.Text).OtherText);
        return new MarkdownText(
            text, selection: MakeSelection(), fileLinks: MakeFileLinks(), isAnimated: () => isAnimated);
    }

    private MarkdownFileLinks MakeFileLinks()
    {
        return new MarkdownFileLinks(() => Model.FileNames[sessionId], link => Model.OpenFile(link, sessionId));
    }

    /// <summary>What the user selected in this message, and what they can do with it.</summary>
    private MarkdownSelection MakeSelection()
    {
        ValueList<TextSpan> Ranges()
        {
            SelectedText? selectedText = Model.SelectedText[sessionId];
            return selectedText?.ItemId == itemId ? selectedText.Ranges : [];
        }
        return new MarkdownSelection(
            Ranges,
            OnChange: (ranges, text) => Model.SelectText(text, ranges, itemId, sessionId),
            OnAdd: () => Model.AttachSelectedText(sessionId),
            OnHandOff: () => Model.HandOffSelectedText(sessionId));
    }

    private void AskToRewind()
    {
        WindowThread.Start(async () =>
            App.Overlays.Question = await RewindQuestion.Make(itemId, session(), Model));
    }

    /// <summary>Says why the work stopped.</summary>
    private static Stack MakeProblem(string text)
    {
        Icon sign = Ui.Icon("exclamationmark.triangle.fill", 15).Foreground(Theme.Bad)
            .Margin(0, 2, 0, 0).Align(vertical: VerticalAlignment.Top);
        return Ui.Row(9, sign, Ui.Paragraph(text, 13).Selectable().Grows());
    }

    // MARK: What a message is about

    /// <summary>The part of an earlier message that a message is about.</summary>
    private static FrameworkElement MakeQuote(QuotedText quote)
    {
        const int maxVisibleLines = 4;
        const double lineHeight = 19;
        TextBlock text = Ui.Paragraph(quote.Text, 13, Theme.Soft).Named($"Selected text: {quote.Text}");
        text.LineHeight = lineHeight;
        text.MaxHeight = maxVisibleLines * lineHeight;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        Border bar = Ui.Box(null, 1.5).Background(Theme.Border).Sized(width: 3).Align(HorizontalAlignment.Left);
        return Ui.Layers(bar, text.Margin(14, 0, 0, 0))
            .MaxWidth(UserColumnWidth).Align(HorizontalAlignment.Right);
    }

    /// <summary>The file that was open when a message was sent. A click opens it again.</summary>
    private static Button MakeOpenFile(string path)
    {
        Stack label = Ui.Row(6, new FileIcon(path), Ui.Text(FileTree.NameOf(path), 13, Theme.Soft).Shrinks());
        return Buttons.Plain(label, () => Model.OpenFile(path))
            .Tip(path).Named($"Open file: {path}").Align(HorizontalAlignment.Right);
    }

    /// <summary>The lines that a message is about.</summary>
    private static FrameworkElement MakeSelectedCode(CodeSelection selection)
    {
        const int maxVisibleLines = 8;
        void Open() => Model.OpenFile(selection.Path, new LineRange(selection.FirstLine, selection.LastLine));
        Stack title = Ui.Row(10,
            Ui.Text(FileTree.NameOf(selection.Path), 13).Weight(FontWeights.Medium).Shrinks(),
            Ui.Text(selection.Place, 13, Theme.Soft),
            Ui.Spacer(),
            Buttons.TextLink("Open", Open, 13));

        IReadOnlyList<string> lines = selection.Text.Lines();
        Stack code = Ui.Column(5);
        foreach (string line in lines.Take(maxVisibleLines))
        {
            code.Children.Add(MakeCodeLine(line, selection.Path));
        }
        if (lines.Count > maxVisibleLines)
        {
            code.Children.Add(
                Ui.Text($"and {lines.Count - maxVisibleLines} more lines", 12.5, Theme.Soft).Margin(0, 4, 0, 0));
        }
        Border card = Ui.Box(
                Ui.Column(0, title.Sized(height: 40).Margin(Layout.CardMargin, 0), Ui.HorizontalLine(),
                    code.Margin(Layout.CardMargin, 12)),
                Layout.CardCorner)
            .Background(Theme.CodeBlock).Bordered(Theme.Line);
        return new RightColumn(UserColumnWidth) { Child = card };
    }

    private static TextBlock MakeCodeLine(string line, string fileName)
    {
        const string tabAsSpaces = "    ";
        TextBlock text = Ui.CodeText("", 12);
        foreach (SyntaxPiece piece in SyntaxColorer.Color(line, fileName))
        {
            var run = new System.Windows.Documents.Run(piece.Text.Replace("\t", tabAsSpaces));
            run.SetResourceReference(
                System.Windows.Documents.TextElement.ForegroundProperty, Theme.ResourceKey(piece.Color));
            text.Inlines.Add(run);
        }
        return text;
    }

    // MARK: Results

    /// <summary>The files a turn changed. Opens the panel with the changes.</summary>
    private static FrameworkElement MakeChanges(ValueList<ChangedFile> files)
    {
        const int maxShownFiles = 6;
        if (files.IsEmpty)
        {
            return Ui.Text("No files changed.", 13, Theme.Soft);
        }
        string title = files.Count == 1 ? "1 file changed" : $"{files.Count} files changed";
        var isHovered = new State<bool>(false);
        Stack rows = Ui.Column(10, new FirstThatFits(
            MakeChangesHeader(title, files, isHovered, showsFolder: true, showsCounts: true),
            MakeChangesHeader(title, files, isHovered, showsFolder: false, showsCounts: true),
            MakeChangesHeader(title, files, isHovered, showsFolder: false, showsCounts: false)));
        // A single file fits in the first line, so it needs no list.
        ValueList<ChangedFile> listedFiles = files.Count == 1 ? [] : files;
        foreach (ChangedFile file in listedFiles.Take(maxShownFiles))
        {
            var path = new MiddleTrimmedText(() => file.Path, 12.5, Theme.Soft);
            rows.Children.Add(Ui.Row(8,
                path.UsingCodeFont().Grows(),
                new ChangeCounts(() => [file])));
        }
        if (files.Count > maxShownFiles)
        {
            rows.Children.Add(Ui.Text($"and {files.Count - maxShownFiles} more", color: Theme.Soft));
        }
        Border card = Ui.Box(rows, Layout.CardCorner).Bordered(Theme.Line).Background(Theme.Clear)
            .Padding(Layout.CardMargin, 12).TrackHover(isHovered);
        return Buttons.Plain(card, () => Model.ShowChanges()).Named($"{title}. Review");
    }

    private static Stack MakeChangesHeader(
        string title, ValueList<ChangedFile> files, State<bool> isHovered, bool showsFolder, bool showsCounts)
    {
        const double height = 26;
        // The whole card is the button. This only shows what a click does.
        TextBlock review = Ui.Text("Review", 13).Weight(FontWeights.Medium).Align(vertical: VerticalAlignment.Center);
        Border label = Ui.Box(review, height / 2).Padding(12, 0).Sized(height: height)
            .Watch(box => box.Background(isHovered.Value ? Theme.Selected : Theme.Bubble));
        TextBlock? fileName = null;
        if (files.Count == 1)
        {
            string path = files[0].Path;
            fileName = Ui.CodeText(showsFolder ? path : FileTree.NameOf(path), 12.5, Theme.Soft).Shrinks();
        }
        return Ui.Row(10,
            Ui.Text(title, 13).Weight(FontWeights.Medium),
            fileName,
            showsCounts ? new ChangeCounts(() => files) : null,
            Ui.Spacer(),
            label);
    }

    private Stack MakeCheck(CheckResult check)
    {
        var isShowingOutput = new State<bool>(false);
        ThemeColor color = check.Passed ? Theme.Good : Theme.Bad;
        Icon mark = Ui.Icon(check.Passed ? "checkmark" : "xmark", 12, 2.4)
            .Foreground(color).Align(HorizontalAlignment.Center);
        Dynamic? outputButton = null;
        if (check.Output.Length > 0)
        {
            outputButton = Dynamic.Show(() => isShowingOutput.Value, isShown => Buttons.TextLink(
                isShown ? "Hide output" : "Show output", () => isShowingOutput.Value = !isShown, 13));
        }
        bool CanFix() => !check.Passed && status.LatestItemId == itemId && !status.IsWorking;
        Stack row = Ui.Row(9,
            Ui.Box(mark).Sized(width: 16),
            Ui.CodeText(check.Command).Shrinks(),
            Ui.Text(check.Passed ? "passed" : "failed", 13, color),
            outputButton,
            Dynamic.When(CanFix, () => Buttons.TextLink("Ask to fix", () => Model.AskToFix(check, sessionId), 13)));
        Dynamic output = Dynamic.When(
            () => isShowingOutput.Value, () => new CodeBlock(() => check.Output).Margin(25, 0, 0, 0));
        return Ui.Column(8, row, output);
    }

    // MARK: Plans

    private CodingTask? FindPlan()
    {
        if (item.Value.Content is not ChatItemContent.Plan plan)
        {
            return null;
        }
        return session().Plans.FirstOrDefault(entry => entry.Id == plan.PlanId);
    }

    private UIElement? MakePlan()
    {
        if (FindPlan() is not { } latestPlan)
        {
            return null;
        }
        CodingTask Plan()
        {
            latestPlan = FindPlan() ?? latestPlan;
            return latestPlan;
        }
        return new PlanView(session, Plan, isAnimated).Entrance(isAnimated);
    }
}

/// <summary>Puts a card at the right. It takes all of the width, but not more than a limit.</summary>
internal sealed class RightColumn(double maxWidth) : Decorator
{
    protected override Size MeasureOverride(Size available)
    {
        double width = Math.Min(available.Width, maxWidth);
        Child.Measure(new Size(width, available.Height));
        return new Size(width, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = Math.Min(final.Width, maxWidth);
        Child.Arrange(new Rect(final.Width - width, 0, width, final.Height));
        return final;
    }
}

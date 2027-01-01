using System.Text.Json.Serialization;

namespace Crosscode.Core;

/// <summary>What one entry in a conversation says.</summary>
[JsonPolymorphic]
[JsonDerivedType(typeof(ChatItemContent.User), "user")]
[JsonDerivedType(typeof(ChatItemContent.Images), "images")]
[JsonDerivedType(typeof(ChatItemContent.Code), "code")]
[JsonDerivedType(typeof(ChatItemContent.OpenFile), "openFile")]
[JsonDerivedType(typeof(ChatItemContent.Quote), "quote")]
[JsonDerivedType(typeof(ChatItemContent.Agent), "agent")]
[JsonDerivedType(typeof(ChatItemContent.Tools), "tools")]
[JsonDerivedType(typeof(ChatItemContent.Checklist), "checklist")]
[JsonDerivedType(typeof(ChatItemContent.Plan), "plan")]
[JsonDerivedType(typeof(ChatItemContent.Changes), "changes")]
[JsonDerivedType(typeof(ChatItemContent.Check), "check")]
[JsonDerivedType(typeof(ChatItemContent.Plugin), "plugin")]
[JsonDerivedType(typeof(ChatItemContent.Notice), "notice")]
[JsonDerivedType(typeof(ChatItemContent.Problem), "problem")]
[JsonDerivedType(typeof(ChatItemContent.SignInNeeded), "signInNeeded")]
public abstract record ChatItemContent
{
    public sealed record User(string Text) : ChatItemContent;

    /// <summary>Pictures that go with the user's next message.</summary>
    public sealed record Images(ValueList<AttachedImage> Pictures) : ChatItemContent;

    /// <summary>The lines that the user's next message is about.</summary>
    public sealed record Code(CodeSelection Selection) : ChatItemContent;

    /// <summary>The path of the file that was open when the user sent their next message.</summary>
    public sealed record OpenFile(string Path) : ChatItemContent;

    /// <summary>The part of the conversation that the user's next message is about.</summary>
    public sealed record Quote(QuotedText Quoted) : ChatItemContent;

    public sealed record Agent(string Text) : ChatItemContent;

    public sealed record Tools(ValueList<ToolUse> Uses) : ChatItemContent;

    /// <summary>The parts of a long task. The agent keeps this up to date while it works.</summary>
    public sealed record Checklist(Core.Checklist List) : ChatItemContent;

    public sealed record Plan(Guid PlanId) : ChatItemContent;

    public sealed record Changes(ValueList<ChangedFile> Files) : ChatItemContent;

    public sealed record Check(CheckResult Result) : ChatItemContent;

    /// <summary>A plugin that the user opened between the messages. The agent does not see it.</summary>
    public sealed record Plugin(PluginUse Use) : ChatItemContent;

    /// <summary>Something Crosscode did, such as saving a commit.</summary>
    public sealed record Notice(string Text) : ChatItemContent;

    public sealed record Problem(string Text) : ChatItemContent;

    /// <summary>The agent stopped because the user has to sign in to it first.</summary>
    public sealed record SignInNeeded(HarnessKind Harness, string Message) : ChatItemContent;
}

/// <summary>One entry in a conversation.</summary>
public sealed record ChatItem(ChatItemContent Content)
{
    internal const string SwitchNoticeStart = "Switched to ";
    internal const string SwitchNoticeEnd = ". It gets a copy of this conversation.";

    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>True when this entry says that the work stopped before it was done.</summary>
    public bool IsProblem => Content is ChatItemContent.Problem or ChatItemContent.SignInNeeded;

    /// <summary>True for a message of the user, and for what it is about, such as pictures or lines of code.</summary>
    public bool IsFromUser => Content is ChatItemContent.User or ChatItemContent.Images or ChatItemContent.Code
        or ChatItemContent.OpenFile or ChatItemContent.Quote;

    /// <summary>
    /// True when this entry is not a part of what the agent answers. Notices are about what the user did.
    /// </summary>
    internal bool EndsAnswer => IsFromUser || Content is ChatItemContent.Notice or ChatItemContent.Plugin;

    /// <summary>Edits after this entry belong to another list of changes.</summary>
    internal bool EndsEdits => Content is ChatItemContent.User or ChatItemContent.Changes;

    /// <summary>True when this entry says that another agent took over.</summary>
    internal bool IsSwitchNotice
    {
        get
        {
            return Content is ChatItemContent.Notice notice
                && notice.Text.StartsWith(SwitchNoticeStart, StringComparison.Ordinal)
                && notice.Text.EndsWith(SwitchNoticeEnd, StringComparison.Ordinal);
        }
    }
}

public enum ToolUseKind
{
    Read,
    Edit,
    Command,
    Search,
    Other
}

public enum ToolUseStatus
{
    Running,
    Done,
    Failed
}

/// <summary>One thing the agent did, such as reading a file or running a command.</summary>
/// <param name="Details">The command or its output, shown when the user opens the entry.</param>
public sealed record ToolUse(
    string Id, ToolUseKind Kind, string Title, string Details = "", ToolUseStatus Status = ToolUseStatus.Running);

[method: JsonConstructor]
public sealed record ChangedFile(string Path, int AddedCount, int RemovedCount)
{
    public ChangedFile(FileDiff file) : this(file.Path, file.AddedCount, file.RemovedCount)
    {
    }
}

/// <summary>One message to an agent in a conversation.</summary>
public sealed record ChatTurn(string Message, bool CanEditFiles, string Folder, string? ModelId, string? SessionId)
{
    /// <summary>Null means that the agent uses its own setting.</summary>
    public EffortLevel? Effort { get; init; }

    public ValueMap<string, string> ExtraEnvironment { get; init; } = ValueMap<string, string>.Empty;

    /// <summary>Pictures that go with the message.</summary>
    public ValueList<string> ImagePaths { get; init; } = [];

    public TurnPermissions Permissions { get; init; } = new();

    /// <summary>True when the user can see a checklist, so that the agent should keep one for a long task.</summary>
    public bool ShouldKeepChecklist { get; init; }

    /// <summary>The mode from the user, limited to what this agent can do and this turn allows.</summary>
    internal PermissionMode PermissionModeFor(HarnessKind harness)
    {
        return Permissions.Mode.Adjusted(harness, CanEditFiles ? SessionMode.Edit : SessionMode.Ask);
    }

    /// <summary>
    /// The message, with the request for a checklist. Every message has it, because agents forget
    /// what was said long ago, and because older conversations started without it.
    ///
    /// The request comes last, because some agents only start a skill when its name is at the very start.
    /// </summary>
    internal string MessageWithChecklistRequest
    {
        get
        {
            if (!ShouldKeepChecklist)
            {
                return Message;
            }
            string request = Checklist.Request("todo or plan");
            return string.Join("\n\n", Message, request, Checklist.RequestForText);
        }
    }
}

/// <summary>What an agent reports while it answers.</summary>
public abstract record ChatEvent
{
    /// <summary>A few more characters of the message being written.</summary>
    public sealed record TextAdded(string Text) : ChatEvent;

    /// <summary>A complete message. It replaces the characters that came before it.</summary>
    public sealed record TextFinished(string Text) : ChatEvent;

    public sealed record ToolStarted(ToolUse Tool) : ChatEvent;

    /// <param name="NewTitle">
    /// For agents that only say what they did when it is done. Null keeps the title as it is.
    /// </param>
    public sealed record ToolFinished(string Id, string Output, bool Failed, string? NewTitle = null) : ChatEvent;

    /// <summary>The agent made a checklist or changed it. This is always the whole list.</summary>
    public sealed record ChecklistChanged(Checklist Checklist) : ChatEvent;

    /// <summary>
    /// A short description for places that don't show the whole conversation.
    /// Null for events that say nothing new.
    /// </summary>
    internal string? Activity => this switch
    {
        TextFinished finished => TextTools.Shorten(finished.Text),
        ToolStarted started => started.Tool.Title,
        ChecklistChanged changed => changed.Checklist.CurrentItem?.Title,
        _ => null
    };
}

/// <param name="ContextUsage">Null when the agent did not report it.</param>
public sealed record ChatReply(string? SessionId, ValueList<UsageLimit> Limits, ContextUsage? ContextUsage = null);

public interface IChatAgent
{
    /// <summary>onEvent can be called on any thread.</summary>
    Task<ChatReply> Chat(ChatTurn turn, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default);
}

/// <summary>What can be done with the entries of a conversation. Each change returns the new list.</summary>
public static class ChatItems
{
    /// <summary>
    /// The last entry that is not a plugin. Null when there is none. The user can open a plugin while the
    /// agent is still writing. The agent then goes on in its own entry, above the plugin.
    /// </summary>
    public static ChatItem? LatestMessage(this ValueList<ChatItem> items)
    {
        return items.LatestMessageIndex() is { } index ? items[index] : null;
    }

    private static int? LatestMessageIndex(this ValueList<ChatItem> items)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Content is not ChatItemContent.Plugin)
            {
                return i;
            }
        }
        return null;
    }

    /// <summary>Adds what the agent reported to the end of the conversation.</summary>
    /// <param name="isMessageOpen">True while the latest entry is a message that is still being written.</param>
    public static ValueList<ChatItem> Apply(
        this ValueList<ChatItem> items, ChatEvent chatEvent, ref bool isMessageOpen)
    {
        switch (chatEvent)
        {
            case ChatEvent.TextAdded added:
                if (isMessageOpen && items.LatestContent() is ChatItemContent.Agent openMessage)
                {
                    return items.ReplacingLatestContent(new ChatItemContent.Agent(openMessage.Text + added.Text));
                }
                isMessageOpen = true;
                return items.Adding(new ChatItem(new ChatItemContent.Agent(added.Text)));

            case ChatEvent.TextFinished finished:
                return items.FinishMessage(finished.Text, ref isMessageOpen);

            case ChatEvent.ToolStarted started:
                isMessageOpen = false;
                if (items.LatestContent() is ChatItemContent.Tools tools)
                {
                    return items.ReplacingLatestContent(new ChatItemContent.Tools(tools.Uses.Adding(started.Tool)));
                }
                return items.Adding(new ChatItem(new ChatItemContent.Tools([started.Tool])));

            case ChatEvent.ToolFinished finished:
                return items.FinishTool(finished);

            case ChatEvent.ChecklistChanged changed:
                var content = new ChatItemContent.Checklist(changed.Checklist);
                if (items.LatestChecklistIndex() is { } index)
                {
                    return items.Updating(index, item => item with { Content = content });
                }
                isMessageOpen = false;
                return items.Adding(new ChatItem(content));

            default:
                return items;
        }
    }

    private static ChatItemContent? LatestContent(this ValueList<ChatItem> items) => items.LatestMessage()?.Content;

    private static ValueList<ChatItem> ReplacingLatestContent(this ValueList<ChatItem> items, ChatItemContent content)
    {
        return items.LatestMessageIndex() is { } index
            ? items.Updating(index, item => item with { Content = content })
            : items;
    }

    private static ValueList<ChatItem> RemovingLatestMessage(this ValueList<ChatItem> items)
    {
        return items.LatestMessage() is { } latest ? items.RemovingWhere(item => item.Id == latest.Id) : items;
    }

    private static ValueList<ChatItem> FinishMessage(
        this ValueList<ChatItem> items, string text, ref bool isMessageOpen)
    {
        var message = new ChecklistText(text);
        bool hasOpenItem = isMessageOpen && items.LatestContent() is ChatItemContent.Agent;
        isMessageOpen = false;

        ValueList<ChatItem> result = items;
        if (message.OtherText.Length == 0 && message.Checklist is not null)
        {
            // The checklist has its own entry, so nothing is left of the message.
            if (hasOpenItem)
            {
                result = items.RemovingLatestMessage();
            }
        }
        else if (hasOpenItem)
        {
            result = items.ReplacingLatestContent(new ChatItemContent.Agent(message.OtherText));
        }
        else
        {
            result = items.Adding(new ChatItem(new ChatItemContent.Agent(message.OtherText)));
        }

        if (message.Checklist is not null)
        {
            result = result.Apply(new ChatEvent.ChecklistChanged(message.Checklist), ref isMessageOpen);
        }
        return result;
    }

    /// <summary>
    /// The entries where the user starts to speak. What a message is about comes before the message itself,
    /// so this can also be a picture or a quote.
    /// </summary>
    public static HashSet<Guid> StartsOfTurns(this ValueList<ChatItem> items)
    {
        HashSet<Guid> starts = [];
        bool isInUserMessage = false;
        foreach (ChatItem item in items)
        {
            if (item.IsFromUser && !isInUserMessage)
            {
                starts.Add(item.Id);
            }
            // Two messages in a row are two turns.
            isInUserMessage = item.IsFromUser && item.Content is not ChatItemContent.User;
        }
        return starts;
    }

    /// <summary>
    /// The last reply of each answer, by the last entry of that answer. That can be the reply itself, or
    /// something that comes after it, such as the list of changes.
    /// </summary>
    public static ValueMap<Guid, Guid> RepliesByEndOfAnswer(this ValueList<ChatItem> items)
    {
        Dictionary<Guid, Guid> replies = [];
        Guid? latestReply = null;
        for (int i = 0; i < items.Count; i++)
        {
            ChatItem item = items[i];
            if (item.EndsAnswer)
            {
                latestReply = null;
                continue;
            }
            if (item.Content is ChatItemContent.Agent)
            {
                latestReply = item.Id;
            }
            bool isLastOfAnswer = i == items.Count - 1 || items[i + 1].EndsAnswer;
            if (isLastOfAnswer && latestReply is { } reply)
            {
                replies[item.Id] = reply;
            }
        }
        return replies.ToValueMap();
    }

    /// <summary>
    /// How much each file changed, by the id of the tool that edited it. The numbers come from the next
    /// list of changes, which counts all edits of a file together, so only the last edit of each file gets them.
    /// </summary>
    /// <param name="itemId">The entry with the tools.</param>
    public static ValueMap<string, ChangedFile> ChangedFilesByToolsNear(this ValueList<ChatItem> items, Guid itemId)
    {
        if (items.IndexWhere(item => item.Id == itemId) is not { } index)
        {
            return ValueMap<string, ChangedFile>.Empty;
        }
        int end = index;
        while (end < items.Count && !items[end].EndsEdits)
        {
            end += 1;
        }
        if (end == items.Count || items[end].Content is not ChatItemContent.Changes { Files: { IsEmpty: false } files })
        {
            return ValueMap<string, ChangedFile>.Empty;
        }
        int start = index;
        while (start > 0 && !items[start - 1].EndsEdits)
        {
            start -= 1;
        }

        Dictionary<string, ChangedFile> result = [];
        HashSet<string> foundPaths = [];
        for (int i = end - 1; i >= start; i--)
        {
            if (items[i].Content is not ChatItemContent.Tools tools)
            {
                continue;
            }
            foreach (ToolUse tool in tools.Uses.Reverse())
            {
                if (tool.Kind != ToolUseKind.Edit || tool.Status != ToolUseStatus.Done)
                {
                    continue;
                }
                string[] words = tool.Title.Split([' ', '\t', '\n', ',', ':'], StringSplitOptions.RemoveEmptyEntries);
                List<ChangedFile> editedFiles =
                    files.Where(file => words.Contains(FileTree.NameOf(file.Path))).ToList();
                // With more than one, it is not clear which file the numbers are for.
                if (editedFiles.Count == 1 && foundPaths.Add(editedFiles[0].Path))
                {
                    result[tool.Id] = editedFiles[0];
                }
            }
        }
        return result.ToValueMap();
    }

    /// <summary>
    /// Where the checklist for the user's latest message is. Null when there is none.
    /// A list for an earlier message stays as it was, because it shows what was done for that one.
    /// </summary>
    private static int? LatestChecklistIndex(this ValueList<ChatItem> items)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Content is ChatItemContent.Checklist)
            {
                return i;
            }
            if (items[i].Content is ChatItemContent.User)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>The checklist for the user's latest message. Null when there is none.</summary>
    public static Checklist? LatestChecklist(this ValueList<ChatItem> items)
    {
        if (items.LatestChecklistIndex() is not { } index)
        {
            return null;
        }
        return (items[index].Content as ChatItemContent.Checklist)?.List;
    }

    private static ValueList<ChatItem> FinishTool(this ValueList<ChatItem> items, ChatEvent.ToolFinished finished)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Content is not ChatItemContent.Tools tools
                || tools.Uses.IndexWhere(use => use.Id == finished.Id) is not { } toolIndex)
            {
                continue;
            }
            ToolUse tool = tools.Uses[toolIndex];
            string details = tool.Details;
            if (finished.Output.Length > 0)
            {
                string command = tool.Details;
                details = command.Length == 0 ? finished.Output : command + "\n\n" + finished.Output;
            }
            ToolUse finishedTool = tool with
            {
                Title = finished.NewTitle ?? tool.Title,
                Status = finished.Failed ? ToolUseStatus.Failed : ToolUseStatus.Done,
                Details = details
            };
            var content = new ChatItemContent.Tools(tools.Uses.Replacing(toolIndex, finishedTool));
            return items.Updating(i, item => item with { Content = content });
        }
        return items;
    }

    /// <summary>Says that the user has to sign in first.</summary>
    /// <param name="newItemId">The id of the new entry.</param>
    public static ValueList<ChatItem> AddSignInNeeded(
        this ValueList<ChatItem> items, SignInNeededError error, out Guid newItemId)
    {
        ValueList<ChatItem> result = items;
        // Claude Code also sends the same text as a normal message. Showing it once is enough.
        if (items.LatestContent() is ChatItemContent.Agent lastMessage
            && error.Message.EndsWith(lastMessage.Text, StringComparison.Ordinal))
        {
            result = items.RemovingLatestMessage();
        }
        var newItem = new ChatItem(new ChatItemContent.SignInNeeded(error.Harness, error.Message));
        newItemId = newItem.Id;
        return result.Adding(newItem);
    }

    /// <summary>
    /// Says that another agent takes over. Only the latest of several switches in a row is kept.
    /// </summary>
    public static ValueList<ChatItem> AddSwitch(this ValueList<ChatItem> items, HarnessKind harness)
    {
        string text = ChatItem.SwitchNoticeStart + harness.Name() + ChatItem.SwitchNoticeEnd;
        return items.Adding(new ChatItem(new ChatItemContent.Notice(text))).RemoveRepeatedSwitches();
    }

    /// <summary>
    /// Removes each switch that was directly followed by another one, since nothing was said in between.
    /// </summary>
    public static ValueList<ChatItem> RemoveRepeatedSwitches(this ValueList<ChatItem> items)
    {
        List<ChatItem> keptItems = [];
        foreach (ChatItem item in items)
        {
            bool followsAnotherSwitch = keptItems.Count > 0 && keptItems[^1].IsSwitchNotice;
            if (item.IsSwitchNotice && followsAnotherSwitch)
            {
                keptItems.RemoveAt(keptItems.Count - 1);
            }
            keptItems.Add(item);
        }
        return keptItems.ToValueList();
    }

    /// <summary>Nothing is running any more, for example because the user pressed Stop.</summary>
    public static ValueList<ChatItem> CloseOpenWork(this ValueList<ChatItem> items)
    {
        List<ChatItem> closedItems = [];
        foreach (ChatItem item in items)
        {
            closedItems.Add(item with { Content = CloseOpenWork(item.Content) });
        }
        return closedItems.ToValueList();
    }

    private static ChatItemContent CloseOpenWork(ChatItemContent content)
    {
        if (content is ChatItemContent.Checklist checklist)
        {
            return new ChatItemContent.Checklist(checklist.List.StoppingCurrentWork());
        }
        if (content is not ChatItemContent.Tools tools)
        {
            return content;
        }
        List<ToolUse> closedTools = [];
        foreach (ToolUse tool in tools.Uses)
        {
            bool isRunning = tool.Status == ToolUseStatus.Running;
            closedTools.Add(isRunning ? tool with { Status = ToolUseStatus.Failed } : tool);
        }
        return new ChatItemContent.Tools(closedTools.ToValueList());
    }

    /// <summary>The file that the conversation mentioned last. Null when it did not mention any.</summary>
    public static string? LatestFilePath(this ValueList<ChatItem> items)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Content is ChatItemContent.Code code)
            {
                return code.Selection.Path;
            }
            if (items[i].Content is ChatItemContent.OpenFile openFile)
            {
                return openFile.Path;
            }
        }
        return null;
    }

    /// <summary>The messages so far as plain text, for an agent that was not there.</summary>
    public static string Transcript(this ValueList<ChatItem> items, int maxCharacters)
    {
        List<string> parts = [];
        foreach (ChatItem item in items)
        {
            if (DescribeForAgent(item.Content) is { } description)
            {
                parts.Add(description);
            }
        }
        return string.Join("\n\n", parts).Last(maxCharacters);
    }

    /// <summary>Null for entries that another agent does not need.</summary>
    private static string? DescribeForAgent(ChatItemContent content)
    {
        switch (content)
        {
            case ChatItemContent.User user:
                return $"User: {user.Text}";
            case ChatItemContent.Images images:
                string names = string.Join(", ", images.Pictures.Select(picture => picture.Name));
                return $"The user added pictures that you can't see: {names}";
            case ChatItemContent.Code code:
                return code.Selection.ExplanationForAgent;
            case ChatItemContent.OpenFile openFile:
                return $"The user had {openFile.Path} open.";
            case ChatItemContent.Quote quote:
                return quote.Quoted.ExplanationForAgent;
            case ChatItemContent.Agent agent:
                return $"Agent: {agent.Text}";
            case ChatItemContent.Checklist checklist:
                return checklist.List.ExplanationForAgent;
            default:
                return null;
        }
    }
}

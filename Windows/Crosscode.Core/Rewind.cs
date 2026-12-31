namespace Crosscode.Core;

/// <summary>
/// How the files were around the agent's answer to one message.
/// Each value is the name that git gave to a record of all files.
/// </summary>
/// <param name="After">Null while the agent is working, or when Crosscode closed before the agent was done.</param>
public sealed record FileRecord(string Before, string? After = null);

/// <summary>A message that was taken out of the conversation, so that the user can send it again.</summary>
public sealed record RewoundMessage
{
    public string Text { get; init; } = "";
    public CodeSelection? Code { get; init; }
    public QuotedText? Quote { get; init; }
    public ValueList<AttachedImage> Images { get; init; } = [];
    /// <summary>Everything that left the conversation, starting with this message.</summary>
    public ValueList<ChatItem> RemovedItems { get; init; } = [];
}

public static class Rewind
{
    /// <summary>True for an entry that is shown above the message it belongs to.</summary>
    internal static bool BelongsToNextMessage(this ChatItem item)
    {
        return item.Content is ChatItemContent.Images or ChatItemContent.Code
            or ChatItemContent.OpenFile or ChatItemContent.Quote;
    }

    // MARK: The conversation

    /// <summary>
    /// Where a message of the user starts, including the pictures and code that belong to it.
    /// Null when there is no such message.
    /// </summary>
    private static int? StartIndexOfMessage(ChatSession session, Guid messageId)
    {
        ValueList<ChatItem> items = session.Items;
        if (items.IndexWhere(item => item.Id == messageId) is not { } messageIndex)
        {
            return null;
        }
        if (items[messageIndex].Content is not ChatItemContent.User)
        {
            return null;
        }
        int startIndex = messageIndex;
        while (startIndex > 0 && items[startIndex - 1].BelongsToNextMessage())
        {
            startIndex--;
        }
        return startIndex;
    }

    /// <summary>The file records of a message and all later ones, with the oldest first.</summary>
    public static ValueList<FileRecord> FileRecordsStartingAt(this ChatSession session, Guid messageId)
    {
        if (StartIndexOfMessage(session, messageId) is not { } startIndex || session.FileRecords is null)
        {
            return [];
        }
        List<FileRecord> records = [];
        foreach (ChatItem item in session.Items.Skip(startIndex))
        {
            if (session.FileRecords.TryGetValue(item.Id, out FileRecord? record))
            {
                records.Add(record);
            }
        }
        return records.ToValueList();
    }

    /// <summary>
    /// Takes a message and everything after it out of the conversation. Returns the shorter session and
    /// the message. Null when there is no such message.
    /// </summary>
    public static (ChatSession Session, RewoundMessage Message)? RewindTo(this ChatSession session, Guid messageId)
    {
        if (StartIndexOfMessage(session, messageId) is not { } startIndex)
        {
            return null;
        }
        ValueList<ChatItem> removedItems = session.Items.Skip(startIndex).ToValueList();
        RewoundMessage message = ReadMessage(removedItems, messageId);

        ValueMap<Guid, FileRecord>? fileRecords = session.FileRecords;
        ValueList<CodingTask> plans = session.Plans;
        foreach (ChatItem item in removedItems)
        {
            fileRecords = fileRecords?.Removing(item.Id);
            if (item.Content is ChatItemContent.Plan plan)
            {
                plans = plans.RemovingWhere(task => task.Id == plan.PlanId);
            }
        }
        ChatSession shorterSession = session with
        {
            Items = session.Items.Take(startIndex).ToValueList(),
            FileRecords = fileRecords,
            Plans = plans,
            // The agent still remembers the removed messages. A new agent session gets a copy of what is left.
            AgentSessionId = null,
            ContextUsage = null
        };
        return (shorterSession, message);
    }

    private static RewoundMessage ReadMessage(ValueList<ChatItem> removedItems, Guid messageId)
    {
        var message = new RewoundMessage { RemovedItems = removedItems };
        foreach (ChatItem item in removedItems)
        {
            message = item.Content switch
            {
                ChatItemContent.Code code => message with { Code = code.Selection },
                ChatItemContent.Quote quote => message with { Quote = quote.Quoted },
                ChatItemContent.Images images => message with { Images = images.Pictures },
                ChatItemContent.User user => message with { Text = user.Text },
                _ => message
            };
            // What comes after this belongs to later messages.
            if (item.Id == messageId)
            {
                break;
            }
        }
        return message;
    }

    // MARK: The files

    /// <summary>
    /// Records how all files are right now, without making a commit. Returns the name of the record.
    /// </summary>
    public static async Task<string> RecordFiles(
        this Worktree worktree, string name, CancellationToken cancellationToken = default)
    {
        await worktree.Git.Run(["add", "--all"], cancellationToken: cancellationToken);
        string output = await worktree.Git.Run(["write-tree"], cancellationToken: cancellationToken);
        string record = output.Trim();
        // Git deletes records that nothing points to. This kind of pointer only exists in this
        // folder, so the user does not see it in their own repository.
        await worktree.Git.Run(
            ["update-ref", $"refs/worktree/crosscode/{name}", record], cancellationToken: cancellationToken);
        return record;
    }

    /// <summary>
    /// The files that the agent changed during these records, and that are not
    /// how they were at the start of the first one.
    /// </summary>
    public static async Task<ValueList<string>> FilesToRestore(
        this Worktree worktree, IReadOnlyList<FileRecord> records, CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
        {
            return [];
        }
        await worktree.Git.Run(["add", "--all"], cancellationToken: cancellationToken);
        var changedByAgent = new HashSet<string>();
        foreach (FileRecord record in records)
        {
            // Without an end, compare with the files as they are now.
            string end = record.After ?? "--cached";
            changedByAgent.UnionWith(await ChangedPaths(worktree, end, record.Before, cancellationToken));
        }
        string[] differentNow = await ChangedPaths(worktree, "--cached", records[0].Before, cancellationToken);
        return differentNow.Where(changedByAgent.Contains).ToValueList();
    }

    /// <summary>
    /// Puts back the files that the agent changed during these records.
    /// Files that only the user changed stay as they are.
    /// </summary>
    public static async Task RestoreFiles(
        this Worktree worktree, IReadOnlyList<FileRecord> records, CancellationToken cancellationToken = default)
    {
        ValueList<string> paths = await worktree.FilesToRestore(records, cancellationToken);
        if (paths.IsEmpty)
        {
            return;
        }
        // Without "literal", a name such as "[id].tsx" would be read as a pattern.
        IEnumerable<string> exactPaths = paths.Select(path => $":(top,literal){path}");
        // This also deletes files that did not exist yet at that time.
        // The list goes in as input, because it can be too long for a command.
        await worktree.Git.Run(
            [
                "restore", "--source", records[0].Before, "--staged", "--worktree",
                "--pathspec-from-file=-", "--pathspec-file-nul"
            ],
            input: string.Join("\0", exactPaths), cancellationToken: cancellationToken);
    }

    private static async Task<string[]> ChangedPaths(
        Worktree worktree, string end, string before, CancellationToken cancellationToken)
    {
        string output = await worktree.Git.Run(
            ["diff", "--name-only", "--no-renames", "--no-ext-diff", "-z", end, before],
            cancellationToken: cancellationToken);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }
}

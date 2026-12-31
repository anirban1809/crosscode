namespace Crosscode.Core;

/// <summary>
/// A message with a checklist in it. Agents without a tool for checklists write them like this:
///
/// <code>
///     ```checklist
///     - [x] Read the code
///     - [>] Change the client
///     - [ ] Run the tests
///     ```
/// </code>
///
/// The word after the marks is what makes it a checklist of the agent. A list with the same
/// boxes in an ordinary answer, such as one that the user asked for, stays part of the text.
/// </summary>
public sealed record ChecklistText
{
    internal const string BlockStart = "```checklist";
    internal const string BlockEnd = "```";
    internal const string WaitingMark = "- [ ] ";
    internal const string InProgressMark = "- [>] ";
    internal const string DoneMark = "- [x] ";

    /// <summary>The message without its checklists. Empty when there is nothing else in it.</summary>
    public string OtherText { get; }

    /// <summary>
    /// The last checklist in the message, because it is the newest. Null when there is none.
    /// </summary>
    public Checklist? Checklist { get; }

    /// <summary>Also works for a message that is still being written.</summary>
    public ChecklistText(string message)
    {
        if (!message.Contains(BlockStart, StringComparison.Ordinal))
        {
            OtherText = message;
            return;
        }
        List<string> otherLines = [];
        List<ChecklistItem> items = [];
        bool isInBlock = false;
        foreach (string line in message.Lines())
        {
            string trimmedLine = line.Trim();
            if (!isInBlock && trimmedLine == BlockStart)
            {
                isInBlock = true;
                items = [];
            }
            else if (isInBlock && trimmedLine == BlockEnd)
            {
                isInBlock = false;
            }
            else if (isInBlock)
            {
                if (ReadItem(trimmedLine) is { } item)
                {
                    items.Add(item);
                }
            }
            else
            {
                otherLines.Add(line);
            }
        }
        OtherText = string.Join("\n", otherLines).Trim();
        if (items.Count > 0)
        {
            Checklist = new Checklist(items.ToValueList());
        }
    }

    private static ChecklistItem? ReadItem(string line)
    {
        (string Mark, ChecklistItemStatus Status)[] statuses =
        [
            (WaitingMark, ChecklistItemStatus.Waiting),
            (InProgressMark, ChecklistItemStatus.InProgress),
            (DoneMark, ChecklistItemStatus.Done)
        ];
        foreach ((string mark, ChecklistItemStatus status) in statuses)
        {
            if (line.StartsWith(mark, StringComparison.OrdinalIgnoreCase))
            {
                return new ChecklistItem(line[mark.Length..], status);
            }
        }
        return null;
    }
}

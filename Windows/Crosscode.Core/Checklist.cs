using System.Text.Json.Nodes;

namespace Crosscode.Core;

public enum ChecklistItemStatus
{
    Waiting,
    InProgress,
    Done
}

public sealed record ChecklistItem(string Title, ChecklistItemStatus Status = ChecklistItemStatus.Waiting);

/// <summary>
/// The parts of a long task, which the agent ticks off while it works.
///
/// Agents send the whole list again after each change, so a new list replaces the one before.
/// </summary>
public sealed record Checklist(ValueList<ChecklistItem> Items)
{
    public int DoneCount => Items.Count(item => item.Status == ChecklistItemStatus.Done);

    /// <summary>The item that the agent works on now. Null when it works on none of them.</summary>
    public ChecklistItem? CurrentItem => Items.FirstOrDefault(item => item.Status == ChecklistItemStatus.InProgress);

    /// <summary>Nobody works on the list any more. What was not finished stays open.</summary>
    internal Checklist StoppingCurrentWork()
    {
        List<ChecklistItem> items = [];
        foreach (ChecklistItem item in Items)
        {
            bool isCurrent = item.Status == ChecklistItemStatus.InProgress;
            items.Add(isCurrent ? item with { Status = ChecklistItemStatus.Waiting } : item);
        }
        return new Checklist(items.ToValueList());
    }

    /// <summary>The list as text, for an agent that takes over the work.</summary>
    internal string ExplanationForAgent
    {
        get
        {
            List<string> lines = ["The agent's checklist:"];
            foreach (ChecklistItem item in Items)
            {
                string mark = item.Status == ChecklistItemStatus.Done ? "[x]" : "[ ]";
                lines.Add($"- {mark} {item.Title}");
            }
            return string.Join("\n", lines);
        }
    }

    // Asking for a checklist

    /// <summary>
    /// What to tell an agent, so that it keeps a checklist for long tasks and only for those.
    ///
    /// Small models skip the list unless this says exactly when to make it. Try a new wording on
    /// one of those, with the tests for checklists in LiveTests.
    /// </summary>
    internal static string Request(string toolName)
    {
        return "Instructions from the app that shows your work to the user: "
            + "the user follows long tasks on a checklist. "
            + "When a task has three or more steps, or changes several files, your very first action has to be making "
            + $"a checklist with your {toolName} tool, before you look at files or run commands. "
            + "If that tool is not loaded yet, load it first. Keep the checklist up to date while you work: "
            + "after each item, tick it off and mark the next one as in progress before you go on. "
            + "Never tick off several items at the end. Add an item when you find more work. "
            + "Do not make a checklist for a question or a small change. The user can see the checklist, "
            + "so do not repeat it in your messages.";
    }

    /// <summary>
    /// For agents that may not have a tool for this. The app reads the list from their messages instead.
    /// </summary>
    internal static readonly string RequestForText = Prompts.JoinLines(
        "If you do not have such a tool, write the checklist in a message, in exactly this form:",
        "",
        ChecklistText.BlockStart,
        $"{ChecklistText.DoneMark}An item that is done",
        $"{ChecklistText.InProgressMark}The item you work on now",
        $"{ChecklistText.WaitingMark}An item for later",
        ChecklistText.BlockEnd,
        "",
        "Write the whole list again in this form each time you finish an item, before you go on with the next one, "
            + "and once more when everything is done. The app replaces the earlier list with the new one.");

    // Reading what the agents report

    /// <summary>
    /// Reads a list in which each item has a text and one of three states.
    /// Claude Code and the agents that speak ACP both use this form.
    /// Returns null when there are no items.
    /// </summary>
    internal static Checklist? Read(IReadOnlyList<JsonObject> entries)
    {
        List<ChecklistItem> items = [];
        foreach (JsonObject entry in entries)
        {
            if (entry.Text("content") is not { } title)
            {
                continue;
            }
            ChecklistItemStatus status = entry.Text("status") switch
            {
                "completed" => ChecklistItemStatus.Done,
                "in_progress" => ChecklistItemStatus.InProgress,
                _ => ChecklistItemStatus.Waiting
            };
            items.Add(new ChecklistItem(title, status));
        }
        return items.Count == 0 ? null : new Checklist(items.ToValueList());
    }

    /// <summary>
    /// Reads the list of Codex, which only tells which items are done.
    /// Codex works from top to bottom, so while it works, the first open item is the current one.
    /// </summary>
    internal static Checklist? ReadCodex(IReadOnlyList<JsonObject> entries)
    {
        List<ChecklistItem> items = [];
        bool hasCurrentItem = false;
        foreach (JsonObject entry in entries)
        {
            if (entry.Text("text") is not { } title)
            {
                continue;
            }
            var status = ChecklistItemStatus.Waiting;
            if (entry.Flag("completed") == true)
            {
                status = ChecklistItemStatus.Done;
            }
            else if (!hasCurrentItem)
            {
                status = ChecklistItemStatus.InProgress;
                hasCurrentItem = true;
            }
            items.Add(new ChecklistItem(title, status));
        }
        return items.Count == 0 ? null : new Checklist(items.ToValueList());
    }
}

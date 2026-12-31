/// The parts of a long task, which the agent ticks off while it works.
///
/// Agents send the whole list again after each change, so a new list replaces the one before.
public struct Checklist: Codable, Equatable, Sendable {
    public struct Item: Codable, Equatable, Sendable {
        public enum Status: String, Codable, Sendable {
            case waiting
            case inProgress
            case done
        }

        public var title: String
        public var status: Status

        public init(title: String, status: Status = .waiting) {
            self.title = title
            self.status = status
        }
    }

    public var items: [Item]

    public init(items: [Item]) {
        self.items = items
    }

    public var doneCount: Int {
        return items.filter { $0.status == .done }.count
    }

    /// The item that the agent works on now. Nil when it works on none of them.
    public var currentItem: Item? {
        return items.first { $0.status == .inProgress }
    }

    /// Nobody works on the list any more. What was not finished stays open.
    mutating func stopCurrentWork() {
        for index in items.indices where items[index].status == .inProgress {
            items[index].status = .waiting
        }
    }

    /// The list as text, for an agent that takes over the work.
    var explanationForAgent: String {
        var lines = ["The agent's checklist:"]
        for item in items {
            let mark = item.status == .done ? "[x]" : "[ ]"
            lines.append("- \(mark) \(item.title)")
        }
        return lines.joined(separator: "\n")
    }
}

// MARK: Asking for a checklist

extension Checklist {
    /// What to tell an agent, so that it keeps a checklist for long tasks and only for those.
    ///
    /// Small models skip the list unless this says exactly when to make it. Try a new wording on
    /// one of those, with the tests for checklists in LiveTests.
    static func request(toolName: String) -> String {
        return """
            Instructions from the app that shows your work to the user: the user follows long tasks on a checklist. \
            When a task has three or more steps, or changes several files, your very first action has to be making \
            a checklist with your \(toolName) tool, before you look at files or run commands. \
            If that tool is not loaded yet, load it first. Keep the checklist up to date while you work: \
            after each item, tick it off and mark the next one as in progress before you go on. \
            Never tick off several items at the end. Add an item when you find more work. \
            Do not make a checklist for a question or a small change. The user can see the checklist, \
            so do not repeat it in your messages.
            """
    }

    /// For agents that may not have a tool for this. The app reads the list from their messages instead.
    static let requestForText = """
        If you do not have such a tool, write the checklist in a message, in exactly this form:

        \(ChecklistText.blockStart)
        \(ChecklistText.doneMark)An item that is done
        \(ChecklistText.inProgressMark)The item you work on now
        \(ChecklistText.waitingMark)An item for later
        \(ChecklistText.blockEnd)

        Write the whole list again in this form each time you finish an item, before you go on with the next one, \
        and once more when everything is done. The app replaces the earlier list with the new one.
        """
}

extension ChatTurn {
    /// The message, with the request for a checklist. Every message has it, because agents forget
    /// what was said long ago, and because older conversations started without it.
    ///
    /// The request comes last, because some agents only start a skill when its name is at the very start.
    var messageWithChecklistRequest: String {
        if !shouldKeepChecklist {
            return message
        }
        let request = Checklist.request(toolName: "todo or plan")
        return [message, request, Checklist.requestForText].joined(separator: "\n\n")
    }
}

// MARK: Reading what the agents report

extension Checklist {
    /// Reads a list in which each item has a text and one of three states.
    /// Claude Code and the agents that speak ACP both use this form.
    /// Returns nil when there are no items.
    static func read(_ entries: [[String: Any]]) -> Checklist? {
        var items: [Item] = []
        for entry in entries {
            guard let title = entry["content"] as? String else {
                continue
            }
            var status = Item.Status.waiting
            switch entry["status"] as? String {
            case "completed": status = .done
            case "in_progress": status = .inProgress
            default: break
            }
            items.append(Item(title: title, status: status))
        }
        return items.isEmpty ? nil : Checklist(items: items)
    }

    /// Reads the list of Codex, which only tells which items are done.
    /// Codex works from top to bottom, so while it works, the first open item is the current one.
    static func readCodex(_ entries: [[String: Any]]) -> Checklist? {
        var items: [Item] = []
        var hasCurrentItem = false
        for entry in entries {
            guard let title = entry["text"] as? String else {
                continue
            }
            var status = Item.Status.waiting
            if entry["completed"] as? Bool == true {
                status = .done
            } else if !hasCurrentItem {
                status = .inProgress
                hasCurrentItem = true
            }
            items.append(Item(title: title, status: status))
        }
        return items.isEmpty ? nil : Checklist(items: items)
    }
}

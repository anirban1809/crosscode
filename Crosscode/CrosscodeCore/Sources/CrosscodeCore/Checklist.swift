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
    static func request(toolName: String) -> String {
        return """
            When a task has several steps or takes a while, first break it down into a checklist with your \
            \(toolName) tool. Keep it up to date while you work: mark an item when you start it, and tick it off \
            as soon as it is done, not all of them at the end. Add an item when you find more work. \
            Do not make a checklist for a question or a small change. The user can see the checklist, \
            so do not repeat it in your messages. If you do not have such a tool, work without a checklist.
            """
    }
}

extension ChatTurn {
    /// The message, with the request for a checklist when the agent has not had it yet.
    ///
    /// The request comes last, because some agents only start a skill when its name is at the very start.
    var messageWithChecklistRequest: String {
        // The agent remembers the request from the first message of a conversation.
        if !shouldKeepChecklist || sessionID != nil {
            return message
        }
        return message + "\n\n" + Checklist.request(toolName: "todo or plan")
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

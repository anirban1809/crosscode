import Foundation

/// How the files were around the agent's answer to one message.
/// Each value is the name that git gave to a record of all files.
public struct FileRecord: Codable, Equatable, Sendable {
    public var before: String
    /// Nil while the agent is working, or when Crosscode closed before the agent was done.
    public var after: String?

    public init(before: String, after: String? = nil) {
        self.before = before
        self.after = after
    }
}

/// A message that was taken out of the conversation, so that the user can send it again.
public struct RewoundMessage: Equatable, Sendable {
    public var text = ""
    public var code: CodeSelection?
    public var quote: QuotedText?
    public var images: [AttachedImage] = []
    /// Everything that left the conversation, starting with this message.
    public var removedItems: [ChatItem] = []
}

extension ChatItem {
    /// True for an entry that is shown above the message it belongs to.
    var belongsToNextMessage: Bool {
        switch content {
        case .images, .code, .openFile, .quote: return true
        default: return false
        }
    }
}

extension ChatSession {
    /// Where a message of the user starts, including the pictures and code that belong to it.
    private func startIndex(ofMessage messageID: UUID) -> Int? {
        guard let messageIndex = items.firstIndex(where: { $0.id == messageID }),
              case .user = items[messageIndex].content else {
            return nil
        }
        var startIndex = messageIndex
        while startIndex > 0 && items[startIndex - 1].belongsToNextMessage {
            startIndex -= 1
        }
        return startIndex
    }

    /// The file records of a message and all later ones, with the oldest first.
    public func fileRecords(startingAt messageID: UUID) -> [FileRecord] {
        guard let startIndex = startIndex(ofMessage: messageID), let fileRecords else {
            return []
        }
        return items[startIndex...].compactMap { fileRecords[$0.id] }
    }

    /// Takes a message and everything after it out of the conversation.
    /// Returns nil, and changes nothing, when there is no such message.
    public mutating func rewind(to messageID: UUID) -> RewoundMessage? {
        guard let startIndex = startIndex(ofMessage: messageID) else {
            return nil
        }
        var message = RewoundMessage()
        message.removedItems = Array(items[startIndex...])
        for item in message.removedItems {
            switch item.content {
            case .code(let code): message.code = code
            case .quote(let quote): message.quote = quote
            case .images(let images): message.images = images
            case .user(let text): message.text = text
            default: break
            }
            // What comes after this belongs to later messages.
            if item.id == messageID {
                break
            }
        }

        items.removeSubrange(startIndex...)
        for item in message.removedItems {
            fileRecords?[item.id] = nil
            if case .plan(let planID) = item.content {
                plans.removeAll { $0.id == planID }
            }
        }
        // The agent still remembers the removed messages. A new agent session gets a copy of what is left.
        agentSessionID = nil
        contextUsage = nil
        return message
    }
}

extension Worktree {
    /// Records how all files are right now, without making a commit. Returns the name of the record.
    public func recordFiles(name: String) async throws -> String {
        try await git.run(["add", "--all"])
        let record = try await git.run(["write-tree"]).trimmingCharacters(in: .whitespacesAndNewlines)
        // Git deletes records that nothing points to. This kind of pointer only exists in this
        // folder, so the user does not see it in their own repository.
        try await git.run(["update-ref", "refs/worktree/crosscode/\(name)", record])
        return record
    }

    /// The files that the agent changed during these records, and that are not
    /// how they were at the start of the first one.
    public func filesToRestore(_ records: [FileRecord]) async throws -> [String] {
        guard let first = records.first else {
            return []
        }
        try await git.run(["add", "--all"])
        var changedByAgent: Set<String> = []
        for record in records {
            // Without an end, compare with the files as they are now.
            let end = record.after.map { [$0] } ?? ["--cached"]
            changedByAgent.formUnion(try await changedPaths(end + [record.before]))
        }
        let differentNow = try await changedPaths(["--cached", first.before])
        return differentNow.filter { changedByAgent.contains($0) }
    }

    /// Puts back the files that the agent changed during these records.
    /// Files that only the user changed stay as they are.
    public func restoreFiles(_ records: [FileRecord]) async throws {
        let paths = try await filesToRestore(records)
        guard let first = records.first, !paths.isEmpty else {
            return
        }
        // This also deletes files that did not exist yet at that time.
        // The list goes in as input, because it can be too long for a command.
        try await git.run(
            [
                "restore", "--source", first.before, "--staged", "--worktree",
                "--pathspec-from-file=-", "--pathspec-file-nul"
            ],
            // Without "literal", a name such as "[id].tsx" would be read as a pattern.
            input: paths.map { ":(top,literal)\($0)" }.joined(separator: "\0"))
    }

    private func changedPaths(_ arguments: [String]) async throws -> [String] {
        let output = try await git.run(["diff", "--name-only", "--no-renames", "--no-ext-diff", "-z"] + arguments)
        return output.split(separator: "\0").map { String($0) }
    }
}

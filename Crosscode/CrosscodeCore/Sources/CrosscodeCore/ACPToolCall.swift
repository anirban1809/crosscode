import Foundation

/// Something the agent does with a tool, such as editing a file.
/// Agents may send this in parts, so each new part is added to what is already known.
struct ACPToolCall {
    let id: String
    private var fields: [String: Any]

    init(id: String, fields: [String: Any]) {
        self.id = id
        self.fields = fields
    }

    /// Newer values replace older ones. Everything that is not mentioned stays.
    mutating func add(_ newFields: [String: Any]) {
        for (name, value) in newFields where !(value is NSNull) {
            fields[name] = value
        }
    }

    var kind: String { return fields["kind"] as? String ?? "" }
    var title: String? { return fields["title"] as? String }
    /// What the agent passes to the tool. Each agent has its own names for these.
    var input: [String: Any] { return fields["rawInput"] as? [String: Any] ?? [:] }

    // MARK: Progress

    private var status: String? { return fields["status"] as? String }
    var hasFailed: Bool { return status == "failed" }
    var isFinished: Bool { return status == "completed" || hasFailed }
    var isWaiting: Bool { return status == "pending" }

    /// Some agents announce a tool before they know what they will do with it.
    var hasNoDetailsYet: Bool {
        if status == nil && kind.isEmpty {
            return true
        }
        return isWaiting && input.isEmpty && filePath.isEmpty
    }

    /// The text that the tool gave back.
    var output: String {
        var text = ""
        for part in contentParts {
            let content = part["content"] as? [String: Any]
            let partText = content?["text"] as? String ?? ""
            if !repeatsInput(partText) {
                text += partText
            }
        }
        return text.replacingOccurrences(of: "\r\n", with: "\n")
    }

    /// Muse Code puts the command or the file in a code block before the output.
    /// The conversation already shows it.
    private func repeatsInput(_ text: String) -> Bool {
        let codeBlockMark = "```\n"
        guard text.hasPrefix(codeBlockMark), text.hasSuffix("\n```") else {
            return false
        }
        let code = text.dropFirst(codeBlockMark.count).dropLast(codeBlockMark.count)
        return input.values.contains { $0 as? String == String(code) }
    }

    private var contentParts: [[String: Any]] {
        return fields["content"] as? [[String: Any]] ?? []
    }

    // MARK: Files

    struct FileChange {
        var path: String
        var oldText: String
        var newText: String
    }

    var fileChanges: [FileChange] {
        var changes: [FileChange] = []
        for part in contentParts where part["type"] as? String == "diff" {
            let path = part["path"] as? String ?? ""
            if path.isEmpty {
                // Kiro sends an empty change first, and the real one later.
                continue
            }
            let change = FileChange(
                path: path,
                oldText: part["oldText"] as? String ?? "",
                newText: part["newText"] as? String ?? "")
            changes.append(change)
        }
        return changes
    }

    private var locationPaths: [String] {
        let locations = fields["locations"] as? [[String: Any]] ?? []
        return locations.compactMap { $0["path"] as? String }
    }

    /// The first file that the tool works with. Empty when it did not name one.
    var filePath: String { return locationPaths.first ?? "" }
    var fileName: String { return URL(fileURLWithPath: filePath).lastPathComponent }

    var changesFiles: Bool {
        return ["edit", "delete", "move"].contains(kind)
    }

    /// True for an edit that "Accept edits" allows without a question. When in doubt, this is false.
    func isEdit(inside folder: String) -> Bool {
        let paths = locationPaths + fileChanges.map { $0.path }
        if kind != "edit" || paths.isEmpty {
            return false
        }
        return paths.allSatisfy { Self.isOrdinaryFile($0, inside: folder) }
    }

    private static func isOrdinaryFile(_ path: String, inside folder: String) -> Bool {
        let parts = path.components(separatedBy: "/")
        // Git runs some of the files in its own folder as programs, so those are not ordinary edits.
        let isInGitFolder = parts.contains { $0.lowercased() == ".git" }
        if !path.hasPrefix("/") || parts.contains("..") || isInGitFolder {
            return false
        }
        guard let realPath = findRealPath(path), let realFolder = findRealPath(folder) else {
            return false
        }
        return realPath.hasPrefix(realFolder + "/") && !realPath.lowercased().contains("/.git/")
    }

    /// Follows links, because a link inside the folder can lead to a file outside of it.
    /// A new file does not exist yet, so this follows the links of the folder it will be in.
    private static func findRealPath(_ path: String) -> String? {
        if let resolvedPath = realpath(path, nil) {
            defer { free(resolvedPath) }
            return String(cString: resolvedPath)
        }
        // A link to a file that does not exist also ends up here. Nobody can tell where that leads.
        let isBrokenLink = (try? FileManager.default.destinationOfSymbolicLink(atPath: path)) != nil
        let file = URL(fileURLWithPath: path)
        if isBrokenLink || file.path == "/" {
            return nil
        }
        guard let realFolder = findRealPath(file.deletingLastPathComponent().path) else {
            return nil
        }
        return realFolder + "/" + file.lastPathComponent
    }
}

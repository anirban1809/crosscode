import Foundation

/// The answers of a language server come in as JSON: a dictionary of names and values.
/// The types in this file pick out the parts that the editor needs.
public typealias JSONObject = [String: Any]

extension TextPosition {
    init?(_ json: Any?) {
        guard let json = json as? JSONObject,
              let line = json["line"] as? Int, let character = json["character"] as? Int else {
            return nil
        }
        self.init(line: line, character: character)
    }

    var json: JSONObject { return ["line": line, "character": character] }
}

extension TextRange {
    init?(_ json: Any?) {
        guard let json = json as? JSONObject,
              let start = TextPosition(json["start"]), let end = TextPosition(json["end"]) else {
            return nil
        }
        self.init(start: start, end: end)
    }
}

/// Something that is wrong in a file.
public struct CodeProblem: Equatable, Identifiable, Sendable {
    /// The numbers are the ones that language servers use.
    public enum Severity: Int, Sendable {
        case error = 1
        case warning = 2
        case information = 3
    }

    public let id = UUID()
    public var range: TextRange
    public var severity: Severity
    public var message: String

    public init(range: TextRange, severity: Severity, message: String) {
        self.range = range
        self.severity = severity
        self.message = message
    }

    /// Nil for a hint, the least important kind. Those would underline code that works fine.
    init?(_ json: JSONObject) {
        guard let range = TextRange(json["range"]), let message = json["message"] as? String,
              let severity = Severity(rawValue: json["severity"] as? Int ?? Severity.error.rawValue) else {
            return nil
        }
        self.init(range: range, severity: severity, message: message)
    }

    /// Example: 12, for a problem on the twelfth line.
    public var lineNumber: Int { return range.start.line + 1 }

    public static func == (first: CodeProblem, second: CodeProblem) -> Bool {
        return first.range == second.range && first.severity == second.severity && first.message == second.message
    }
}

/// Replaces a part of a file.
public struct TextEdit: Equatable, Sendable {
    public var range: TextRange
    public var newText: String

    init?(_ json: Any?) {
        guard let json = json as? JSONObject,
              let range = TextRange(json["range"]), let newText = json["newText"] as? String else {
            return nil
        }
        self.range = range
        self.newText = newText
    }

    static func list(_ json: Any?) -> [TextEdit] {
        let items = json as? [Any] ?? []
        return items.compactMap { TextEdit($0) }
    }
}

/// A name that the user may want to type next.
public struct Completion: Identifiable, @unchecked Sendable {
    public let id = UUID()
    /// What the list shows. Example: "Println(a ...any)"
    public var label: String
    /// Example: "func(a ...any) (n int, err error)"
    public var details: String
    /// What the typed letters are compared with.
    public var searchedText: String
    /// The server's own order: the best suggestion comes first in the alphabet.
    var sortText: String
    public var newText: String
    /// The text to replace. Nil means the word before the cursor.
    public var range: TextRange?
    /// Changes in other places of the file, such as an import at the top.
    public var otherEdits: [TextEdit]
    /// The whole answer, to ask the server for the rest of it.
    let json: JSONObject

    init?(_ json: JSONObject) {
        guard let label = json["label"] as? String else {
            return nil
        }
        // The other format has places to fill in, such as "for ${1:item} in". Crosscode does not support those.
        let plainTextFormat = 1
        let isPlainText = json["insertTextFormat"] as? Int ?? plainTextFormat == plainTextFormat
        let edit = TextEdit(json["textEdit"])

        self.json = json
        self.label = label.trimmingCharacters(in: .whitespaces)
        details = json["detail"] as? String ?? ""
        searchedText = json["filterText"] as? String ?? self.label
        sortText = json["sortText"] as? String ?? self.label
        range = edit?.range
        otherEdits = TextEdit.list(json["additionalTextEdits"])
        if isPlainText {
            newText = edit?.newText ?? json["insertText"] as? String ?? self.label
        } else {
            newText = searchedText
        }
    }

    static func list(_ json: Any?) -> [Completion] {
        // Some servers send only the list, others put it in a dictionary.
        let items = json as? [JSONObject] ?? (json as? JSONObject)?["items"] as? [JSONObject] ?? []
        let completions = items.compactMap { Completion($0) }
        return completions.sorted { $0.sortText < $1.sortText }
    }

    /// The suggestions that fit what the user has typed so far, with the best ones first.
    public static func matching(_ typedText: String, in completions: [Completion]) -> [Completion] {
        let typed = typedText.lowercased()
        var startsWithTyped: [Completion] = []
        var containsTyped: [Completion] = []
        for completion in completions {
            let name = completion.searchedText.lowercased()
            if name.hasPrefix(typed) {
                startsWithTyped.append(completion)
            } else if hasLetters(of: typed, inOrder: name) {
                containsTyped.append(completion)
            }
        }
        return startsWithTyped + containsTyped
    }

    /// Example: "rdall" is in "readAll", because its letters come in the same order.
    private static func hasLetters(of typed: String, inOrder name: String) -> Bool {
        var missing = Substring(typed)
        for letter in name where letter == missing.first {
            missing = missing.dropFirst()
        }
        return missing.isEmpty
    }
}

/// A place in a file, which may be outside the project.
public struct CodeLocation: Equatable, Sendable {
    /// The full path on this Mac.
    public var file: String
    public var range: TextRange

    init?(_ json: JSONObject) {
        // Servers have two ways to describe a place, with different names for the same things.
        guard let address = json["uri"] as? String ?? json["targetUri"] as? String,
              let file = LanguageServer.path(ofAddress: address),
              let range = TextRange(json["range"] ?? json["targetSelectionRange"]) else {
            return nil
        }
        self.file = file
        self.range = range
    }

    static func first(in json: Any?) -> CodeLocation? {
        if let single = json as? JSONObject {
            return CodeLocation(single)
        }
        let locations = json as? [JSONObject] ?? []
        return locations.first.flatMap { CodeLocation($0) }
    }
}

/// The explanation that appears when the pointer rests on a name.
enum HoverText {
    /// Servers can send plain text, code with the name of its language, or a list of those.
    static func read(_ contents: Any?) -> String {
        if let text = contents as? String {
            return text
        }
        if let parts = contents as? [Any] {
            let texts = parts.map { read($0) }
            return texts.filter { !$0.isEmpty }.joined(separator: "\n\n")
        }
        guard let part = contents as? JSONObject, let text = part["value"] as? String else {
            return ""
        }
        if let language = part["language"] as? String, !text.isEmpty {
            return "```\(language)\n\(text)\n```"
        }
        return text
    }
}

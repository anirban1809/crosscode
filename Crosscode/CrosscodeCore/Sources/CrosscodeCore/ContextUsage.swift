import Foundation

/// How much of a conversation fits in the agent's memory, and what fills it.
/// Everything here is counted in tokens, the small pieces of text that a model reads.
public struct ContextUsage: Codable, Equatable, Sendable {
    /// One thing that takes up space, such as the messages.
    public struct Part: Codable, Equatable, Identifiable, Sendable {
        public enum Kind: String, Codable, Sendable {
            case used
            /// Kept free, so that the agent has room to summarize the conversation.
            case buffer
            /// Only loaded when the agent needs it, so it takes up no space yet.
            case deferred
        }

        public var id: String
        public var name: String
        public var tokens: Int
        public var kind: Kind

        public init(id: String, name: String, tokens: Int, kind: Kind) {
            self.id = id
            self.name = name
            self.tokens = tokens
            self.kind = kind
        }
    }

    public var usedTokens: Int
    public var maxTokens: Int
    /// Empty when the agent only reports the total.
    public var parts: [Part]
    /// The agent summarizes older messages when the conversation gets this long. Nil when it did not say.
    public var compactsAtTokens: Int?

    public init(usedTokens: Int, maxTokens: Int, parts: [Part] = [], compactsAtTokens: Int? = nil) {
        self.usedTokens = usedTokens
        self.maxTokens = maxTokens
        self.parts = parts
        self.compactsAtTokens = compactsAtTokens
    }

    public var usedPercent: Double { return percent(of: usedTokens) }

    public var freeTokens: Int {
        let buffer = parts(of: .buffer).reduce(0) { $0 + $1.tokens }
        return max(maxTokens - usedTokens - buffer, 0)
    }

    public func percent(of tokens: Int) -> Double {
        return maxTokens > 0 ? Double(tokens) / Double(maxTokens) * 100 : 0
    }

    public func parts(of kind: Part.Kind) -> [Part] {
        return parts.filter { $0.kind == kind && $0.tokens > 0 }
    }

    /// Examples: 850 becomes "850", 172600 becomes "172.6K" and 1000000 becomes "1M".
    public static func shortNumber(_ tokens: Int) -> String {
        let thousand = 1_000.0
        // From here on, the number would be rounded to "1000K".
        let firstMillion = 999_950
        if tokens < Int(thousand) {
            return "\(tokens)"
        }
        let isMillions = tokens >= firstMillion
        let number = Double(tokens) / (isMillions ? thousand * thousand : thousand)
        let text = String(format: "%.1f", number)
        let shortText = text.hasSuffix(".0") ? String(text.dropLast(2)) : text
        return shortText + (isMillions ? "M" : "K")
    }

    // MARK: Claude Code

    static let claudeRequestID = "context-usage"

    /// Asks Claude Code what fills its context. It counts that itself, without using a model.
    static var claudeRequest: [String: Any] {
        return [
            "type": "control_request", "request_id": claudeRequestID,
            "request": ["subtype": "get_context_usage", "detail": "summary"]
        ]
    }

    /// Returns nil for answers to other questions, and when this version can't tell.
    static func readClaudeCode(_ event: [String: Any]) -> ContextUsage? {
        let outer = event["response"] as? [String: Any]
        guard outer?["request_id"] as? String == claudeRequestID,
              let answer = outer?["response"] as? [String: Any],
              let usedTokens = answer["totalTokens"] as? Int,
              let maxTokens = answer["maxTokens"] as? Int, maxTokens > 0 else {
            return nil
        }
        var parts: [Part] = []
        for entry in answer["categories"] as? [[String: Any]] ?? [] {
            // Free space is left out here, because it follows from the other numbers.
            guard let id = entry["id"] as? String, let name = entry["name"] as? String,
                  let tokens = entry["tokens"] as? Int,
                  let kind = Part.Kind(rawValue: entry["kind"] as? String ?? "") else {
                continue
            }
            parts.append(Part(id: id, name: name, tokens: tokens, kind: kind))
        }
        let compactsByItself = answer["isAutoCompactEnabled"] as? Bool ?? false
        return ContextUsage(
            usedTokens: usedTokens, maxTokens: maxTokens, parts: parts,
            compactsAtTokens: compactsByItself ? answer["autoCompactThreshold"] as? Int : nil)
    }

    // MARK: Codex

    /// Codex does not print this, but writes it to the file where it keeps the conversation.
    static func readCodex(sessionID: String, environment: [String: String]) -> ContextUsage? {
        let home = environment["CODEX_HOME"] ?? NSHomeDirectory() + "/.codex"
        let sessionsFolder = URL(fileURLWithPath: home).appendingPathComponent("sessions")
        let files = FileManager.default.enumerator(at: sessionsFolder, includingPropertiesForKeys: nil)
        while let file = files?.nextObject() as? URL {
            if file.lastPathComponent.hasSuffix("-\(sessionID).jsonl") {
                return readCodexFile(file)
            }
        }
        return nil
    }

    static func readCodexFile(_ file: URL) -> ContextUsage? {
        // A long conversation is a large file, and only its last count matters.
        let maxBytes: UInt64 = 2_000_000
        guard let handle = try? FileHandle(forReadingFrom: file) else {
            return nil
        }
        defer { try? handle.close() }
        guard let size = try? handle.seekToEnd() else {
            return nil
        }
        try? handle.seek(toOffset: size > maxBytes ? size - maxBytes : 0)
        guard let data = try? handle.readToEnd() else {
            return nil
        }
        for line in String(decoding: data, as: UTF8.self).split(separator: "\n").reversed()
        where line.contains("\"token_count\"") {
            let details = readJSONObject(String(line))?["payload"] as? [String: Any]
            let info = details?["info"] as? [String: Any]
            let lastUsage = info?["last_token_usage"] as? [String: Any]
            if details?["type"] as? String == "token_count",
               let usedTokens = lastUsage?["total_tokens"] as? Int,
               let maxTokens = info?["model_context_window"] as? Int, maxTokens > 0 {
                return ContextUsage(usedTokens: usedTokens, maxTokens: maxTokens)
            }
        }
        return nil
    }
}

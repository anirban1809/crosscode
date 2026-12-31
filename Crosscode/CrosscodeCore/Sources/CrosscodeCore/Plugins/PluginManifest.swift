import Foundation

/// What is in the plugin.json file of a plugin: its name, where it opens and what it may do.
public struct PluginManifest: Codable, Equatable, Sendable {
    public enum Kind: String, Codable, CaseIterable, Sendable {
        /// Shows controls that its script describes.
        case ui
        /// Starts a conversation with instructions of its own.
        case chat
    }

    public enum Place: String, Codable, Sendable {
        case page
        case panel
    }

    /// One question of the form that a chat plugin starts with.
    public struct Question: Codable, Equatable, Sendable {
        public enum Kind: String, Codable, Sendable {
            case text
            case longText
            case choice
        }

        public var label: String
        public var kind: Kind
        public var example: String?
        public var options: [String]?

        public init(label: String, kind: Kind, example: String? = nil, options: [String]? = nil) {
            self.label = label
            self.kind = kind
            self.example = example
            self.options = options
        }
    }

    /// Who made the plugin.
    public struct Author: Codable, Equatable, Sendable {
        public var name: String
        public var email: String?
        public var website: String?

        public init(name: String, email: String? = nil, website: String? = nil) {
            self.name = name
            self.email = email
            self.website = website
        }

        public init(from decoder: Decoder) throws {
            // Many other kinds of packages have only a name here, so agents write that too.
            if let onlyName = try? decoder.singleValueContainer().decode(String.self) {
                name = onlyName
                return
            }
            let values = try decoder.container(keyedBy: CodingKeys.self)
            name = try values.decode(String.self, forKey: .name)
            email = try values.decodeIfPresent(String.self, forKey: .email)
            website = try values.decodeIfPresent(String.self, forKey: .website)
        }
    }

    /// The newest version of plugin.json that this app understands.
    public static let latestVersion = 1

    /// The version of the format of plugin.json. The version of the plugin itself is `pluginVersion`.
    public var version: Int
    public var id: String
    public var name: String
    public var description: String
    /// The name of a picture from Apple's SF Symbols. The app uses its own picture when it is missing.
    public var icon: String?
    public var kind: Kind
    public var opensIn: Place?
    public var permissions: PluginPermissions?
    /// Only for chat plugins.
    public var form: [Question]?
    /// Only for chat plugins. True when the agent may change files.
    public var canEditFiles: Bool?

    // These are only for the page about the plugin. Nil when plugin.json does not have them.

    /// Example: "1.2.0"
    public var pluginVersion: String?
    public var author: Author?
    /// A web page about the plugin.
    public var homepage: String?
    /// Example: "MIT"
    public var license: String?

    public var place: Place { return opensIn ?? .page }
    public var allowed: PluginPermissions { return permissions ?? PluginPermissions() }
    /// What the user types in the message box to open it in its own place.
    public var typedText: String { return "/" + id }
    /// What the user types in the message box to use it in the chat. See PluginMention.
    public var mentionText: String { return "@" + id }

    // MARK: Starting a conversation

    /// What a chat plugin asks before it starts. There is always at least one question.
    public var questions: [Question] {
        if let form, !form.isEmpty {
            return form
        }
        return [Question(label: "What is it about?", kind: .longText)]
    }

    /// The first message to the agent, made from the answers. Each answer belongs to the question
    /// at the same place. Nil when nothing was filled in.
    public func firstMessage(answers: [String]) -> String? {
        var parts: [String] = []
        for (question, answer) in zip(questions, answers) {
            let trimmedAnswer = answer.trimmingCharacters(in: .whitespacesAndNewlines)
            if !trimmedAnswer.isEmpty {
                parts.append("**\(question.label)**\n\(trimmedAnswer)")
            }
        }
        if parts.isEmpty {
            return nil
        }
        return parts.joined(separator: "\n\n")
    }

    // MARK: Reading

    static func read(_ data: Data) throws -> PluginManifest {
        let manifest: PluginManifest
        do {
            manifest = try JSONDecoder().decode(PluginManifest.self, from: data)
        } catch let error as DecodingError {
            throw CrosscodeError("plugin.json: " + explain(error))
        }
        if let problem = manifest.findProblem() {
            throw CrosscodeError("plugin.json: " + problem)
        }
        return manifest
    }

    private static func explain(_ error: DecodingError) -> String {
        switch error {
        case .keyNotFound(let key, _):
            return "\"\(key.stringValue)\" is missing."
        case .typeMismatch(_, let context), .valueNotFound(_, let context):
            return "\"\(place(of: context))\" has the wrong kind of value."
        case .dataCorrupted(let context):
            if context.codingPath.isEmpty {
                return "this is not valid JSON."
            }
            return "\"\(place(of: context))\" has a value that Crosscode does not know."
        @unknown default:
            return error.localizedDescription
        }
    }

    /// Example: "permissions.commands"
    private static func place(of context: DecodingError.Context) -> String {
        return context.codingPath.map { $0.stringValue }.joined(separator: ".")
    }

    // MARK: Checking

    private static let maxIDCharacters = 40

    /// The id is also the name of a folder, so it can only have plain characters.
    static func isUsable(id: String) -> Bool {
        let allowed = Set("abcdefghijklmnopqrstuvwxyz0123456789-")
        let hasOnlyAllowed = id.allSatisfy { allowed.contains($0) }
        return hasOnlyAllowed && !id.isEmpty && !id.hasPrefix("-") && id.count <= maxIDCharacters
    }

    private static func isUsable(version: String) -> Bool {
        let maxCharacters = 30
        let allowed = Set("abcdefghijklmnopqrstuvwxyz0123456789.-+")
        let hasOnlyAllowed = version.lowercased().allSatisfy { allowed.contains($0) }
        return hasOnlyAllowed && version.first?.isNumber == true && version.count <= maxCharacters
    }

    /// The address of a web page. Nil for anything else, because other addresses can open files or apps.
    public static func webPage(_ text: String) -> URL? {
        guard let url = URL(string: text), url.scheme == "https" || url.scheme == "http",
              url.host()?.isEmpty == false else {
            return nil
        }
        return url
    }

    private func findProblem() -> String? {
        if version != PluginManifest.latestVersion {
            return "\"version\" has to be \(PluginManifest.latestVersion)."
        }
        if !PluginManifest.isUsable(id: id) {
            return "\"id\" can only have small letters, numbers and dashes, such as \"release-notes\"."
        }
        if SlashCommand.find(in: typedText) != nil {
            return "\"\(id)\" is already a command of Crosscode. Choose another \"id\"."
        }
        if name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return "\"name\" is empty."
        }
        if let problem = allowed.findProblem() {
            return problem
        }
        if let pluginVersion, !PluginManifest.isUsable(version: pluginVersion) {
            return "\"pluginVersion\" has to look like \"1.2.0\"."
        }
        if let homepage, PluginManifest.webPage(homepage) == nil {
            return "\"homepage\" has to start with https://."
        }
        if let website = author?.website, PluginManifest.webPage(website) == nil {
            return "\"author.website\" has to start with https://."
        }
        for question in form ?? [] {
            let options = question.options ?? []
            if question.kind == .choice && options.isEmpty {
                return "the question \"\(question.label)\" is a choice, and a choice needs \"options\"."
            }
        }
        return nil
    }
}

/// What a plugin may do. Everything that is not in here is refused.
public struct PluginPermissions: Codable, Equatable, Sendable {
    /// May read the files of the open project.
    public var files: Bool?
    /// May ask the user's agent a question.
    public var agent: Bool?
    /// The commands it may run, by a name that its script uses.
    /// A command can have blanks that the script fills in, such as "{version}".
    public var commands: [String: [String]]?

    public init(files: Bool? = nil, agent: Bool? = nil, commands: [String: [String]]? = nil) {
        self.files = files
        self.agent = agent
        self.commands = commands
    }

    public var canReadFiles: Bool { return files == true }
    public var canAskAgent: Bool { return agent == true }

    /// The commands as the user would type them, always in the same order.
    public var commandLines: [String] {
        let allCommands = commands ?? [:]
        return allCommands.keys.sorted().map { PluginCommand.describe(allCommands[$0] ?? []) }
    }

    fileprivate func findProblem() -> String? {
        for (name, words) in commands ?? [:] {
            if let problem = PluginCommand.findProblem(in: words) {
                return "the command \"\(name)\" \(problem)"
            }
        }
        return nil
    }
}

import Foundation

/// A coding agent program that may be installed on this Mac.
public enum HarnessKind: String, Codable, CaseIterable, Identifiable, Sendable {
    case claudeCode
    case codex
    case antigravity
    case openCode
    case grokBuild
    case museCode
    case kiro
    /// Models from many companies, which all work through the Claude Code program.
    case openRouter

    public var id: String { return rawValue }

    /// The company that makes the models of this harness.
    public var provider: String {
        switch self {
        case .claudeCode: return "Anthropic"
        case .codex: return "OpenAI"
        case .antigravity: return "Google"
        case .openCode: return "OpenCode"
        case .grokBuild: return "xAI"
        case .museCode: return "Meta"
        case .kiro: return "Kiro"
        case .openRouter: return "OpenRouter"
        }
    }

    public var name: String {
        switch self {
        case .claudeCode: return "Claude Code"
        case .codex: return "Codex"
        case .antigravity: return "Antigravity"
        case .openCode: return "OpenCode"
        case .grokBuild: return "Grok Build"
        case .museCode: return "Muse Code"
        case .kiro: return "Kiro"
        case .openRouter: return "OpenRouter"
        }
    }

    /// The agent whose program does the work. Its settings and skills count.
    public var programOwner: HarnessKind {
        return self == .openRouter ? .claudeCode : self
    }

    /// True when the user adds a key in Settings instead of signing in with the program.
    public var usesAPIKey: Bool { return self == .openRouter }

    /// For a button next to the name of the agent.
    public var shortSignInTitle: String { return usesAPIKey ? "Add key" : "Sign in" }

    /// For a button that stands alone.
    public var signInTitle: String {
        return usesAPIKey ? "Add a key for \(name)" : "Sign in to \(name)"
    }

    public var commandName: String {
        switch self {
        case .claudeCode, .openRouter: return "claude"
        case .codex: return "codex"
        case .antigravity: return "agy"
        case .openCode: return "opencode"
        case .grokBuild: return "grok"
        case .museCode: return "muse"
        case .kiro: return "kiro-cli"
        }
    }

    /// A word in the name of this provider's small, fast models.
    /// Every new version keeps the word, so this does not need a version number.
    /// Nil when the provider has no such models.
    var smallModelWord: String? {
        switch self {
        case .claudeCode, .kiro: return "haiku"
        case .codex: return "luna"
        case .antigravity, .openCode, .grokBuild, .museCode, .openRouter: return nil
        }
    }
}

/// A company that makes models.
public struct ModelCompany: Codable, Equatable, Sendable {
    /// The name that OpenRouter uses in the ids of its models, such as "moonshotai".
    public var id: String
    public var name: String

    public init(id: String, name: String) {
        self.id = id
        self.name = name
    }
}

public struct AgentModel: Codable, Identifiable, Equatable, Sendable {
    public var id: String
    public var name: String
    /// Used where space is tight, such as on the model button.
    public var shortName: String
    public var details: String
    public var isDefault: Bool
    /// Older models are listed separately so the main list stays short.
    public var isOlder: Bool
    /// From low to high. Empty when the effort of this model can't be changed.
    public var effortLevels: [EffortLevel]
    /// Nil when all models of the agent are from the same company.
    public var company: ModelCompany?
    /// How long a conversation can get. Nil when the agent knows this itself.
    public var contextTokens: Int?
    /// How long one answer can get. Nil when it is not known.
    public var maxAnswerTokens: Int?

    public init(
        id: String, name: String, shortName: String, details: String, isDefault: Bool, isOlder: Bool,
        effortLevels: [EffortLevel] = [], company: ModelCompany? = nil, contextTokens: Int? = nil,
        maxAnswerTokens: Int? = nil
    ) {
        self.id = id
        self.name = name
        self.shortName = shortName
        self.details = details
        self.isDefault = isDefault
        self.isOlder = isOlder
        self.effortLevels = effortLevels
        self.company = company
        self.contextTokens = contextTokens
        self.maxAnswerTokens = maxAnswerTokens
    }

    /// Whether every word of the search is in the name, the id or the company of this model.
    public func matches(search: String) -> Bool {
        let text = [name, id, company?.name ?? ""].joined(separator: " ")
        for word in search.split(separator: " ") where !text.localizedCaseInsensitiveContains(word) {
            return false
        }
        return true
    }
}

/// Which agent does the work, with which model, and how hard it thinks.
public struct AgentChoice: Codable, Equatable, Sendable {
    public var harness: HarnessKind
    public var modelID: String?
    /// Nil means that the agent uses its own setting.
    public var effort: EffortLevel?

    public init(harness: HarnessKind, modelID: String? = nil, effort: EffortLevel? = nil) {
        self.harness = harness
        self.modelID = modelID
        self.effort = effort
    }

    /// Chooses another model. Keeps the effort if the new model has that level too.
    public func switched(to model: AgentModel, of harness: HarnessKind) -> AgentChoice {
        var newChoice = AgentChoice(harness: harness, modelID: model.id)
        if let effort, model.effortLevels.contains(effort) {
            newChoice.effort = effort
        }
        return newChoice
    }
}

/// What Crosscode knows about one harness right now.
public struct HarnessInfo: Identifiable, Equatable, Sendable {
    public enum Status: Equatable, Sendable {
        case loading
        case ready
        case notInstalled
        /// The agent can't list its models until the user signs in.
        case signInNeeded
        case unavailable(String)
    }

    public var kind: HarnessKind
    public var status: Status
    public var models: [AgentModel]
    /// The limits of the plan. Empty until the agent reports them.
    public var limits: [UsageLimit]

    public var id: String { return kind.rawValue }

    /// The limit that is closest to stopping the agent decides how much is used.
    public var usedPercent: Double? {
        return limits.map { $0.usedPercent }.max()
    }

    /// The average of the agents that have reported their usage, or nil when none has.
    /// Each agent has its own plan, so there is no shared limit to ask for.
    public static func overallUsedPercent(of harnesses: [HarnessInfo]) -> Double? {
        let reported = harnesses.filter { $0.isReady }.compactMap { $0.usedPercent }
        if reported.isEmpty {
            return nil
        }
        let sum = reported.reduce(0, +)
        return sum / Double(reported.count)
    }

    public init(kind: HarnessKind, status: Status, models: [AgentModel] = [], limits: [UsageLimit] = []) {
        self.kind = kind
        self.status = status
        self.models = models
        self.limits = limits
    }

    public var isReady: Bool { return status == .ready }

    public var defaultModel: AgentModel? {
        if let model = models.first(where: { $0.isDefault }) {
            return model
        }
        return models.first
    }

    /// The model for small jobs, such as naming a session. Nil when the account has none.
    /// Agents without small models do these with their default model and little effort.
    public var smallModel: AgentModel? {
        guard let word = kind.smallModelWord else {
            return defaultModel
        }
        let smallModels = models.filter { $0.id.lowercased().contains(word) }
        if let currentModel = smallModels.first(where: { !$0.isOlder }) {
            return currentModel
        }
        return smallModels.first
    }

    /// The model for small jobs in a session that uses the chosen model.
    /// On OpenRouter and in OpenCode, another model can be from another company, or cost money
    /// when the chosen one is free. So the chosen model does the small jobs too.
    public func smallModel(for choice: AgentChoice) -> AgentModel? {
        if kind == .openRouter || kind == .openCode {
            return model(withID: choice.modelID)
        }
        return smallModel
    }

    public func model(withID modelID: String?) -> AgentModel? {
        guard let modelID else {
            return defaultModel
        }
        return models.first { $0.id == modelID }
    }
}

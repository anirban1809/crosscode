import Foundation

/// One message to an agent.
public struct AgentTurn: Sendable {
    public var prompt: String
    /// Describes the shape of the answer, written as JSON Schema
    /// (a standard way to describe JSON data).
    public var answerSchema: String
    public var canEditFiles: Bool
    public var folder: String
    public var modelID: String?
    /// Nil means that the agent uses its own setting.
    public var effort: EffortLevel?
    /// Continues an earlier conversation when set.
    public var sessionID: String?
    public var extraEnvironment: [String: String]
    /// Pictures that go with the prompt.
    public var imagePaths: [String]
    /// True for a small question that needs no files, no tools and no follow-up.
    /// The agent then skips everything that would make the answer slower.
    public var isQuickQuestion: Bool
    public var permissions: TurnPermissions

    public init(
        prompt: String,
        answerSchema: String,
        canEditFiles: Bool,
        folder: String,
        modelID: String?,
        effort: EffortLevel? = nil,
        sessionID: String?,
        extraEnvironment: [String: String] = [:],
        imagePaths: [String] = [],
        isQuickQuestion: Bool = false,
        permissions: TurnPermissions = TurnPermissions()
    ) {
        self.prompt = prompt
        self.answerSchema = answerSchema
        self.canEditFiles = canEditFiles
        self.folder = folder
        self.modelID = modelID
        self.effort = effort
        self.sessionID = sessionID
        self.extraEnvironment = extraEnvironment
        self.imagePaths = imagePaths
        self.isQuickQuestion = isQuickQuestion
        self.permissions = permissions
    }
}

public struct AgentReply: Sendable {
    /// JSON text that follows the schema in the turn.
    public var answer: Data
    public var sessionID: String?
    public var limits: [UsageLimit]
    /// Nil when the agent did not report it.
    public var contextUsage: ContextUsage?

    public init(
        answer: Data, sessionID: String?, limits: [UsageLimit] = [], contextUsage: ContextUsage? = nil
    ) {
        self.answer = answer
        self.sessionID = sessionID
        self.limits = limits
        self.contextUsage = contextUsage
    }
}

public protocol Agent: Sendable {
    /// `onActivity` receives short descriptions of what the agent is doing.
    func run(_ turn: AgentTurn, onActivity: @escaping @Sendable (String) -> Void) async throws -> AgentReply
}

public enum AgentFactory {
    public static func makeAgent(for harness: HarnessKind) throws -> Agent & ChatAgent {
        switch harness {
        case .claudeCode:
            return ClaudeCodeAgent()
        case .codex:
            return CodexAgent()
        case .antigravity:
            return AntigravityAgent()
        case .openCode:
            return ACPAgent(program: OpenCodeRules())
        case .grokBuild:
            return ACPAgent(program: GrokRules())
        case .museCode:
            return ACPAgent(program: MuseRules())
        case .kiro:
            return ACPAgent(program: KiroRules())
        case .openRouter:
            return OpenRouterAgent()
        }
    }
}

/// Keeps the parts of an agent's output that Crosscode needs.
/// Output arrives on a background thread, so a lock protects the values.
final class ReplyBuilder: @unchecked Sendable {
    private let lock = NSLock()
    private var storedAnswer: Data?
    private var storedSessionID: String?
    private var storedLimits: [UsageLimit] = []
    private var storedContextUsage: ContextUsage?
    private var storedProblem: String?
    private var storedHarnessToSignIn: HarnessKind?
    private var storedTextBeforeEdit: [String: String] = [:]

    /// The text of files that Codex is editing now, by the id of the edit.
    var textBeforeEdit: [String: String] {
        get { lock.withLock { storedTextBeforeEdit } }
        set { lock.withLock { storedTextBeforeEdit = newValue } }
    }
    var answer: Data? {
        get { lock.withLock { storedAnswer } }
        set { lock.withLock { storedAnswer = newValue } }
    }
    var sessionID: String? {
        get { lock.withLock { storedSessionID } }
        set { lock.withLock { storedSessionID = newValue } }
    }
    var limits: [UsageLimit] {
        get { lock.withLock { storedLimits } }
        set { lock.withLock { storedLimits = newValue } }
    }
    var contextUsage: ContextUsage? {
        get { lock.withLock { storedContextUsage } }
        set { lock.withLock { storedContextUsage = newValue } }
    }
    var problem: String? {
        get { lock.withLock { storedProblem } }
        set { lock.withLock { storedProblem = newValue } }
    }
    /// The agent to sign in to, when that would solve the problem. Nil for other problems.
    var harnessToSignIn: HarnessKind? {
        get { lock.withLock { storedHarnessToSignIn } }
        set { lock.withLock { storedHarnessToSignIn = newValue } }
    }

    func makeReply(agentName: String, result: CommandResult) throws -> AgentReply {
        try checkForProblem(agentName: agentName, result: result)
        guard let answer else {
            throw CrosscodeError("\(agentName) finished without an answer. Try again.")
        }
        return AgentReply(answer: answer, sessionID: sessionID, limits: limits, contextUsage: contextUsage)
    }

    /// Throws an error when the agent did not finish its work.
    func checkForProblem(agentName: String, result: CommandResult) throws {
        if let problem {
            let message = "\(agentName) stopped: \(problem)"
            if let harnessToSignIn {
                throw SignInNeededError(harnessToSignIn, message)
            }
            throw CrosscodeError(message)
        }
        if result.exitCode != 0 {
            let reason = result.errorOutput.trimmingCharacters(in: .whitespacesAndNewlines)
            throw CrosscodeError("\(agentName) stopped with an error. \(reason)")
        }
    }
}

/// Reads one line of JSON. Returns nil for lines that are not JSON objects.
func readJSONObject(_ line: String) -> [String: Any]? {
    let value = try? JSONSerialization.jsonObject(with: Data(line.utf8))
    return value as? [String: Any]
}

func shorten(_ text: String, to limit: Int = 140) -> String {
    let oneLine = text.replacingOccurrences(of: "\n", with: " ")
    if oneLine.count <= limit {
        return oneLine
    }
    return String(oneLine.prefix(limit)) + "..."
}

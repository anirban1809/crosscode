import Foundation

/// A plan in "Step by step": one change, split into steps.
public struct CodingTask: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var title: String
    public var request: String

    /// Where the agent works.
    public var worktreePath: String
    public var branchName: String
    /// Set when the agent works in the project folder. See Workspace.
    public var recordFolder: String?

    public var agent: AgentChoice
    /// Lets the agent remember earlier steps. Empty until the first reply.
    public var sessionID: String?
    /// How full the agent's context was after its last answer.
    public var contextUsage: ContextUsage?
    public var checkCommand: String
    /// Settings for the agent and the check, from the session's environment.
    public var variables: [String: String]
    public var steps: [Step]

    public init(
        id: UUID = UUID(),
        title: String,
        request: String,
        worktreePath: String,
        branchName: String,
        recordFolder: String? = nil,
        agent: AgentChoice,
        checkCommand: String,
        variables: [String: String] = [:],
        sessionID: String? = nil
    ) {
        self.id = id
        self.title = title
        self.request = request
        self.worktreePath = worktreePath
        self.branchName = branchName
        self.recordFolder = recordFolder
        self.agent = agent
        self.checkCommand = checkCommand
        self.variables = variables
        self.sessionID = sessionID
        self.steps = []
    }

    public var workspace: Workspace {
        return Workspace(folder: worktreePath, branchName: branchName, recordFolder: recordFolder)
    }

    /// The first step that is not accepted yet, or nil when all steps are done.
    public var currentStepIndex: Int? {
        return steps.firstIndex { $0.status != .accepted }
    }

    public var isFinished: Bool {
        return !steps.isEmpty && currentStepIndex == nil
    }
}

public struct Step: Codable, Identifiable, Equatable, Sendable {
    public enum Status: String, Codable, Sendable {
        case planned
        case writing
        case review
        case accepted
        case failed
    }

    public var id: UUID
    public var title: String
    public var goal: String
    public var status: Status
    public var summary: String
    public var explanations: [Explanation]
    public var reviewNotes: [ReviewNote]
    /// The agent that gave a second opinion, even when it found nothing.
    public var reviewedBy: String?
    public var check: CheckResult?
    /// The commits just before and after this step. Both are set once it is accepted.
    public var beforeCommit: String?
    public var afterCommit: String?
    public var problem: String?

    public init(title: String, goal: String) {
        self.id = UUID()
        self.title = title
        self.goal = goal
        self.status = .planned
        self.summary = ""
        self.explanations = []
        self.reviewNotes = []
    }

    /// Clears everything the agent produced, so the step can be written again.
    public mutating func resetToPlanned() {
        status = .planned
        summary = ""
        explanations = []
        reviewNotes = []
        reviewedBy = nil
        check = nil
        beforeCommit = nil
        afterCommit = nil
        problem = nil
    }
}

/// The agent's reason for one change.
public struct Explanation: Codable, Equatable, Sendable {
    public var file: String
    public var line: Int
    public var title: String
    public var why: String
    public var notChosen: String

    public init(file: String, line: Int, title: String, why: String, notChosen: String) {
        self.file = file
        self.line = line
        self.title = title
        self.why = why
        self.notChosen = notChosen
    }
}

/// A problem that a second agent found in a step.
public struct ReviewNote: Codable, Equatable, Sendable {
    public var file: String
    public var line: Int
    public var title: String
    public var detail: String
    public var reviewer: String

    public init(file: String, line: Int, title: String, detail: String, reviewer: String) {
        self.file = file
        self.line = line
        self.title = title
        self.detail = detail
        self.reviewer = reviewer
    }
}

public struct CheckResult: Codable, Equatable, Sendable {
    public var command: String
    public var passed: Bool
    public var output: String
    public var seconds: Double

    public init(command: String, passed: Bool, output: String, seconds: Double) {
        self.command = command
        self.passed = passed
        self.output = output
        self.seconds = seconds
    }
}

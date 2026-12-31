/// What an agent may do without asking the user first.
/// The names are the ones that Claude Code uses for its "--permission-mode" option.
public enum PermissionMode: String, Codable, CaseIterable, Sendable {
    case plan
    case manual
    case acceptEdits
    case auto
    case dontAsk
    case bypassPermissions

    /// Used until the user chooses something else.
    public static let standard = PermissionMode.acceptEdits

    public var label: String {
        switch self {
        case .plan: return "Plan"
        case .manual: return "Manual"
        case .acceptEdits: return "Accept edits"
        case .auto: return "Auto"
        case .dontAsk: return "Don't ask"
        case .bypassPermissions: return "Bypass permissions"
        }
    }

    public func explanation(for harness: HarnessKind) -> String {
        if harness == .codex {
            return explanationForCodex
        }
        // Neither can hand over a plan and then go on. The user chooses another mode to start.
        if self == .plan && (harness == .openCode || harness == .museCode) {
            return "Writes a plan. Can't change files."
        }
        if self == .dontAsk && harness == .museCode {
            return "Never asks. Can only read files."
        }
        switch self {
        case .plan: return "Writes a plan first, and asks before it starts."
        case .manual: return "Asks before each edit, and before most commands."
        case .acceptEdits: return "Edits files freely. Asks before most commands."
        case .auto: return "A safety check decides, so it rarely has to ask."
        case .dontAsk: return "Never asks. Denies what would need your permission."
        case .bypassPermissions: return "Allows everything on this Mac, without any check."
        }
    }

    /// Codex can't ask, so for Codex a mode decides which files it can reach.
    private var explanationForCodex: String {
        switch self {
        case .plan: return "Writes a plan. Can't change files."
        case .manual, .auto: return ""
        case .acceptEdits: return "Edits files and runs commands in its folder."
        case .dontAsk: return "Never asks. Can only read files."
        case .bypassPermissions: return "Allows everything on this Mac, without any check."
        }
    }

    /// Why the user can't choose this mode here. Nil when they can.
    public func reasonUnavailable(for harness: HarnessKind, in sessionMode: SessionMode) -> String? {
        if harness == .codex && (self == .manual || self == .auto) {
            return "Not for Codex, which can't ask you from here."
        }
        if harness == .openCode && self == .auto {
            return "Not for OpenCode, which has no safety check."
        }
        if harness == .kiro && self == .auto {
            return "Not for Kiro, which can't use its safety check from here."
        }
        // In "Ask only", Crosscode turns editing off.
        if harness == .museCode && self == .manual && sessionMode != .ask {
            return "Not for Muse Code, which can't ask before it edits."
        }
        switch sessionMode {
        case .ask:
            // The other modes could change files, and "Ask only" promises not to.
            if self == .manual || self == .dontAsk {
                return nil
            }
            return "Not in \"\(SessionMode.ask.label)\", which changes nothing."
        case .edit:
            return nil
        case .steps:
            // Without edits, a step could never be written.
            if self == .plan {
                return "\"\(SessionMode.steps.label)\" already makes a plan."
            }
            if self == .dontAsk {
                return "Would deny the edits of each step."
            }
            return nil
        }
    }

    public func isAvailable(for harness: HarnessKind, in sessionMode: SessionMode) -> Bool {
        return reasonUnavailable(for: harness, in: sessionMode) == nil
    }

    /// The mode that really counts. This is the user's choice, or the closest one that works here.
    public func adjusted(for harness: HarnessKind, in sessionMode: SessionMode) -> PermissionMode {
        if isAvailable(for: harness, in: sessionMode) {
            return self
        }
        // The careful modes come first, so that the agent does not get more freedom than needed.
        var otherModes: [PermissionMode] = [.manual, .dontAsk, .acceptEdits]
        if self == .auto {
            // Auto already edits files without asking.
            otherModes = [.acceptEdits, .manual, .dontAsk]
        }
        for mode in otherModes where mode.isAvailable(for: harness, in: sessionMode) {
            return mode
        }
        return .manual
    }
}

/// Something an agent wants to do, for which it needs the user's permission.
public struct PermissionRequest: Identifiable, Equatable, Sendable {
    public enum Kind: Equatable, Sendable {
        case command
        case edit
        /// The agent has written a plan and wants to start with it.
        case plan
        case other
    }

    public var id: String
    public var kind: Kind
    public var title: String
    /// Says more about the request in one line, such as the path of a file. Can be empty.
    public var note: String
    /// Exactly what the agent wants to do, such as the whole command. Can be empty.
    public var details: String

    public init(id: String, kind: Kind, title: String, note: String = "", details: String = "") {
        self.id = id
        self.kind = kind
        self.title = title
        self.note = note
        self.details = details
    }
}

public enum PermissionAnswer: Equatable, Sendable {
    case allow
    case deny
}

/// Shows a request to the user and waits for the answer.
public typealias PermissionHandler = @Sendable (PermissionRequest) async -> PermissionAnswer

/// The permissions that go with one message to an agent.
public struct TurnPermissions: Sendable {
    public var mode: PermissionMode
    /// Nil when nobody can answer. The agent is then refused anything that needs permission.
    public var askUser: PermissionHandler?

    public init(mode: PermissionMode = .standard, askUser: PermissionHandler? = nil) {
        self.mode = mode
        self.askUser = askUser
    }
}

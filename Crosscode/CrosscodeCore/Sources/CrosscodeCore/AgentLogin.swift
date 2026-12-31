import Foundation

/// The agent could not work because nobody is signed in, or because the sign-in has expired.
public struct SignInNeededError: LocalizedError, Equatable {
    public var harness: HarnessKind
    public var message: String

    public init(_ harness: HarnessKind, _ message: String) {
        self.harness = harness
        self.message = message
    }

    public var errorDescription: String? { return message }
}

/// How each agent's own program signs in.
extension HarnessKind {
    var loginArguments: [String] {
        switch self {
        case .claudeCode: return ["auth", "login"]
        case .codex, .antigravity, .grokBuild, .museCode, .kiro: return ["login"]
        case .openCode: return ["auth", "login"]
        // Uses a key from Settings, so there is nothing to run.
        case .openRouter: return []
        }
    }

    /// The program fails with these when nobody is signed in.
    var loginStatusArguments: [String] {
        switch self {
        case .claudeCode: return ["auth", "status"]
        case .codex: return ["login", "status"]
        case .antigravity: return ["login", "--status"]
        case .museCode: return ["usage"]
        case .kiro: return ["whoami"]
        // Grok also succeeds when nobody is signed in, and OpenCode works without an account.
        case .openCode, .grokBuild, .openRouter: return []
        }
    }

    /// False when the login asks questions that only a terminal can show.
    public var canSignInHere: Bool { return self != .openCode }

    /// The command as the user would type it, such as "claude auth login".
    public var loginCommand: String {
        return ([commandName] + loginArguments).joined(separator: " ")
    }

    /// Whether the login waits for a code that the user copied from the page.
    /// The others only wait for the browser.
    public var acceptsLoginCode: Bool { return self == .claudeCode }

    /// False when the login never says which page it opens.
    public var saysLoginPage: Bool { return self != .kiro }

    /// Kiro says this when the user signs in for a second time.
    private static let alreadySignedInText = "Already logged in"

    /// Turns what the login said last into a message that tells the user what to do.
    func explainLoginFailure(_ reason: String) -> String {
        if self == .kiro && reason.contains(Self.alreadySignedInText) {
            return "Someone is already signed in to Kiro on this Mac. To use another account, "
                + "run \"kiro-cli logout\" in Terminal, then sign in here again."
        }
        return reason
    }

    /// The code that the page shows and asks the user to compare. Nil for agents without one.
    public func codeToCompare(on page: URL) -> String? {
        let parameterName: String
        switch self {
        case .grokBuild: parameterName = "user_code"
        case .museCode: parameterName = "code"
        case .claudeCode, .codex, .antigravity, .openCode, .kiro, .openRouter: return nil
        }
        let parameters = URLComponents(url: page, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return parameters.first { $0.name == parameterName }?.value
    }
}

/// Signs in to an agent by running its own login command, such as `claude auth login`.
/// The command opens a page in the browser and waits until the user has signed in there.
/// The agent keeps the sign-in itself, so Crosscode never sees it.
public final class AgentLogin: Sendable {
    public enum Event: Equatable, Sendable {
        /// The page to sign in on, for when the browser did not open by itself.
        case page(URL)
        /// Anything else that the command said, such as what is wrong with a code.
        case message(String)
    }

    /// Claude Code prints this without a new line, so the next message ends up behind it.
    private static let codeQuestion = "Paste code here if prompted >"

    private let harness: HarnessKind
    private let input = LiveInput()

    public init(_ harness: HarnessKind) {
        self.harness = harness
    }

    /// Returns once the user is signed in. Cancelling the task stops the command.
    /// `variables` are those of the session's environment, which can point to another account.
    public func run(
        variables: [String: String], onEvent: @escaping @Sendable (Event) -> Void
    ) async throws {
        guard let program = ToolFinder.shared.path(of: harness.commandName) else {
            throw CrosscodeError("\(harness.name) is not installed. Install it, then try again.")
        }
        try await run(program: program, variables: variables, onEvent: onEvent)
    }

    func run(
        program: String, variables: [String: String], onEvent: @escaping @Sendable (Event) -> Void
    ) async throws {
        // "2>&1" puts errors and normal output together, so both can be shown.
        // "exec" replaces the shell with the command, so that stopping it leaves nothing running.
        let request = CommandRequest(
            program: "/bin/sh",
            arguments: ["-c", "exec \"$0\" \"$@\" 2>&1", program] + harness.loginArguments,
            folder: NSHomeDirectory(),
            extraEnvironment: variables
        )
        let result = try await CommandRunner.run(request, liveInput: input) { line in
            if let event = AgentLogin.read(line) {
                onEvent(event)
            }
        }
        if result.exitCode != 0 {
            if let reason = AgentLogin.lastMessage(in: result.output) {
                throw CrosscodeError(harness.explainLoginFailure(reason))
            }
            throw CrosscodeError("\(harness.name) stopped before you were signed in, and did not say why.")
        }
    }

    /// Asks the program whether someone is signed in. Does not use up the user's plan.
    static func isSignedOut(_ harness: HarnessKind, program: String) async -> Bool {
        if harness.loginStatusArguments.isEmpty {
            // Without arguments, the program would start a conversation and never end.
            return false
        }
        let request = CommandRequest(
            program: program, arguments: harness.loginStatusArguments, folder: NSTemporaryDirectory())
        guard let result = try? await CommandRunner.run(request) else {
            // The program did not start, so signing in would not work either.
            return false
        }
        return result.exitCode != 0
    }

    /// Only for agents that accept a code. Some browsers can't hand the sign-in back. The page then shows a code for the user to paste.
    public func send(code: String) {
        input.send(code + "\n")
    }

    static func read(_ line: String) -> Event? {
        let text = ProgramInstaller.removeColorCodes(line)
            .replacingOccurrences(of: codeQuestion, with: "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty {
            return nil
        }
        if text.hasPrefix("https://"), let page = URL(string: text) {
            return .page(page)
        }
        return .message(text)
    }

    /// The command explains at the very end why it failed.
    private static func lastMessage(in output: String) -> String? {
        for line in output.components(separatedBy: "\n").reversed() {
            if case .message(let text) = read(line) {
                return text
            }
        }
        return nil
    }
}

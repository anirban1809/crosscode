import Foundation
import Testing
@testable import CrosscodeCore

/// These use a small script in place of the real programs. They never sign in for real.
@Suite struct AgentLoginTests {
    private let page = URL(string: "https://claude.ai/oauth/authorize?state=1")!

    /// Prints what the real command prints, then does what the test needs.
    private func makeProgram(_ ending: String) throws -> URL {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-login-\(UUID().uuidString)")
        let script = """
            #!/bin/sh
            [ "$1 $2" = "auth login" ] || exit 9
            echo "Opening browser to sign in..."
            echo "If the browser didn't open, visit:"
            echo "\(page.absoluteString)"
            printf "Paste code here if prompted > "
            \(ending)
            """
        try script.write(to: file, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
        return file
    }

    @Test func signsInWithTheBrowserAndPassesVariables() async throws {
        let program = try makeProgram(#"[ "$ACCOUNT" = "work" ] && exit 0; exit 1"#)
        defer { try? FileManager.default.removeItem(at: program) }
        let (events, sender) = AsyncStream.makeStream(of: AgentLogin.Event.self)
        try await AgentLogin(.claudeCode).run(program: program.path, variables: ["ACCOUNT": "work"]) { sender.yield($0) }
        sender.finish()
        var pages: [AgentLogin.Event] = []
        for await event in events {
            if case .page = event {
                pages.append(event)
            }
        }
        #expect(pages == [.page(page)])
    }

    @Test func sendsCodesUntilOneIsRight() async throws {
        let program = try makeProgram("""
            read code
            echo "That is not the full code." >&2
            read code
            [ "$code" = "right" ]
            """)
        defer { try? FileManager.default.removeItem(at: program) }
        let login = AgentLogin(.claudeCode)
        let expectedPage = page
        try await login.run(program: program.path, variables: [:]) { event in
            if event == .page(expectedPage) {
                login.send(code: "wrong")
            } else if event == .message("That is not the full code.") {
                login.send(code: "right")
            }
        }
    }

    /// These two put the page after an empty line, print more behind it, and ask for no code.
    @Test(arguments: [HarnessKind.codex, .antigravity])
    func signsInToTheOtherAgents(harness: HarnessKind) async throws {
        let program = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-login-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: program) }
        let script = """
            #!/bin/sh
            [ "$*" = "login" ] || exit 9
            printf 'If your browser did not open, visit:\\n\\n  \(page.absoluteString)\\n\\nWaiting...\\n' >&2
            """
        try script.write(to: program, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: program.path)

        let (events, sender) = AsyncStream.makeStream(of: AgentLogin.Event.self)
        try await AgentLogin(harness).run(program: program.path, variables: [:]) { sender.yield($0) }
        sender.finish()
        var allEvents: [AgentLogin.Event] = []
        for await event in events {
            allEvents.append(event)
        }
        #expect(allEvents == [.message("If your browser did not open, visit:"), .page(page), .message("Waiting...")])
    }

    @Test func asksWhetherSomeoneIsSignedIn() async {
        #expect(await AgentLogin.isSignedOut(.antigravity, program: "/usr/bin/false"))
        #expect(await !AgentLogin.isSignedOut(.antigravity, program: "/usr/bin/true"))
        #expect(await !AgentLogin.isSignedOut(.antigravity, program: "/no/such/program"))
    }

    @Test func saysWhyItFailed() async throws {
        let program = try makeProgram("echo \"Couldn't log in: the code has expired.\" >&2; exit 1")
        defer { try? FileManager.default.removeItem(at: program) }
        await #expect(throws: CrosscodeError("Couldn't log in: the code has expired.")) {
            try await AgentLogin(.claudeCode).run(program: program.path, variables: [:], onEvent: { _ in })
        }
    }

    @Test func cancellingStopsTheCommand() async throws {
        let program = try makeProgram("read code")
        defer { try? FileManager.default.removeItem(at: program) }
        let (events, sender) = AsyncStream.makeStream(of: AgentLogin.Event.self)
        let work = Task {
            try await AgentLogin(.claudeCode).run(program: program.path, variables: [:]) { sender.yield($0) }
        }
        for await event in events where event == .page(page) {
            break
        }
        work.cancel()
        await #expect(throws: CancellationError.self) { try await work.value }
        let search = try await CommandRunner.run(
            CommandRequest(program: "/usr/bin/pgrep", arguments: ["-f", program.lastPathComponent], folder: "/tmp"))
        #expect(search.output.isEmpty)
    }

    // MARK: Noticing that a sign-in is needed

    private func problem(after lines: [String]) -> Error? {
        let builder = ReplyBuilder()
        for line in lines {
            ClaudeCodeAgent.readChat(line, into: builder, onEvent: { _ in })
        }
        let result = CommandResult(exitCode: 1, output: "", errorOutput: "")
        do {
            _ = try builder.makeChatReply(agentName: "Claude Code", result: result)
            return nil
        } catch {
            return error
        }
    }

    @Test func noticesThatNobodyIsSignedIn() {
        let error = problem(after: [
            #"{"type":"assistant","message":{"content":[{"type":"text","text":"Not logged in"}]},"error":"authentication_failed"}"#,
            #"{"type":"result","is_error":true,"result":"Not logged in"}"#
        ])
        #expect(error as? SignInNeededError == SignInNeededError(.claudeCode, "Claude Code stopped: Not logged in"))
    }

    @Test func noticesAnExpiredSignIn() {
        let text = "Failed to authenticate: this login reached its time limit and cannot be renewed. Run `claude auth login` to sign in again"
        let error = problem(after: [#"{"type":"result","is_error":true,"result":"\#(text)"}"#])
        #expect(error as? SignInNeededError == SignInNeededError(.claudeCode, "Claude Code stopped: \(text)"))
    }

    @Test(arguments: [
        "unexpected status 401 Unauthorized: Missing bearer or basic authentication in header",
        "Your access token could not be refreshed. Please log out and sign in again."
    ])
    func noticesThatCodexNeedsASignIn(text: String) {
        let builder = ReplyBuilder()
        CodexAgent.read(#"{"type":"turn.failed","error":{"message":"\#(text)"}}"#, into: builder, onActivity: { _ in })
        #expect(builder.harnessToSignIn == .codex)
    }

    @Test func otherCodexProblemsNeedNoSignIn() {
        let builder = ReplyBuilder()
        CodexAgent.read(
            #"{"type":"turn.failed","error":{"message":"unexpected status 500"}}"#, into: builder, onActivity: { _ in })
        #expect(builder.problem != nil)
        #expect(builder.harnessToSignIn == nil)
    }

    @Test func noticesThatAntigravityNeedsASignIn() throws {
        let answerBuilder = ReplyBuilder()
        AntigravityAgent.readAnswer(
            #"{"event":"result","result":{"conversation_id":"","status":"ERROR","error":"authentication failed or timed out"}}"#,
            into: answerBuilder)
        #expect(answerBuilder.harnessToSignIn == .antigravity)

        let chatBuilder = ReplyBuilder()
        let turn = ChatTurn(message: "x", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: nil)
        let conversation = try ACPConversation(
            turn: turn, mode: .manual, rules: AntigravityRules(), builder: chatBuilder, onEvent: { _ in })
        _ = conversation.firstLine
        conversation.read(#"{"jsonrpc":"2.0","error":{"code":-32000,"message":"Authentication required"},"id":1}"#)
        #expect(chatBuilder.problem == "Authentication required")
        #expect(chatBuilder.harnessToSignIn == .antigravity)
    }

    @Test func showsTheSameTextOnlyOnce() {
        var items = [ChatItem(.user("Hello")), ChatItem(.agent("Not logged in"))]
        let itemID = items.addSignInNeeded(SignInNeededError(.claudeCode, "Claude Code stopped: Not logged in"))
        #expect(items.map(\.content) == [.user("Hello"), .signInNeeded(.claudeCode, "Claude Code stopped: Not logged in")])
        #expect(items.last?.id == itemID)
    }

    @Test func keepsWhatTheAgentSaidBefore() {
        var items = [ChatItem(.user("Hello")), ChatItem(.agent("I am looking at the files."))]
        _ = items.addSignInNeeded(SignInNeededError(.claudeCode, "Claude Code stopped: Not logged in"))
        #expect(items.count == 3)
    }

    @Test func otherProblemsNeedNoSignIn() {
        let error = problem(after: [#"{"type":"result","is_error":true,"result":"Overloaded"}"#])
        #expect(error as? CrosscodeError == CrosscodeError("Claude Code stopped: Overloaded"))
    }
}

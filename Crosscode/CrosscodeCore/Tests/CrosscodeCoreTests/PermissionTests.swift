import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct PermissionTests {
    private func makeTurn(_ mode: PermissionMode, canEditFiles: Bool = true, canAsk: Bool = true) -> ChatTurn {
        var permissions = TurnPermissions(mode: mode)
        if canAsk {
            permissions.askUser = { _ in .allow }
        }
        return ChatTurn(
            message: "x", canEditFiles: canEditFiles, folder: "/tmp", modelID: nil, sessionID: nil,
            permissions: permissions)
    }

    private func value(after name: String, in arguments: [String]) -> String? {
        guard let index = arguments.firstIndex(of: name), index + 1 < arguments.count else {
            return nil
        }
        return arguments[index + 1]
    }

    // MARK: Choosing a mode

    @Test(arguments: PermissionMode.allCases)
    func claudeCodeGetsTheChosenMode(mode: PermissionMode) {
        let arguments = ClaudeCodeAgent.chatArguments(for: makeTurn(mode))
        #expect(value(after: "--permission-mode", in: arguments) == mode.rawValue)
        #expect(value(after: "--permission-prompts", in: arguments) == "host")
        // Otherwise the agent could leave the mode that the user chose.
        #expect(arguments.contains { $0.contains("EnterPlanMode") })
        #expect(value(after: "--input-format", in: arguments) == "stream-json")
    }

    @Test(arguments: PermissionMode.allCases)
    func askOnlyNeverGetsAModeThatEdits(mode: PermissionMode) {
        let turn = makeTurn(mode, canEditFiles: false)
        let arguments = ClaudeCodeAgent.chatArguments(for: turn)
        #expect(["manual", "dontAsk"].contains(value(after: "--permission-mode", in: arguments)))
        #expect(arguments.contains("Edit,Write,NotebookEdit"))
        #expect(CodexAgent.chatArguments(for: turn).contains("sandbox_mode=\"read-only\""))
    }

    @Test func refusesWhenNobodyCanAnswer() {
        let arguments = ClaudeCodeAgent.chatArguments(for: makeTurn(.manual, canAsk: false))
        #expect(value(after: "--permission-prompts", in: arguments) == "none")
        #expect(!arguments.contains("--input-format"))
    }

    @Test(arguments: [
        (PermissionMode.plan, "read-only"), (.manual, "read-only"), (.dontAsk, "read-only"),
        (.acceptEdits, "workspace-write"), (.auto, "workspace-write"), (.bypassPermissions, "danger-full-access")
    ])
    func codexGetsTheMatchingSandbox(mode: PermissionMode, sandbox: String) {
        #expect(CodexAgent.chatArguments(for: makeTurn(mode)).contains("sandbox_mode=\"\(sandbox)\""))
    }

    @Test func codexIsToldToPlan() {
        #expect(CodexAgent.makeMessage(for: makeTurn(.plan)).hasPrefix("Only write a plan"))
        #expect(CodexAgent.makeMessage(for: makeTurn(.acceptEdits)) == "x")
    }

    @Test func everyCombinationHasAModeThatWorks() {
        for harness in HarnessKind.allCases {
            for sessionMode in SessionMode.allCases {
                for mode in PermissionMode.allCases {
                    let adjusted = mode.adjusted(for: harness, in: sessionMode)
                    #expect(adjusted.isAvailable(for: harness, in: sessionMode))
                    // Nobody gets this mode without choosing it.
                    #expect(adjusted != .bypassPermissions || mode == .bypassPermissions)
                }
            }
        }
        #expect(PermissionMode.plan.adjusted(for: .claudeCode, in: .steps) == .manual)
        #expect(PermissionMode.manual.adjusted(for: .codex, in: .edit) == .dontAsk)
    }

    @Test(arguments: [(PermissionMode.manual, "manual"), (.auto, "auto"), (.plan, "manual")])
    func stepsUseTheModeOnlyWhileWriting(mode: PermissionMode, expected: String) {
        var turn = AgentTurn(
            prompt: "x", answerSchema: "{}", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: nil,
            permissions: TurnPermissions(mode: mode))
        #expect(value(after: "--permission-mode", in: ClaudeCodeAgent.arguments(for: turn)) == expected)
        turn.canEditFiles = false
        #expect(value(after: "--permission-mode", in: ClaudeCodeAgent.arguments(for: turn)) == "plan")
    }

    @Test func opensSessionsFromEarlierVersions() throws {
        let session = ChatSession(
            title: "Old", projectID: UUID(), environmentID: nil, agent: AgentChoice(harness: .codex), mode: .edit)
        let data = try JSONEncoder().encode(session)
        #expect(!String(decoding: data, as: UTF8.self).contains("permissionMode"))
        #expect(try JSONDecoder().decode(ChatSession.self, from: data).permissionMode == nil)
    }

    // MARK: Asking

    @Test func showsTheWholeCommand() {
        let command = "echo " + String(repeating: "a", count: 5_000) + "; ls .."
        let request = ClaudePermissions.makeRequest(
            ["tool_name": "Bash", "input": ["command": command, "description": "List"]], id: "1")
        #expect(request == PermissionRequest(
            id: "1", kind: .command, title: "Run this command?", note: "List", details: command))
    }

    @Test func showsWhatAnEditChanges() {
        let input = ["file_path": "/x/a.txt", "old_string": "one", "new_string": "two\nthree"]
        let request = ClaudePermissions.makeRequest(["tool_name": "Edit", "input": input], id: "1")
        #expect(request.title == "Edit a.txt?")
        #expect(request.note == "/x/a.txt")
        #expect(request.details == "- one\n+ two\n+ three")
    }

    @Test func showsThePlanInTheConversation() {
        let line = #"{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t","name":"ExitPlanMode","input":{"plan":"Do it."}}]}}"#
        var events: [ChatEvent] = []
        ClaudeCodeAgent.readChat(line, into: ReplyBuilder()) { events.append($0) }
        #expect(events == [.textFinished("Do it.")])
    }

    /// Plays the part of Claude Code: asks a question, prints the answer, and
    /// then waits until its input closes.
    private func talk(
        tool: String, canApprovePlans: Bool = true, askUser: @escaping PermissionHandler
    ) async throws -> [String: Any] {
        let question = #"{"type":"control_request","request_id":"q1","request":{"subtype":"can_use_tool","tool_name":"\#(tool)","input":{"command":"ls"}}}"#
        let script = """
            read first
            echo '\(question)'
            read answer
            printf '%s\\n' "$answer"
            echo '{"type":"result"}'
            read usage_question
            echo '{"type":"control_response","response":{"subtype":"error","request_id":"context-usage"}}'
            cat > /dev/null
            """
        let request = CommandRequest(program: "/bin/sh", arguments: ["-c", script], folder: "/tmp", input: "hello\n")
        let result = try await ClaudeCodeAgent.start(
            request, permissions: TurnPermissions(askUser: askUser), canApprovePlans: canApprovePlans, onLine: { _ in })
        #expect(result.exitCode == 0)
        let answer = try #require(readJSONObject(result.output.components(separatedBy: "\n")[1]))
        let response = try #require(answer["response"] as? [String: Any])
        #expect(response["request_id"] as? String == "q1")
        return try #require(response["response"] as? [String: Any])
    }

    @Test func sendsTheUsersAnswer() async throws {
        let allowed = try await talk(tool: "Bash") { _ in .allow }
        #expect(allowed["behavior"] as? String == "allow")
        #expect(allowed["updatedInput"] as? [String: String] == ["command": "ls"])
        #expect(allowed["updatedPermissions"] == nil)

        let denied = try await talk(tool: "Bash") { _ in .deny }
        #expect(denied["behavior"] as? String == "deny")
    }

    @Test func anApprovedPlanMayEditFiles() async throws {
        let answer = try await talk(tool: "ExitPlanMode") { _ in .allow }
        let updates = try #require(answer["updatedPermissions"] as? [[String: String]])
        #expect(updates == [["type": "setMode", "mode": "acceptEdits", "destination": "session"]])
    }

    @Test func stepsDoNotAskAboutTheirPlan() async throws {
        let answer = try await talk(tool: "ExitPlanMode", canApprovePlans: false) { _ in
            Issue.record("The user should not see this.")
            return .allow
        }
        #expect(answer["behavior"] as? String == "deny")
    }
}

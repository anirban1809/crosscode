import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct ContextUsageTests {
    /// What Claude Code 2.1.358 answers, with fewer details.
    private let claudeAnswer = #"{"type":"control_response","response":{"subtype":"success","request_id":"context-usage","response":{"categories":[{"id":"system_prompt","name":"System prompt","tokens":4000,"kind":"used"},{"id":"messages","name":"Messages","tokens":36000,"kind":"used"},{"id":"system_tools_deferred","name":"System tools (deferred)","tokens":24788,"isDeferred":true,"kind":"deferred"},{"id":"autocompact_buffer","name":"Autocompact buffer","tokens":33000,"kind":"buffer"},{"id":"free_space","name":"Free space","tokens":127000,"kind":"free"}],"totalTokens":40000,"maxTokens":200000,"autoCompactThreshold":167000,"isAutoCompactEnabled":true}}}"#

    @Test func readsClaudeCode() throws {
        let builder = ReplyBuilder()
        ClaudeCodeAgent.readChat(claudeAnswer, into: builder, onEvent: { _ in })
        let usage = try #require(builder.contextUsage)
        #expect(usage.usedPercent == 20)
        #expect(usage.freeTokens == 127_000)
        #expect(usage.compactsAtTokens == 167_000)
        #expect(usage.parts(of: .used).map(\.id) == ["system_prompt", "messages"])
        #expect(usage.parts(of: .deferred).map(\.tokens) == [24_788])

        let otherAnswer = claudeAnswer.replacingOccurrences(of: "context-usage", with: "models")
        #expect(ContextUsage.readClaudeCode(try #require(readJSONObject(otherAnswer))) == nil)
    }

    /// Plays the part of Claude Code, which stays open until its input closes.
    private func finish(afterResult: String) async throws -> ContextUsage? {
        let script = """
            read message
            echo '{"type":"result","session_id":"s"}'
            \(afterResult)
            cat > /dev/null
            """
        let request = CommandRequest(program: "/bin/sh", arguments: ["-c", script], folder: "/tmp", input: "hello\n")
        let builder = ReplyBuilder()
        let result = try await ClaudeCodeAgent.start(
            request, permissions: TurnPermissions(askUser: { _ in .deny }), canApprovePlans: true
        ) { line in
            ClaudeCodeAgent.readChat(line, into: builder, onEvent: { _ in })
        }
        #expect(result.exitCode == 0)
        #expect(builder.sessionID == "s")
        return builder.contextUsage
    }

    @Test func asksClaudeCodeWhenItIsDone() async throws {
        let answer = """
            read question
            case "$question" in *get_context_usage*) echo '\(claudeAnswer)';; esac
            """
        #expect(try await finish(afterResult: answer)?.usedTokens == 40_000)
    }

    @Test func doesNotWaitForeverForAnOldVersion() async throws {
        #expect(try await finish(afterResult: "") == nil)
    }

    @Test func readsTheLastCountOfCodex() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: home) }
        let folder = home.appendingPathComponent("sessions/2026/12/30")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let lines = """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"total_tokens":100},"total_token_usage":{"total_tokens":100},"model_context_window":258400}}}
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"total_tokens":25840},"total_token_usage":{"total_tokens":25940},"model_context_window":258400}}}
            {"type":"event_msg","payload":{"type":"token_count","info":null}}
            """
        try lines.write(to: folder.appendingPathComponent("rollout-2026-12-30T10-00-00-abc.jsonl"), atomically: true, encoding: .utf8)

        let usage = ContextUsage.readCodex(sessionID: "abc", environment: ["CODEX_HOME": home.path])
        #expect(usage == ContextUsage(usedTokens: 25_840, maxTokens: 258_400))
        #expect(usage?.usedPercent == 10)
        #expect(ContextUsage.readCodex(sessionID: "other", environment: ["CODEX_HOME": home.path]) == nil)
    }

    @Test(arguments: [(850, "850"), (5_800, "5.8K"), (33_000, "33K"), (172_640, "172.6K"), (999_960, "1M"), (1_260_000, "1.3M")])
    func shortensNumbers(tokens: Int, expected: String) {
        #expect(ContextUsage.shortNumber(tokens) == expected)
    }
}

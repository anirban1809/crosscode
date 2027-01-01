import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct ParsingTests {
    @Test func readsAddedRemovedAndNewFiles() {
        let text = """
            diff --git a/a.go b/a.go
            index 111..222 100644
            --- a/a.go
            +++ b/a.go
            @@ -48,3 +48,4 @@ func Track() {
             same
            --- looks like a header
            +one
            +++ also looks like a header
             end
            @@ -80 +81 @@
            -old
            +new
            \\ No newline at end of file
            diff --git a/logo.png b/logo.png
            new file mode 100644
            Binary files /dev/null and b/logo.png differ

            """
        let files = DiffParser.parse(text)
        #expect(files.map(\.path) == ["a.go", "logo.png"])
        #expect(files[0].addedCount == 3)
        #expect(files[0].removedCount == 2)
        #expect(files[0].hunks[0].lines.map(\.number) == [48, 49, 49, 50, 51])
        #expect(files[0].hunks[1].newStart == 81)
        #expect(files[1].isBinary)
    }

    @Test func countsTheLinesBetweenHunks() {
        let first = Hunk(id: "a#0", newStart: 8, newCount: 7, lines: [])
        let second = Hunk(id: "a#1", newStart: 35, newCount: 15, lines: [])
        #expect(second.unchangedLineCount(after: first) == 20)
        // These two only remove lines, so git gives the numbers of the lines before them.
        let removal = Hunk(id: "a#2", newStart: 60, newCount: 0, lines: [])
        let next = Hunk(id: "a#3", newStart: 61, newCount: 2, lines: [])
        #expect(removal.unchangedLineCount(after: second) == 11)
        #expect(next.unchangedLineCount(after: removal) == 0)
    }

    @Test func putsNotesBesideTheNearestHunk() {
        let first = Hunk(id: "a#0", newStart: 1, newCount: 5, lines: [])
        let second = Hunk(id: "a#1", newStart: 40, newCount: 5, lines: [])
        let file = FileDiff(path: "src/a.go", hunks: [first, second], isBinary: false)
        var step = Step(title: "", goal: "")
        step.explanations = [Explanation(file: "/tmp/work/src/a.go", line: 47, title: "x", why: "", notChosen: "")]
        let notes = NoteMatcher.match(step: step, files: [file])
        #expect(notes["a#0"]?.explanations.isEmpty == true)
        #expect(notes["a#1"]?.explanations.count == 1)
    }

    // The lines below are shortened copies of what the real programs printed.

    @Test func readsClaudeCodeOutput() throws {
        let builder = ReplyBuilder()
        var activity: [String] = []
        let lines = [
            #"{"type":"system","subtype":"init","session_id":"s1"}"#,
            #"{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Write","input":{"file_path":"/x/carrier/errors.go"}}]}}"#,
            #"{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.62,"resetsAt":1798584600},"seven_day":{"utilization":0.06}}}}"#,
            #"{"type":"result","is_error":false,"session_id":"s1","structured_output":{"summary":"done"}}"#
        ]
        for line in lines {
            ClaudeCodeAgent.read(line, into: builder, onActivity: { activity.append($0) })
        }
        let reply = try builder.makeReply(agentName: "Claude Code", result: CommandResult(exitCode: 0, output: "", errorOutput: ""))
        #expect(activity == ["Write errors.go"])
        #expect(reply.sessionID == "s1")
        #expect(reply.limits.map(\.name) == ["5 hours", "Weekly"])
        #expect(reply.limits.map(\.usedPercent) == [62, 6])
        #expect(reply.limits[0].resetsAt == Date(timeIntervalSince1970: 1_798_584_600))
        #expect(String(decoding: reply.answer, as: UTF8.self) == #"{"summary":"done"}"#)
    }

    @Test func readsCodexOutputAndUsesTheLastMessage() throws {
        let builder = ReplyBuilder()
        let lines = [
            #"{"type":"thread.started","thread_id":"t1"}"#,
            #"{"type":"item.completed","item":{"type":"agent_message","text":"{\"summary\":\"looking\"}"}}"#,
            #"{"type":"item.completed","item":{"type":"agent_message","text":"{\"summary\":\"done\"}"}}"#
        ]
        for line in lines {
            CodexAgent.read(line, into: builder, onActivity: { _ in })
        }
        let reply = try builder.makeReply(agentName: "Codex", result: CommandResult(exitCode: 0, output: "", errorOutput: ""))
        #expect(reply.sessionID == "t1")
        #expect(String(decoding: reply.answer, as: UTF8.self).contains("done"))
    }

    @Test func showsThePlainReasonWhenCodexFails() {
        let builder = ReplyBuilder()
        let line = #"{"type":"turn.failed","error":{"message":"{\"error\":{\"message\":\"The model is not supported.\"}}"}}"#
        CodexAgent.read(line, into: builder, onActivity: { _ in })
        #expect(builder.problem == "The model is not supported.")
    }

    @Test func readsModelLists() {
        let claude = #"{"type":"control_response","response":{"response":{"models":[{"value":"default","displayName":"Default","description":"d"},{"value":"claude-opus-5","displayName":"Opus 5","overflow":true}]}}}"#
        let claudeModels = HarnessChecker.readClaudeModels(claude)
        #expect(claudeModels.map(\.id) == ["default", "claude-opus-5"])
        #expect(claudeModels[0].isDefault)
        #expect(claudeModels[1].isOlder)

        let codex = #"{"id":2,"result":{"data":[{"id":"gpt-5.6-luna","displayName":"Luna","isDefault":true},{"id":"secret","hidden":true}]}}"#
        #expect(HarnessChecker.readCodexModels(codex).map(\.id) == ["gpt-5.6-luna"])
        let freePlan = UsageLimit.readCodex(#"{"id":3,"result":{"rateLimits":{"primary":{"usedPercent":3,"windowDurationMins":43200},"secondary":null}}}"#)
        #expect(freePlan == [UsageLimit(lengthMinutes: 43_200, usedPercent: 3)])
        #expect(freePlan[0].name == "30 days")
        let paidPlan = UsageLimit.readCodex(#"{"id":3,"result":{"rateLimits":{"primary":{"usedPercent":28,"windowDurationMins":300},"secondary":{"usedPercent":9,"windowDurationMins":10080}}}}"#)
        #expect(paidPlan.map(\.name) == ["5 hours", "Weekly"])
    }
}

@Suite struct CommandRunnerTests {
    @Test func survivesAProgramThatIgnoresItsInput() async throws {
        let request = CommandRequest(program: "/usr/bin/true", arguments: [], folder: "/tmp", input: String(repeating: "x", count: 500_000))
        let result = try await CommandRunner.run(request)
        #expect(result.exitCode == 0)
    }

    @Test func readsLongOutput() async throws {
        let request = CommandRequest(program: "/bin/zsh", arguments: ["-c", "head -c 3000000 /dev/zero | tr '\\0' 'a'"], folder: "/tmp")
        let result = try await CommandRunner.run(request)
        #expect(result.output.count == 3_000_000)
    }

    @Test func stopsWhenCancelled() async throws {
        let start = Date()
        let work = Task {
            try await CommandRunner.run(CommandRequest(program: "/bin/sleep", arguments: ["30"], folder: "/tmp"))
        }
        try await Task.sleep(for: .milliseconds(300))
        work.cancel()
        await #expect(throws: CancellationError.self) { _ = try await work.value }
        #expect(Date().timeIntervalSince(start) < 5)
    }

    @Test func explainsWhenAProgramCannotStart() async {
        await #expect(throws: CrosscodeError.self) {
            _ = try await CommandRunner.run(CommandRequest(program: "/no/such/program", arguments: [], folder: "/tmp"))
        }
    }
}

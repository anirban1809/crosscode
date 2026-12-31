import Foundation
import Testing
@testable import CrosscodeCore

/// Plays the part of an agent that speaks ACP, with a small shell script.
struct ACPScript {
    /// What the agent says it can do, as JSON.
    var abilities: String
    /// The answer to the request that opens the conversation, as JSON.
    var session: String
    /// What the agent prints before that answer, such as the earlier messages.
    var linesBeforeSession: [String] = []
    /// What the agent prints right after that answer, without being asked.
    var linesAfterSession: [String] = []
    /// The ids of the ways to sign in that the agent offers.
    var signInMethods: [String] = []
    /// Why each turn ends. "end_turn" for turns that are not in this list.
    var stopReasons: [String] = []
    /// After this line, the agent waits for an answer or for the request to stop.
    var lineThatWaits: String?

    struct Outcome {
        var events: [ChatEvent]
        var sent: [[String: Any]]
        var builder: ReplyBuilder

        /// `ACPConversation.run` reports a problem when the program ends too early.
        var isFinished: Bool { return builder.problem == nil }
        var methods: [String] { return sent.compactMap { $0["method"] as? String } }

        func parameters(of method: String) -> [[String: Any]] {
            return sent.filter { $0["method"] as? String == method }.compactMap { $0["params"] as? [String: Any] }
        }

        /// What Crosscode answered to the permission questions.
        var decisions: [String] {
            return sent.compactMap { message in
                let result = message["result"] as? [String: Any]
                let outcome = result?["outcome"] as? [String: Any]
                return outcome?["optionId"] as? String
            }
        }
    }

    private final class Events: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: [ChatEvent] = []
        func add(_ event: ChatEvent) { lock.withLock { stored.append(event) } }
        var all: [ChatEvent] { return lock.withLock { stored } }
    }

    /// Each entry of `prompts` is what the agent prints after one message, before it says that it
    /// is done. Lines that ask for permission wait for the answer.
    func talk(
        _ turn: ChatTurn, mode: PermissionMode, rules: ACPRules, prompts: [[String]]
    ) async throws -> Outcome {
        let sentFile = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-test-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: sentFile) }

        // "get" fails when Crosscode closes the input while the agent still expects a message.
        let methods = signInMethods.map { #"{"id":"\#($0)"}"# }.joined(separator: ",")
        var script = """
            get() { IFS= read -r line || exit 3; printf '%s\\n' "$line" >> '\(sentFile.path)'; \
            id=$(printf '%s' "$line" | sed -E 's/.*"id":"?([0-9]+)"?.*/\\1/'); }
            settings() { while true; do get; case "$line" in *'/prompt"'*) break;; esac; echo '{"id":'$id',"result":{}}'; done; }
            get; echo '{"id":'$id',"result":{"protocolVersion":1,"agentCapabilities":\(abilities),"authMethods":[\(methods)]}}'
            get
            case "$line" in *authenticate*) echo '{"id":'$id',"result":{}}'; get;; esac

            """
        for line in linesBeforeSession {
            script += "echo '\(line)'\n"
        }
        script += "echo '{\"id\":'$id',\"result\":\(session)}'\n"
        for line in linesAfterSession {
            // The pause makes sure that Crosscode is already waiting.
            script += "sleep 0.2; echo '\(line)'\n"
        }
        for (index, prompt) in prompts.enumerated() {
            script += "settings; promptid=$id\n"
            for line in prompt {
                script += "echo '\(line)'\n"
                if line == lineThatWaits || line.contains("request_permission") || line.contains("exit_plan_mode\",\"params") {
                    script += "get\n"
                }
            }
            let stopReason = index < stopReasons.count ? stopReasons[index] : "end_turn"
            script += "echo '{\"id\":'$promptid',\"result\":{\"stopReason\":\"\(stopReason)\"}}'\n"
        }
        script += "cat > /dev/null\n"

        let events = Events()
        let builder = ReplyBuilder()
        let result = try await ACPConversation.run(
            turn, mode: mode, rules: rules, program: "/bin/bash", arguments: ["-c", script], into: builder
        ) { event in
            events.add(event)
        }
        if builder.problem == nil {
            #expect(result.exitCode == 0)
        }

        let sent = try String(contentsOf: sentFile, encoding: .utf8)
        return Outcome(
            events: events.all, sent: sent.components(separatedBy: "\n").compactMap { readJSONObject($0) },
            builder: builder)
    }

    // MARK: Lines that the agent prints

    static func update(_ details: String) -> String {
        return #"{"method":"session/update","params":{"sessionId":"s1","update":{\#(details)}}}"#
    }

    /// Without `message`, the agent does not say which message the text belongs to.
    static func text(_ text: String, message: String? = nil) -> String {
        var messageID = ""
        if let message {
            messageID = #""messageId":"\#(message)","#
        }
        return update(#""sessionUpdate":"agent_message_chunk",\#(messageID)"content":{"type":"text","text":"\#(text)"}"#)
    }
}

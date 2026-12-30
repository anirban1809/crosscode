import Foundation
import Testing
@testable import CrosscodeCore

/// The lines below are shortened copies of what the real programs printed.
@Suite struct ChatTests {
    private func readAll(_ lines: [String], with reader: (String, ReplyBuilder, (ChatEvent) -> Void) -> Void) -> [ChatItem] {
        var items: [ChatItem] = []
        var isMessageOpen = false
        let builder = ReplyBuilder()
        for line in lines {
            reader(line, builder) { items.apply($0, isMessageOpen: &isMessageOpen) }
        }
        return items
    }

    @Test func readsAClaudeCodeConversation() {
        let items = readAll([
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"grep x","description":"Search for x"}}]}}"#,
            #"{"type":"user","parent_tool_use_id":null,"message":{"content":[{"tool_use_id":"t1","type":"tool_result","content":"a.go:1","is_error":false}]}}"#,
            #"{"type":"assistant","parent_tool_use_id":"t9","message":{"content":[{"type":"text","text":"from a helper"}]}}"#,
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t2","name":"Read","input":{"file_path":"/x/a.go"}}]}}"#,
            #"{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"It is "}}}"#,
            #"{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"in a.go"}}}"#,
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"text","text":"It is in a.go."}]}}"#
        ], with: { ClaudeCodeAgent.readChat($0, into: $1, onEvent: $2) })

        #expect(items.count == 2)
        #expect(items[0].content == .tools([
            ToolUse(id: "t1", kind: .command, title: "Search for x", details: "grep x\n\na.go:1", status: .done),
            ToolUse(id: "t2", kind: .read, title: "Read a.go", status: .running)
        ]))
        #expect(items[1].content == .agent("It is in a.go."))
    }

    @Test func readsACodexConversation() {
        let items = readAll([
            #"{"type":"item.completed","item":{"id":"i0","type":"agent_message","text":"Looking."}}"#,
            #"{"type":"item.started","item":{"id":"i1","type":"command_execution","command":"/bin/zsh -lc \"go vet\"","status":"in_progress"}}"#,
            #"{"type":"item.completed","item":{"id":"i1","type":"command_execution","command":"/bin/zsh -lc \"go vet\"","aggregated_output":"bad","exit_code":1,"status":"failed"}}"#,
            #"{"type":"item.completed","item":{"id":"i2","type":"agent_message","text":"Done."}}"#
        ], with: { CodexAgent.readChat($0, into: $1, onEvent: $2) })

        #expect(items.map(\.content) == [
            .agent("Looking."),
            .tools([ToolUse(id: "i1", kind: .command, title: "Ran go vet", details: "go vet\n\nbad", status: .failed)]),
            .agent("Done.")
        ])
    }

    @Test func askOnlyCannotEdit() {
        let turn = ChatTurn(message: "x", canEditFiles: false, folder: "/tmp", modelID: "m", sessionID: "s")
        let claude = ClaudeCodeAgent.chatArguments(for: turn)
        #expect(claude.contains("Edit,Write,NotebookEdit"))
        #expect(!claude.contains("acceptEdits"))
        #expect(CodexAgent.chatArguments(for: turn).contains("sandbox_mode=\"read-only\""))
    }

    @Test func keepsOnlyTheLatestOfSeveralSwitches() {
        var items = [ChatItem(.agent("Hello"))]
        items.addSwitch(to: .codex)
        items.addSwitch(to: .claudeCode)
        items.addSwitch(to: .antigravity)
        #expect(items.map { $0.content } == [
            .agent("Hello"),
            .notice("Switched to Antigravity. It gets a copy of this conversation."),
        ])
    }

    @Test func keepsSwitchesWithMessagesInBetween() {
        var items: [ChatItem] = []
        items.addSwitch(to: .codex)
        items.append(ChatItem(.user("Hi")))
        items.addSwitch(to: .claudeCode)
        #expect(items.count == 3)
    }

    @Test func removesRepeatedSwitchesFromSavedChats() {
        let codex = ChatItem(.notice("Switched to Codex. It gets a copy of this conversation."))
        let claude = ChatItem(.notice("Switched to Claude Code. It gets a copy of this conversation."))
        let stopped = ChatItem(.notice("You stopped this."))
        var items = [stopped, codex, claude, codex, claude, stopped]
        items.removeRepeatedSwitches()
        #expect(items == [stopped, claude, stopped])
    }

    @Test func closesToolsWhenStopped() {
        var items = [ChatItem(.tools([ToolUse(id: "1", kind: .read, title: "a")]))]
        items.closeOpenWork()
        #expect(items[0].content == .tools([ToolUse(id: "1", kind: .read, title: "a", status: .failed)]))
    }
}

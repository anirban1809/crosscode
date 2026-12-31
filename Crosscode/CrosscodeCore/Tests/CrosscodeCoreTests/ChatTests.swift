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

    @Test func saysWhatClaudeCodeEdited() {
        let items = readAll([
            #"{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Edit","input":{"file_path":"/x/main.js","old_string":"start()","new_string":"function stop() {\n}\nstart()"}}]}}"#,
            #"{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t2","name":"Write","input":{"file_path":"/x/main.js","content":"a\nb\n"}}]}}"#,
            #"{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t3","name":"NotebookEdit","input":{"notebook_path":"/x/a.ipynb","new_source":"a","edit_mode":"insert"}}]}}"#,
            #"{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t4","name":"Bash","input":{"command":"cat a.js"}}]}}"#
        ], with: { ClaudeCodeAgent.readChat($0, into: $1, onEvent: $2) })
        #expect(titles(in: items) == ["Added stop to main.js", "Wrote main.js, 2 lines", "Added a cell to a.ipynb", "Read a.js"])
    }

    /// Codex only names the file, so the text before and after comes from the file itself.
    @Test func saysWhatCodexEdited() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).js")
        defer { try? FileManager.default.removeItem(at: file) }
        try "const limit = 20\n".write(to: file, atomically: true, encoding: .utf8)
        let item = #""item":{"id":"i1","type":"file_change","changes":[{"path":"\#(file.path)","kind":"update"}],"status":"completed"}"#

        let builder = ReplyBuilder()
        var events: [ChatEvent] = []
        CodexAgent.readChat(#"{"type":"item.started",\#(item)}"#, into: builder) { events.append($0) }
        try "const limit = 50\n".write(to: file, atomically: true, encoding: .utf8)
        CodexAgent.readChat(#"{"type":"item.completed",\#(item)}"#, into: builder) { events.append($0) }

        let name = file.lastPathComponent
        #expect(events == [
            .toolStarted(ToolUse(id: "i1", kind: .edit, title: "Edited \(name)")),
            .toolFinished(id: "i1", output: "", failed: false, newTitle: "Changed \(name): const limit = 50")
        ])
    }

    @Test func saysWhichFilesCodexCreated() {
        let items = readAll([
            #"{"type":"item.started","item":{"id":"i1","type":"file_change","changes":[{"path":"/x/a.go","kind":"add"},{"path":"/x/b.go","kind":"add"}]}}"#,
            #"{"type":"item.started","item":{"id":"i2","type":"file_change","changes":[{"path":"/x/a.go","kind":"delete"},{"path":"/x/b.go","kind":"add"}]}}"#
        ], with: { CodexAgent.readChat($0, into: $1, onEvent: $2) })
        #expect(titles(in: items) == ["Created a.go and b.go", "Edited a.go and b.go"])
    }

    private func titles(in items: [ChatItem]) -> [String] {
        var titles: [String] = []
        for item in items {
            if case .tools(let tools) = item.content {
                titles += tools.map { $0.title }
            }
        }
        return titles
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

import Foundation
import Testing
@testable import CrosscodeCore

/// The lines below are shortened copies of what Claude Code 2.1.358 and Codex 0.144.3 printed.
/// The ones for ACP follow its description, because no agent with ACP could be tried.
@Suite struct ChecklistTests {
    private func readAll(_ lines: [String], with reader: (String, ReplyBuilder, (ChatEvent) -> Void) -> Void) -> [ChatItem] {
        var items: [ChatItem] = []
        var isMessageOpen = false
        let builder = ReplyBuilder()
        for line in lines {
            reader(line, builder) { items.apply($0, isMessageOpen: &isMessageOpen) }
        }
        return items
    }

    private func makeTurn(sessionID: String? = nil, shouldKeepChecklist: Bool = true) -> ChatTurn {
        return ChatTurn(
            message: "/fix it", canEditFiles: true, folder: "/tmp", modelID: nil, sessionID: sessionID,
            extraEnvironment: ["A": "1"], shouldKeepChecklist: shouldKeepChecklist)
    }

    private let halfDone = Checklist(items: [.init(title: "One", status: .done), .init(title: "Two", status: .inProgress)])

    // MARK: Reading

    @Test func claudeCodeTicksOffItems() {
        let items = readAll([
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t1","name":"TodoWrite","input":{"todos":[{"content":"One","status":"in_progress","activeForm":"Doing one"},{"content":"Two","status":"pending","activeForm":"Doing two"}]}}]}}"#,
            #"{"type":"user","parent_tool_use_id":null,"message":{"content":[{"tool_use_id":"t1","type":"tool_result","content":"Todos have been modified successfully."}]}}"#,
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t2","name":"Read","input":{"file_path":"/x/a.go"}}]}}"#,
            #"{"type":"assistant","parent_tool_use_id":"t9","message":{"content":[{"type":"tool_use","id":"t3","name":"TodoWrite","input":{"todos":[{"content":"Of a helper","status":"pending"}]}}]}}"#,
            #"{"type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"tool_use","id":"t4","name":"TodoWrite","input":{"todos":[{"content":"One","status":"completed"},{"content":"Two","status":"in_progress"}]}}]}}"#
        ], with: { ClaudeCodeAgent.readChat($0, into: $1, onEvent: $2) })

        // There is one list, in its first place, and the tool itself is not shown as an action.
        #expect(items.map { $0.content } == [
            .checklist(halfDone),
            .tools([ToolUse(id: "t2", kind: .read, title: "Read a.go")])
        ])
    }

    @Test func codexTicksOffItems() {
        let start = #"{"type":"item.started","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":false},{"text":"Two","completed":false}]}}"#
        let update = #"{"type":"item.updated","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":true},{"text":"Two","completed":false}]}}"#
        let end = #"{"type":"item.completed","item":{"id":"i0","type":"todo_list","items":[{"text":"One","completed":true},{"text":"Two","completed":false}]}}"#
        let items = readAll([start, update, end], with: { CodexAgent.readChat($0, into: $1, onEvent: $2) })
        #expect(items.map { $0.content } == [.checklist(halfDone)])
    }

    @Test func agentsWithACPTickOffItems() async throws {
        let program = ACPScript(abilities: "{}", session: #"{"sessionId":"s1"}"#)
        let list = ACPScript.update(#""sessionUpdate":"plan","entries":[{"content":"One","priority":"high","status":"completed"},{"content":"Two","priority":"high","status":"in_progress"}]"#)
        // The list comes in the middle of a message. Both halves have to be there once.
        let outcome = try await program.talk(
            makeTurn(), mode: .auto, rules: GrokRules(),
            prompts: [[ACPScript.text("Before.", message: "m1"), list, ACPScript.text("After.", message: "m1")]])

        var items: [ChatItem] = []
        var isMessageOpen = false
        for event in outcome.events {
            items.apply(event, isMessageOpen: &isMessageOpen)
        }
        #expect(items.map { $0.content } == [.agent("Before."), .checklist(halfDone), .agent("After.")])
        let sentMessage = String(describing: outcome.parameters(of: "session/prompt"))
        #expect(sentMessage.contains("/fix it") && sentMessage.contains("checklist"))
    }

    @Test func ignoresAListWithoutItems() {
        #expect(Checklist.read([]) == nil)
        #expect(Checklist.readCodex([]) == nil)
    }

    // MARK: Lists in messages

    @Test func readsListsFromMessagesOfAgentsWithoutATool() {
        var items = [ChatItem(.user("Do it"))]
        var isMessageOpen = false
        let firstList = "```checklist\n- [>] One\n- [ ] Two\n```"
        let events: [ChatEvent] = [
            .textAdded("I'll start.\n\n```check"), .textFinished("I'll start.\n\n" + firstList),
            .toolStarted(ToolUse(id: "1", kind: .read, title: "Read a.go")),
            .textAdded("```checklist\n- [x] One"), .textFinished("```checklist\n- [X] One\n- [>] Two\n```"),
            .textFinished("Going on.")
        ]
        for event in events {
            items.apply(event, isMessageOpen: &isMessageOpen)
        }
        #expect(items.dropFirst().map { $0.content } == [
            .agent("I'll start."), .checklist(halfDone),
            .tools([ToolUse(id: "1", kind: .read, title: "Read a.go")]), .agent("Going on.")
        ])
    }

    @Test func hidesAListThatIsStillBeingWritten() {
        #expect(ChecklistText("Hello.\n```checklist\n- [x] One\n- [").otherText == "Hello.")
    }

    /// The user can ask for a list like this, and then it belongs in the answer.
    @Test func leavesOrdinaryListsInTheText() {
        let answer = "Before a release:\n- [ ] Run the tests\n\n```\n- [x] Example\n```\n"
        #expect(ChecklistText(answer).otherText == answer)
        #expect(ChecklistText(answer).checklist == nil)
    }

    // MARK: In the chat

    @Test func eachMessageHasItsOwnList() {
        var items = [ChatItem(.user("First")), ChatItem(.checklist(halfDone)), ChatItem(.user("Second"))]
        #expect(items.latestChecklist == nil)

        var isMessageOpen = false
        let newList = Checklist(items: [.init(title: "Three")])
        items.apply(.checklistChanged(newList), isMessageOpen: &isMessageOpen)
        #expect(items.count == 4)
        #expect(items[1].content == .checklist(halfDone))
        #expect(items.latestChecklist == newList)
    }

    @Test func stoppingLeavesTheCurrentItemOpen() {
        var items = [ChatItem(.checklist(halfDone))]
        items.closeOpenWork()
        #expect(items.latestChecklist?.items.map { $0.status } == [.done, .waiting])
        #expect(items.latestChecklist?.doneCount == 1)
    }

    @Test func isSavedAndPassedOnToTheNextAgent() throws {
        let items = [ChatItem(.checklist(halfDone))]
        #expect(try JSONDecoder().decode([ChatItem].self, from: JSONEncoder().encode(items)) == items)
        #expect(items.transcript(maxCharacters: 1_000) == "The agent's checklist:\n- [x] One\n- [ ] Two")
    }

    // MARK: Asking for a list

    @Test func claudeCodeGetsTheToolAndTheRequest() {
        let arguments = ClaudeCodeAgent.chatArguments(for: makeTurn())
        #expect(arguments.contains("--append-system-prompt"))
        #expect(arguments.last?.contains("TodoWrite") == true)
        #expect(ClaudeCodeAgent.chatEnvironment(for: makeTurn()) == [
            "A": "1", "CLAUDE_CODE_ENABLE_TODO_TOOLS": "1", "CLAUDE_CODE_ENABLE_TASKS": "0",
            "CLAUDE_CODE_UPFRONT_TOOLS": "TodoWrite"
        ])

        let plainTurn = makeTurn(shouldKeepChecklist: false)
        #expect(!ClaudeCodeAgent.chatArguments(for: plainTurn).contains("--append-system-prompt"))
        #expect(ClaudeCodeAgent.chatEnvironment(for: plainTurn) == ["A": "1"])
    }

    /// A skill only starts when its name is at the very start of the message.
    @Test(arguments: [nil, "s"])
    func otherAgentsGetTheRequestAfterEachMessage(sessionID: String?) {
        let message = CodexAgent.makeMessage(for: makeTurn(sessionID: sessionID))
        #expect(message.hasPrefix("/fix it\n\n") && message.contains("todo or plan tool"))
        // What the agent is asked to write has to be what Crosscode can read.
        #expect(ChecklistText(message).checklist?.items.map { $0.status } == [.done, .inProgress, .waiting])
        #expect(CodexAgent.makeMessage(for: makeTurn(shouldKeepChecklist: false)) == "/fix it")
    }
}

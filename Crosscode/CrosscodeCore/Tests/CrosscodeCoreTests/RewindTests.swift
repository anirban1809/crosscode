import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct RewindTests {
    private func write(_ text: String, to name: String, in folder: String) throws {
        try text.write(toFile: folder + "/" + name, atomically: true, encoding: .utf8)
    }

    private func read(_ name: String, in folder: String) throws -> String {
        return try String(contentsOfFile: folder + "/" + name, encoding: .utf8)
    }

    private func exists(_ name: String, in folder: String) -> Bool {
        return FileManager.default.fileExists(atPath: folder + "/" + name)
    }

    private func makeSession(_ items: [ChatItem]) -> ChatSession {
        var session = ChatSession(
            title: "Hello", projectID: UUID(), environmentID: nil, agent: AgentChoice(harness: .claudeCode), mode: .edit)
        session.items = items
        session.agentSessionID = "session-1"
        return session
    }

    @Test func takesTheMessageAndEverythingAfterItOutOfTheChat() throws {
        let first = ChatItem(.user("First"))
        let answer = ChatItem(.agent("Answer"))
        let quote = QuotedText("Answer")
        let second = ChatItem(.user("Second"))
        let third = ChatItem(.user("Third"))
        var session = makeSession([
            first, answer, ChatItem(.quote(quote)), second, ChatItem(.agent("Another answer")),
            ChatItem(.quote(QuotedText("Another"))), third,
        ])
        let firstRecord = FileRecord(before: "a", after: "b")
        let secondRecord = FileRecord(before: "b", after: "c")
        let thirdRecord = FileRecord(before: "c")
        session.fileRecords = [first.id: firstRecord, second.id: secondRecord, third.id: thirdRecord]
        #expect(session.fileRecords(startingAt: second.id) == [secondRecord, thirdRecord])

        let rewoundMessage = session.rewind(to: second.id)
        let message = try #require(rewoundMessage)
        #expect(message.text == "Second")
        #expect(message.quote == quote)
        #expect(message.removedItems.count == 5)
        #expect(session.items == [first, answer])
        #expect(session.fileRecords == [first.id: firstRecord])
        // The agent would otherwise still remember the removed messages.
        #expect(session.agentSessionID == nil)
    }

    @Test func onlyGoesBackToMessagesOfTheUser() {
        let answer = ChatItem(.agent("Answer"))
        var session = makeSession([ChatItem(.user("First")), answer])
        let answerResult = session.rewind(to: answer.id)
        let unknownResult = session.rewind(to: UUID())
        #expect(answerResult == nil)
        #expect(unknownResult == nil)
        #expect(session.items.count == 2)
        #expect(session.agentSessionID == "session-1")
    }

    @Test func savesFileRecords() throws {
        let message = ChatItem(.user("First"))
        var session = makeSession([message])
        session.fileRecords = [message.id: FileRecord(before: "a", after: "b")]
        let loaded = try JSONDecoder().decode(ChatSession.self, from: JSONEncoder().encode(session))
        #expect(loaded == session)
    }

    @Test func restoresOnlyWhatTheAgentChanged() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let folder = test.projectPath
        let userGit = Git(folder: folder)
        let project = try await ProjectMaker.openExisting(folder: folder, usesGit: true)
        let workspace = try await Workspace.useFolder(of: project, storage: test.storage)
        let worktree = try Worktree(workspace: workspace, storage: test.storage)
        try write("old\n", to: "deleted.txt", in: folder)
        try write("mine\n", to: "mine.txt", in: folder)

        // The agent answers the first message. Names like "[id]" are patterns to git.
        var first = FileRecord(before: try await worktree.recordFiles(name: "1-before"))
        try write("first\n", to: "notes.txt", in: folder)
        try write("new\n", to: "[id].txt", in: folder)
        try FileManager.default.removeItem(atPath: folder + "/deleted.txt")
        first.after = try await worktree.recordFiles(name: "1-after")

        // The user changes their own files, and keeps everything.
        try write("mine, later\n", to: "mine.txt", in: folder)
        try write("i\n", to: "i.txt", in: folder)
        _ = try await worktree.commitAll(message: "Keep")

        // The agent answers the second message.
        var second = FileRecord(before: try await worktree.recordFiles(name: "2-before"))
        try write("second\n", to: "notes.txt", in: folder)
        second.after = try await worktree.recordFiles(name: "2-after")
        let statusBefore = try await userGit.run(["for-each-ref"])

        #expect(try await worktree.filesToRestore([second]) == ["notes.txt"])
        try await worktree.restoreFiles([second])
        #expect(try read("notes.txt", in: folder) == "first\n")
        #expect(exists("[id].txt", in: folder))
        #expect(try await worktree.uncommittedDiff().isEmpty)

        #expect(try await worktree.filesToRestore([first]) == ["[id].txt", "deleted.txt", "notes.txt"])
        try await worktree.restoreFiles([first, second])
        #expect(try read("notes.txt", in: folder) == "one\ntwo\nthree\n")
        #expect(try read("deleted.txt", in: folder) == "old\n")
        #expect(!exists("[id].txt", in: folder))
        #expect(try read("mine.txt", in: folder) == "mine, later\n")
        #expect(try read("i.txt", in: folder) == "i\n")
        #expect(try await worktree.filesToRestore([first, second]).isEmpty)

        // The user's own repository has nothing new in it.
        #expect(try await userGit.run(["for-each-ref"]) == statusBefore)
    }

    @Test func restoresAnAnswerThatNeverFinishedInASeparateCopy() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let workspace = try await Workspace.create(name: "Try", projectFolder: test.projectPath, storage: test.storage)
        let worktree = try Worktree(workspace: workspace, storage: test.storage)
        let record = FileRecord(before: try await worktree.recordFiles(name: "1-before"))
        try write("half done\n", to: "notes.txt", in: workspace.folder)
        try await worktree.restoreFiles([record])
        #expect(try read("notes.txt", in: workspace.folder) == "one\ntwo\nthree\n")
        // The project itself does not get to see the records.
        #expect(try await Git(folder: test.projectPath).run(["for-each-ref"]).contains("refs/worktree") == false)
    }

    @Test func putsPicturesBackInTheBox() async throws {
        let test = try await TestProject()
        defer { test.remove() }
        let picture = try DraftImage(name: "red.png", data: TestPicture.make(width: 4, height: 4, typeName: "public.png"))
        let sent = try test.storage.saveImages([picture])
        #expect(test.storage.readImages(sent).map(\.data) == [picture.data])
        test.storage.removeImages(in: [ChatItem(.images(sent))])
        #expect(test.storage.readImages(sent).isEmpty)
    }
}

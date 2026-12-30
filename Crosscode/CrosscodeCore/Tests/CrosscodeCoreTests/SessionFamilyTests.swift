import Foundation
import Testing
@testable import CrosscodeCore

@Suite struct SessionFamilyTests {
    private func makeSession(_ title: String, parentID: UUID? = nil) -> ChatSession {
        var session = ChatSession(
            title: title, projectID: UUID(), environmentID: nil, agent: AgentChoice(harness: .claudeCode, modelID: nil),
            mode: .edit)
        session.parentID = parentID
        return session
    }

    @Test func putsSubSessionsBelowTheirMainSession() {
        let first = makeSession("First")
        let second = makeSession("Second")
        let newerSub = makeSession("Newer sub", parentID: second.id)
        let olderSub = makeSession("Older sub", parentID: second.id)

        let listed = [newerSub, first, olderSub, second].withSubSessionsBelowMainSessions()
        #expect(listed.map(\.session.title) == ["First", "Second", "Newer sub", "Older sub"])
        #expect(listed.map(\.isSubSession) == [false, false, true, true])
    }

    @Test func keepsASubSessionWithoutItsMainSession() {
        let orphan = makeSession("Orphan", parentID: UUID())
        let listed = [orphan].withSubSessionsBelowMainSessions()
        #expect(listed == [ListedSession(session: orphan, isSubSession: false)])
    }

    @Test func readsSessionsFromBeforeThereWereSubSessions() throws {
        let session = makeSession("Main")
        let saved = try JSONEncoder().encode(session)
        #expect(!String(decoding: saved, as: UTF8.self).contains("parentID"))
        #expect(try JSONDecoder().decode(ChatSession.self, from: saved).parentID == nil)
    }
}

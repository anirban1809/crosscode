import Foundation

/// A session in a list, and whether it stands below its main session.
public struct ListedSession: Identifiable, Equatable, Sendable {
    public var session: ChatSession
    public var isSubSession: Bool
    public var id: UUID { return session.id }
}

extension Array where Element == ChatSession {
    /// Puts each sub-session right below its main session. The order stays the same otherwise.
    /// A sub-session whose main session is not in this list stands on its own.
    public func withSubSessionsBelowMainSessions() -> [ListedSession] {
        let listedIDs = Set(map { $0.id })
        var subSessions: [UUID: [ChatSession]] = [:]
        var mainSessions: [ChatSession] = []
        for session in self {
            if let parentID = session.parentID, listedIDs.contains(parentID) {
                subSessions[parentID, default: []].append(session)
            } else {
                mainSessions.append(session)
            }
        }

        var result: [ListedSession] = []
        for mainSession in mainSessions {
            result.append(ListedSession(session: mainSession, isSubSession: false))
            for subSession in subSessions[mainSession.id] ?? [] {
                result.append(ListedSession(session: subSession, isSubSession: true))
            }
        }
        return result
    }
}

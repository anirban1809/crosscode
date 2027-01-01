import CrosscodeCore
import Foundation

enum SessionStatus: CaseIterable {
    case working
    case needsReview
    case stopped
    case quiet

    init(session: ChatSession, isWorking: Bool) {
        if isWorking {
            self = .working
            return
        }
        if session.items.latestMessage?.isProblem == true {
            self = .stopped
            return
        }
        // A plan that waits for its next step also needs the user.
        let hasOpenPlan = session.mode == .steps && session.activePlan != nil
        self = session.hasChanges || hasOpenPlan ? .needsReview : .quiet
    }

    var label: String {
        switch self {
        case .working: return "Working"
        case .needsReview: return "Needs your review"
        case .stopped: return "Stopped with a problem"
        case .quiet: return "Done"
        }
    }
}

extension ChatSession {
    /// Says what is going on in this session, in a few words.
    /// `activity` is what the agent is doing right now, or nil when it is not working.
    func summary(activity: String?) -> String {
        if let activity {
            return activity
        }
        if items.latestMessage?.isProblem == true {
            return "Stopped with a problem"
        }
        if mode == .steps, let plan = activePlan, let stepIndex = plan.currentStepIndex {
            let step = "Step \(stepIndex + 1) of \(plan.steps.count)"
            switch plan.steps[stepIndex].status {
            case .review: return "\(step) is waiting for you"
            case .failed: return "\(step) did not finish"
            case .planned, .writing, .accepted: return stepIndex == 0 ? "The plan is ready" : "\(step) is next"
            }
        }
        if hasChanges {
            return "Changes to review"
        }
        switch items.latestMessage?.content {
        case .notice(let text):
            // The other states have no full stop, so leave it out here too.
            return text.hasSuffix(".") ? String(text.dropLast()) : text
        case .agent: return "Answered"
        case nil: return "Not started"
        default: return "Done"
        }
    }
}

struct SessionSection: Identifiable {
    enum Kind: Equatable {
        case project(UUID)
        case group(UUID)
        case other
    }

    var id: String
    var title: String
    var kind: Kind
    var sessions: [ChatSession]
}

/// The ways to arrange sessions in the sidebar of the chat view.
enum SessionGrouping: String, CaseIterable {
    case project
    case group
    case status
    case agent
    case date

    var label: String {
        switch self {
        case .project: return "By project"
        case .group: return "My groups"
        case .status: return "By status"
        case .agent: return "By agent"
        case .date: return "By date"
        }
    }

    func makeSections(from library: Library, isWorking: (UUID) -> Bool) -> [SessionSection] {
        // Threads from the editor are only listed there, and plugins have a page of their own.
        let pluginSessions = Set((library.pluginDrafts ?? []).map { $0.sessionID })
        let chats = library.sessions.filter { !$0.isCodeThread && !pluginSessions.contains($0.id) }
        let sessions = chats.sorted { $0.updatedAt > $1.updatedAt }
        switch self {
        case .project:
            return library.projects.map { project in
                let matching = sessions.filter { $0.projectID == project.id }
                return SessionSection(
                    id: project.id.uuidString, title: project.name, kind: .project(project.id), sessions: matching)
            }

        case .group:
            var sections = library.groups.map { group in
                let matching = sessions.filter { $0.groupID == group.id }
                return SessionSection(
                    id: group.id.uuidString, title: group.name, kind: .group(group.id), sessions: matching)
            }
            let ungrouped = sessions.filter { $0.groupID == nil }
            if !ungrouped.isEmpty {
                sections.append(SessionSection(id: "no group", title: "No group", kind: .other, sessions: ungrouped))
            }
            return sections

        case .status:
            let sections = SessionStatus.allCases.map { status in
                let matching = sessions.filter {
                    SessionStatus(session: $0, isWorking: isWorking($0.id)) == status
                }
                return SessionSection(id: status.label, title: status.label, kind: .other, sessions: matching)
            }
            return sections.filter { !$0.sessions.isEmpty }

        case .agent:
            let sections = HarnessKind.allCases.map { kind in
                let matching = sessions.filter { $0.agent.harness == kind }
                return SessionSection(id: kind.name, title: kind.name, kind: .other, sessions: matching)
            }
            return sections.filter { !$0.sessions.isEmpty }

        case .date:
            let calendar = Calendar.current
            let today = sessions.filter { calendar.isDateInToday($0.updatedAt) }
            let yesterday = sessions.filter { calendar.isDateInYesterday($0.updatedAt) }
            let earlier = sessions.filter {
                !calendar.isDateInToday($0.updatedAt) && !calendar.isDateInYesterday($0.updatedAt)
            }
            let sections = [
                SessionSection(id: "today", title: "Today", kind: .other, sessions: today),
                SessionSection(id: "yesterday", title: "Yesterday", kind: .other, sessions: yesterday),
                SessionSection(id: "earlier", title: "Earlier", kind: .other, sessions: earlier)
            ]
            return sections.filter { !$0.sessions.isEmpty }
        }
    }
}

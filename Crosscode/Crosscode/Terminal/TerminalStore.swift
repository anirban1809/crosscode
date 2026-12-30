import CrosscodeCore
import Foundation
import Observation

/// Where the terminal is, next to the chat or the code.
enum TerminalPlace: String {
    case right
    case below
}

/// Keeps the terminals of all sessions. There is one for each folder, so sessions that
/// work in the same folder also share a terminal.
@MainActor
@Observable
final class TerminalStore {
    var isShown = false
    /// True until the terminal has taken the keyboard.
    var isFocusRequested = false
    var place = AppSettings.terminalPlace {
        didSet {
            if sampleOutput == nil {
                AppSettings.terminalPlace = place
            }
        }
    }
    /// Shown instead of a real shell in screenshots.
    var sampleOutput: String?

    @ObservationIgnored private var sessions: [String: TerminalSession] = [:]

    func show() {
        isShown = true
        isFocusRequested = true
    }

    func showOrHide() {
        if isShown {
            isShown = false
        } else {
            show()
        }
    }

    func move(to newPlace: TerminalPlace) {
        place = newPlace
        show()
    }

    /// The terminal of this folder. Its shell only starts once it is on screen.
    func session(in folder: String, variables: [String: String]) -> TerminalSession {
        if let session = sessions[folder] {
            return session
        }
        let session = TerminalSession(folder: folder, variables: variables, sampleOutput: sampleOutput)
        sessions[folder] = session
        return session
    }

    func stop(in folder: String) {
        sessions[folder]?.stop()
        sessions[folder] = nil
    }

    func stopAll() {
        for session in sessions.values {
            session.stop()
        }
        sessions = [:]
    }
}

extension AppModel {
    /// Pages such as Settings have no terminal.
    var hasTerminal: Bool {
        switch page {
        case .newSession, .session: return true
        default: return false
        }
    }

    /// The project of the session on screen, or else the chosen project.
    var terminalProject: Project? {
        return project(selectedSession?.projectID ?? newSession.projectID)
    }

    var terminal: TerminalSession {
        let project = terminalProject
        let environmentID = selectedSession == nil ? newSession.environmentID : selectedSession?.environmentID
        let environment = project?.environments.first { $0.id == environmentID }
        return terminals.session(in: terminalFolder(project: project), variables: environment?.variableValues ?? [:])
    }

    /// A session that works in its own copy of the project has its terminal there too.
    private func terminalFolder(project: Project?) -> String {
        let folders = [selectedSession?.workspace?.folder, project?.folder]
        for case let folder? in folders {
            if usesSampleData || FileManager.default.fileExists(atPath: folder) {
                return folder
            }
        }
        return NSHomeDirectory()
    }

    /// Commands in the terminal use the same files as the code view and the list of changes.
    func terminalKeyboardChanged(isInTerminal: Bool) {
        if isInTerminal {
            code.save()
        } else {
            reloadFiles()
            reloadCode()
            Task { await reloadBranches() }
        }
    }

    /// Stops the terminal of a session that is gone, unless something else still uses the folder.
    func stopUnusedTerminal(of session: ChatSession) {
        guard let workspace = session.workspace, !workspace.isProjectFolder else {
            return
        }
        let isShared = library.sessions.contains { $0.workspace?.folder == workspace.folder }
        if !isShared {
            terminals.stop(in: workspace.folder)
        }
    }
}

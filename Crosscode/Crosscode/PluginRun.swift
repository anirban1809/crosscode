import AppKit
import CrosscodeCore
import Observation

/// One open plugin: what it shows, and the process that runs its script.
@MainActor
@Observable
final class PluginRun {
    /// What the preview does with text that an installed plugin would put somewhere else.
    struct PreviewedText: Equatable {
        var explanation: String
        var text: String
    }

    /// Does what the plugin asks of the app. Nil in a preview, which only shows what would happen.
    struct AppActions {
        var draftMessage: (String) -> Void
        var startSession: (String) throws -> Void
        var openFile: (String, Int?) throws -> Void
    }

    private struct AccessRequest {
        var access: PluginAccess
        var waiting: CheckedContinuation<Bool, Never>
    }

    let package: PluginPackage
    /// The project that it works with.
    let projectID: UUID?
    /// What the user typed after its name. Empty when there was nothing.
    private let request: String
    private let actions: AppActions?

    /// Nil until the script has shown something.
    private(set) var view: PluginBlock?
    private(set) var problem: PluginProblem?
    private(set) var hasEnded = false
    private(set) var previewedText: PreviewedText?
    private var busyActions: Set<String> = []
    private var accessRequests: [AccessRequest] = []
    /// What the user allowed in this preview.
    private(set) var acceptedAccess: Set<PluginAccess>
    /// Values that the script has not heard of yet. Without these, letters would disappear while typing.
    private var newValues: [String: PluginValue] = [:]
    /// The last change of each value, by the id of the message to the script.
    private var newestChanges: [String: Int] = [:]

    private var process: PluginProcess?
    private var services: PluginServices?
    private var calls: [Int: Task<Void, Never>] = [:]

    init(
        package: PluginPackage, projectID: UUID?, request: String = "", actions: AppActions?,
        acceptedAccess: Set<PluginAccess> = []
    ) {
        self.package = package
        self.projectID = projectID
        self.request = request
        self.actions = actions
        self.acceptedAccess = acceptedAccess
    }

    var isPreview: Bool { return actions == nil }

    func start(with services: PluginServices) {
        self.services = services
        let process = PluginProcess { [weak self] event in
            self?.handle(event)
        }
        self.process = process
        process.start(script: package.script, request: request)
    }

    func stop() {
        process?.stop()
        process = nil
        for call in calls.values {
            call.cancel()
        }
        calls = [:]
        for request in accessRequests {
            request.waiting.resume(returning: false)
        }
        accessRequests = []
    }

    // MARK: What the user does

    func act(_ action: PluginBlock.Action) {
        problem = nil
        previewedText = nil
        process?.act(action.name, argument: action.argument)
    }

    func isBusy(_ action: PluginBlock.Action) -> Bool {
        return busyActions.contains(action.name)
    }

    func value(of input: PluginBlock.Input) -> PluginValue {
        return newValues[input.name] ?? input.value
    }

    func change(_ input: PluginBlock.Input, to value: PluginValue) {
        guard let process, value != self.value(of: input) else {
            return
        }
        newValues[input.name] = value
        newestChanges[input.name] = process.change(input.name, to: value, action: input.changeAction)
    }

    // MARK: Permission in a preview

    /// The first thing that waits for the user's permission.
    var requestedAccess: PluginAccess? { return accessRequests.first?.access }

    /// The user has not installed the plugin yet, so they did not agree to anything so far.
    func askUser(about access: PluginAccess) async -> Bool {
        if acceptedAccess.contains(access) {
            return true
        }
        if process == nil {
            return false
        }
        return await withCheckedContinuation { waiting in
            accessRequests.append(AccessRequest(access: access, waiting: waiting))
        }
    }

    func answer(_ access: PluginAccess, isAllowed: Bool) {
        if isAllowed {
            acceptedAccess.insert(access)
        }
        let answered = accessRequests.filter { $0.access == access }
        accessRequests.removeAll { $0.access == access }
        for request in answered {
            request.waiting.resume(returning: isAllowed)
        }
    }

    // MARK: What the script does

    private func handle(_ event: PluginProcess.Event) {
        switch event {
        case .show(let newView, let newBusyActions):
            view = newView
            busyActions = Set(newBusyActions)
        case .problem(let newProblem):
            problem = newProblem
        case .handled(let id):
            for (name, newestChange) in newestChanges where newestChange == id {
                newestChanges[name] = nil
                newValues[name] = nil
            }
        case .call(let id, let name, let arguments):
            calls[id] = Task { [weak self] in
                await self?.answerCall(id, name: name, arguments: arguments)
            }
        case .ended(let reason):
            stop()
            busyActions = []
            hasEnded = true
            problem = PluginProblem(message: reason)
        }
    }

    private func answerCall(_ id: Int, name: String, arguments: [PluginValue]) async {
        do {
            let value: PluginValue
            if try useApp(name, arguments: arguments) {
                value = .nothing
            } else if let services {
                value = try await services.answer(name, arguments: arguments)
            } else {
                return
            }
            process?.answer(call: id, with: value)
        } catch {
            process?.answer(call: id, problem: error.localizedDescription)
        }
        calls[id] = nil
    }

    /// Does the calls that change something on screen. Returns false for all others.
    private func useApp(_ name: String, arguments: [PluginValue]) throws -> Bool {
        guard ["chat.draft", "chat.start", "files.open", "copy"].contains(name) else {
            return false
        }
        guard let text = arguments.first?.text else {
            throw CrosscodeError("crosscode.\(name) needs text.")
        }
        switch name {
        case "chat.draft":
            if let actions {
                actions.draftMessage(text)
            } else {
                previewedText = PreviewedText(explanation: "Once installed, this goes to your message box:", text: text)
            }
        case "chat.start":
            if let actions {
                try actions.startSession(text)
            } else {
                previewedText = PreviewedText(
                    explanation: "Once installed, this starts a new session with this message:", text: text)
            }
        case "files.open":
            // Both kinds of path can lead to a file outside the project.
            if text.hasPrefix("/") || text.components(separatedBy: "/").contains("..") {
                throw CrosscodeError("\(text) is not a file of this project.")
            }
            try openFile(text, line: arguments.dropFirst().first)
        default:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text, forType: .string)
        }
        return true
    }

    private func openFile(_ path: String, line: PluginValue?) throws {
        var lineNumber: Int?
        if case .number(let number)? = line, number >= 1, number < Double(Int32.max) {
            lineNumber = Int(number)
        }
        if let actions {
            try actions.openFile(path, lineNumber)
        } else {
            previewedText = PreviewedText(explanation: "Once installed, this opens the file:", text: path)
        }
    }
}

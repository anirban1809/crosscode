import CrosscodeCore
import Foundation

/// Opens, makes and installs plugins.
extension AppModel {
    // MARK: Looking things up

    var pluginDrafts: [PluginDraft] { return library.pluginDrafts ?? [] }

    func pluginDraft(_ id: UUID) -> PluginDraft? {
        return pluginDrafts.first { $0.id == id }
    }

    /// Nil for a normal session.
    func pluginDraft(of sessionID: UUID) -> PluginDraft? {
        return pluginDrafts.first { $0.sessionID == sessionID }
    }

    func installedPlugin(_ id: String) -> InstalledPlugin? {
        return plugins.installed.first { $0.id == id }
    }

    /// The installed plugins that the user may be typing the name of, such as "/rel".
    func pluginSuggestions(for message: String) -> [PluginManifest] {
        guard message.hasPrefix("/") else {
            return []
        }
        let manifests = plugins.installed.compactMap { $0.package?.manifest }
        return manifests.filter { $0.typedText.hasPrefix(message.lowercased()) }
    }

    /// The plugin that this message opens, or nil for a message to the agent.
    func plugin(typedAs message: String) -> PluginManifest? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return pluginSuggestions(for: text).first { $0.typedText == text }
    }

    // MARK: Opening

    func openPlugins() {
        reloadPlugins()
        page = .plugins
    }

    func reloadPlugins() {
        if !usesSampleData {
            plugins.installed = storage.installedPlugins()
        }
    }

    /// Opens a plugin next to the chat on screen, when it is made for that. Otherwise it gets its own page.
    func openPlugin(_ id: String) {
        reloadPlugins()
        guard let package = installedPlugin(id)?.package else {
            errorMessage = installedPlugin(id)?.problem ?? "This plugin is not installed any more."
            return
        }
        if case .session(let sessionID) = page, let session = session(sessionID), view == .chat,
           package.manifest.kind == .ui, package.manifest.place == .panel {
            isShowingChanges = false
            let folder = pluginFolder(of: session.projectID, session: session)
            run(package, projectID: session.projectID, folder: folder, sessionID: sessionID)
            return
        }
        let projectID = selectedSession?.projectID ?? newSession.projectID
        page = .plugin(id)
        if package.manifest.kind == .ui {
            run(package, projectID: projectID, folder: pluginFolder(of: projectID), sessionID: nil)
        }
    }

    /// Starts the open plugin again, for another project or after a problem.
    func reopenPlugin(projectID: UUID?) {
        guard case .plugin(let id) = page, let package = installedPlugin(id)?.package else {
            return
        }
        run(package, projectID: projectID, folder: pluginFolder(of: projectID), sessionID: nil)
    }

    private func run(_ package: PluginPackage, projectID: UUID?, folder: CodeFolder?, sessionID: UUID?) {
        let actions = PluginRun.AppActions(
            draftMessage: { [weak self] text in self?.draftMessage(text, sessionID: sessionID, projectID: projectID) },
            startSession: { [weak self] text in self?.draftMessage(text, sessionID: nil, projectID: projectID) },
            openFile: { [weak self] path, line in self?.openFile(path, line: line, projectID: projectID) })
        let newRun = PluginRun(package: package, projectID: projectID, actions: actions)
        let services = makePluginServices(
            for: package, dataID: package.manifest.id, folder: folder, projectID: projectID,
            // The user agreed to all of its permissions when they installed it.
            isAccepted: { _ in true })
        plugins.open(newRun, with: services, asPanel: sessionID != nil)
    }

    private func makePluginServices(
        for package: PluginPackage, dataID: String, folder: CodeFolder?, projectID: UUID?,
        isAccepted: @escaping @Sendable (PluginAccess) async -> Bool
    ) -> PluginServices {
        // Some users keep the key of their agent in the environment of the project.
        // Only the agent gets these variables, not the plugin.
        let environment = project(projectID)?.environments.first
        return PluginServices(
            permissions: package.manifest.allowed, dataID: dataID, storage: storage, folder: folder,
            agent: newSessionAgent, agentVariables: environment?.variableValues ?? [:], isAccepted: isAccepted)
    }

    /// The files that a plugin sees: those of the session's own copy, or else the project folder.
    private func pluginFolder(of projectID: UUID?, session: ChatSession? = nil) -> CodeFolder? {
        guard let project = project(projectID) else {
            return nil
        }
        var folder = project.folder
        if let copy = session?.workspace?.folder, FileManager.default.fileExists(atPath: copy) {
            folder = copy
        }
        return CodeFolder(folder: folder, usesGit: project.usesGit)
    }

    /// Puts text in the message box, below what the user already typed. The user still has to send it.
    private func draftMessage(_ text: String, sessionID: UUID?, projectID: UUID?) {
        if let sessionID {
            drafts[sessionID] = add(text, to: drafts[sessionID] ?? "")
            return
        }
        openNewSession(projectID: projectID)
        view = .chat
        newSession.message = add(text, to: newSession.message)
    }

    private func add(_ text: String, to message: String) -> String {
        return message.isEmpty ? text : message + "\n\n" + text
    }

    private func openFile(_ path: String, line: Int?, projectID: UUID?) {
        if case .plugin = page {
            // The editor shows the project of the next new session.
            openNewSession(projectID: projectID)
        }
        if let line {
            openFile(path, lines: line...line)
        } else {
            openFile(path)
        }
    }

    // MARK: Chat plugins

    /// Starts a conversation with the instructions of the plugin.
    func startChat(with package: PluginPackage, answers: [String], projectID: UUID?) {
        guard let message = package.manifest.firstMessage(answers: answers), let agent = newSessionAgent,
              let project = project(projectID) else {
            return
        }
        let mode: SessionMode = package.manifest.canEditFiles == true ? .edit : .ask
        var session = ChatSession(
            title: package.manifest.name, projectID: project.id, environmentID: project.environments.first?.id,
            agent: agent, mode: mode)
        session.permissionMode = AppSettings.permissionMode.adjusted(for: agent.harness, in: mode)
        session.workPlace = newSessionWorkPlace
        session.startedInCodeView = false
        session.instructions = package.instructions
        view = .chat
        open(session, message: message, images: [])
    }

    // MARK: Making a plugin

    /// Starts a conversation in which the agent writes a new plugin.
    func startPlugin(message: String, images: [DraftImage], agent: AgentChoice?, previewProjectID: UUID?) {
        let trimmedMessage = message.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedMessage.isEmpty, let agent else {
            return
        }
        var session = makePluginSession(title: makeFirstTitle(from: trimmedMessage), agent: agent)
        do {
            let draft = try storage.makePluginDraft(sessionID: session.id, previewProjectID: previewProjectID)
            session.projectID = draft.project.id
            library.pluginDrafts = pluginDrafts + [draft]
            view = .chat
            open(session, message: trimmedMessage, images: images, on: .pluginDraft(draft.id))
        } catch {
            errorMessage = "Crosscode could not make a folder for the plugin: \(error.localizedDescription)"
        }
    }

    private func makePluginSession(title: String, agent: AgentChoice) -> ChatSession {
        // The project is filled in once the draft has one.
        var session = ChatSession(title: title, projectID: UUID(), environmentID: nil, agent: agent, mode: .edit)
        session.permissionMode = .acceptEdits
        session.workPlace = .projectFolder
        session.startedInCodeView = false
        session.instructions = PluginGuide.instructions
        return session
    }

    func openPluginDraft(_ id: UUID) {
        view = .chat
        page = .pluginDraft(id)
    }

    /// Goes on with the draft that this plugin was made from. Without one, a copy of the plugin is the draft.
    func editPlugin(_ id: String) {
        if let draft = pluginDrafts.first(where: { $0.installedID == id }) {
            openPluginDraft(draft.id)
            return
        }
        guard let package = installedPlugin(id)?.package, let agent = newSessionAgent else {
            return
        }
        var session = makePluginSession(title: package.manifest.name, agent: agent)
        do {
            var draft = try storage.makePluginDraft(
                sessionID: session.id, previewProjectID: newSession.projectID, copyOf: package)
            draft.installedID = id
            session.projectID = draft.project.id
            library.pluginDrafts = pluginDrafts + [draft]
            library.sessions.insert(session, at: 0)
            save()
            openPluginDraft(draft.id)
        } catch {
            errorMessage = "Crosscode could not copy the plugin: \(error.localizedDescription)"
        }
    }

    func removePluginDraft(_ draft: PluginDraft) {
        if page == .pluginDraft(draft.id) {
            page = .plugins
        }
        // Also stops the agent that works on it.
        removeFromList(draft.sessionID)
        library.pluginDrafts = pluginDrafts.filter { $0.id != draft.id }
        save()
        do {
            try storage.removePluginDraft(draft)
        } catch {
            errorMessage = "Crosscode could not delete the files of the draft: \(error.localizedDescription)"
        }
    }

    // MARK: Preview

    /// Shows the newest version of the plugin on screen. Does nothing on other pages.
    /// Without `isForced`, a plugin that did not change stays as it is.
    func reloadPluginPreview(isForced: Bool = false) {
        guard case .pluginDraft(let id) = page, let draft = pluginDraft(id), !isWorking(draft.sessionID) else {
            return
        }
        guard PluginPackage.hasManifest(in: draft.folder) else {
            plugins.closePreview(of: id)
            plugins.preview = .empty
            return
        }
        do {
            let package = try PluginPackage.read(draft.folder)
            if package == plugins.preview.package && !isForced {
                return
            }
            plugins.closePreview(of: id)
            plugins.preview = .ready(package)
            if package.manifest.kind == .ui {
                runPreview(of: package, draft: draft)
            }
        } catch {
            plugins.closePreview(of: id)
            plugins.preview = .broken(error.localizedDescription)
        }
    }

    private func runPreview(of package: PluginPackage, draft: PluginDraft) {
        let projectID = draft.previewProjectID
        let newRun = PluginRun(
            package: package, projectID: projectID, actions: nil, acceptedAccess: plugins.acceptedAccess(of: draft.id))
        let services = makePluginServices(
            for: package, dataID: draft.dataID, folder: pluginFolder(of: projectID), projectID: projectID
        ) { [weak newRun] access in
            return await newRun?.askUser(about: access) ?? false
        }
        plugins.open(newRun, with: services)
    }

    func setPreviewProject(_ projectID: UUID, of draftID: UUID) {
        guard let index = library.pluginDrafts?.firstIndex(where: { $0.id == draftID }) else {
            return
        }
        library.pluginDrafts?[index].previewProjectID = projectID
        save()
        reloadPluginPreview(isForced: true)
    }

    /// Sends the problem to the agent that writes the plugin.
    func askToFix(_ problem: PluginProblem, in draft: PluginDraft) {
        var place = ""
        if let line = problem.line {
            place = " in main.js, line \(line)"
        }
        send("The preview shows a problem\(place). Please fix it.\n\n```\n\(problem.message)\n```", to: draft.sessionID)
    }

    // MARK: Installing

    /// Installs exactly what the user saw in the dialog.
    func install(_ package: PluginPackage) {
        plugins.packageToInstall = nil
        do {
            try storage.install(package)
        } catch {
            errorMessage = "Crosscode could not install the plugin: \(error.localizedDescription)"
            return
        }
        if case .pluginDraft(let draftID) = page,
           let index = library.pluginDrafts?.firstIndex(where: { $0.id == draftID }) {
            library.pluginDrafts?[index].installedID = package.manifest.id
            save()
        }
        openPlugins()
    }

    /// The draft that it was made from stays, so the user can install it again.
    func removePlugin(_ id: String) {
        do {
            try storage.removePlugin(id)
        } catch {
            errorMessage = "Crosscode could not remove the plugin: \(error.localizedDescription)"
        }
        for index in pluginDrafts.indices where pluginDrafts[index].installedID == id {
            library.pluginDrafts?[index].installedID = nil
        }
        save()
        openPlugins()
    }
}

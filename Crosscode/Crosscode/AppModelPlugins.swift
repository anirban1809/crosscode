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
        return usableManifests.filter { $0.typedText.hasPrefix(message.lowercased()) }
    }

    /// The plugin that this message opens, or nil for a message to the agent.
    func plugin(typedAs message: String) -> PluginManifest? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return pluginSuggestions(for: text).first { $0.typedText == text }
    }

    private var usableManifests: [PluginManifest] {
        return plugins.installed.compactMap { $0.package?.manifest }
    }

    /// The installed plugins that the user may be typing the name of, such as "@rel".
    func mentionSuggestions(for message: String) -> [PluginManifest] {
        return PluginMention.suggestions(for: message, from: usableManifests)
    }

    /// The plugin that this message uses in the chat, or nil for an ordinary message.
    func pluginMention(in message: String) -> PluginMention? {
        return PluginMention.find(in: message, from: usableManifests)
    }

    // MARK: About a plugin

    /// Shows what a plugin is for, who made it and which versions there are.
    func openPluginInfo(_ id: String) {
        reloadPlugins()
        plugins.infoPart = .readme
        page = .pluginInfo(id)
        reloadPluginVersions()
    }

    /// Reads the versions of the plugin that the user looks at. Does nothing on other pages.
    private func reloadPluginVersions() {
        guard case .pluginInfo(let id) = page, !usesSampleData else {
            return
        }
        plugins.forgetVersions()
        Task {
            var versions: [PluginVersion]?
            var problem: String?
            do {
                // Otherwise a plugin from before there were versions would have none.
                try await storage.keepInstalledVersion(of: id)
                versions = try await PluginHistory(pluginID: id, storage: storage).versions()
            } catch {
                problem = "Crosscode could not read the versions: \(error.localizedDescription)"
            }
            // The user may have opened another page in the meantime.
            if page == .pluginInfo(id) {
                plugins.versions = versions
                plugins.versionsProblem = problem
            }
        }
    }

    /// What this version changed. Nil when that can't be read. The user then sees why.
    func changes(in version: PluginVersion, of pluginID: String) async -> [FileDiff]? {
        do {
            return try await PluginHistory(pluginID: pluginID, storage: storage).changes(in: version)
        } catch {
            if Task.isCancelled {
                // The user closed the changes before they were read.
                return nil
            }
            errorMessage = "Crosscode could not read what changed: \(error.localizedDescription)"
            return nil
        }
    }

    /// Asks before it goes back, because an earlier version can have other permissions.
    func askToGoBack(to version: PluginVersion, of pluginID: String) {
        Task {
            do {
                let package = try await PluginHistory(pluginID: pluginID, storage: storage).package(of: version)
                plugins.installation = PluginBrowser.Installation(package: package, earlierVersion: version)
            } catch {
                errorMessage = "Crosscode could not read this version: \(error.localizedDescription)"
            }
        }
    }

    /// Opens the draft of the plugin, with a request for the agent. The user still has to send it.
    func askForReadme(of pluginID: String) {
        editPlugin(pluginID)
        guard case .pluginDraft(let draftID) = page, let draft = pluginDraft(draftID) else {
            return
        }
        let request = "Write a README.md for this plugin, and add \"pluginVersion\" to plugin.json. "
            + "PLUGIN_GUIDE.md says what belongs in them. The author is: "
        if drafts[draft.sessionID, default: ""].isEmpty {
            drafts[draft.sessionID] = request
        }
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

    /// `session` is the chat that the plugin is in. Nil means that it uses the agent of a new session.
    private func makePluginServices(
        for package: PluginPackage, dataID: String, folder: CodeFolder?, projectID: UUID?, session: ChatSession? = nil,
        isAccepted: @escaping @Sendable (PluginAccess) async -> Bool
    ) -> PluginServices {
        // Some users keep the key of their agent in the environment of the project.
        // Only the agent gets these variables, not the plugin.
        var environment = project(projectID)?.environments.first
        if let session {
            environment = self.environment(for: session)
        }
        return PluginServices(
            permissions: package.manifest.allowed, dataID: dataID, storage: storage, folder: folder,
            agent: session?.agent ?? newSessionAgent, agentVariables: environment?.variableValues ?? [:], isAccepted: isAccepted)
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

    // MARK: Using a plugin in a chat

    /// Shows a plugin between the messages of a chat, where the user can work with it.
    func openInChat(_ mention: PluginMention, sessionID: UUID) {
        let item = ChatItem(.plugin(PluginUse(mention)))
        update(sessionID) { session in
            session.items.append(item)
            session.updatedAt = Date()
        }
        save()
        if mention.manifest.kind == .ui {
            runInChat(item.id, sessionID: sessionID)
        }
    }

    /// Starts the plugin of this entry, also when it was running already.
    func runInChat(_ itemID: UUID, sessionID: UUID) {
        guard let session = session(sessionID), let item = session.items.first(where: { $0.id == itemID }),
              case .plugin(let use) = item.content else {
            return
        }
        reloadPlugins()
        guard let package = installedPlugin(use.pluginID)?.package, package.manifest.kind == .ui else {
            // The entry in the chat says what is wrong.
            return
        }
        let projectID = session.projectID
        let actions = PluginRun.AppActions(
            draftMessage: { [weak self] text in self?.draftMessage(text, sessionID: sessionID, projectID: projectID) },
            startSession: { [weak self] text in
                try self?.checkIsOnScreen(sessionID)
                self?.draftMessage(text, sessionID: nil, projectID: projectID)
            },
            openFile: { [weak self] path, line in
                try self?.checkIsOnScreen(sessionID)
                self?.openFile(path, line: line, projectID: projectID)
            })
        let newRun = PluginRun(package: package, projectID: projectID, request: use.request, actions: actions)
        let services = makePluginServices(
            for: package, dataID: package.manifest.id, folder: pluginFolder(of: projectID, session: session),
            projectID: projectID, session: session,
            // The user agreed to all of its permissions when they installed it.
            isAccepted: { _ in true })
        plugins.openInChat(newRun, with: services, itemID: itemID)
    }

    /// A plugin in a chat goes on while the user is somewhere else. It must not take them away from there.
    private func checkIsOnScreen(_ sessionID: UUID) throws {
        if selectedSession?.id != sessionID {
            throw CrosscodeError("This only works while the chat of the plugin is open. Try again now.")
        }
    }

    /// Takes the plugin out of the chat.
    func closeInChat(_ item: ChatItem, sessionID: UUID) {
        plugins.closeInChat([item])
        update(sessionID) { session in
            session.items.removeAll { $0.id == item.id }
        }
        save()
    }

    /// Sends the answers from the form of a chat plugin. The message takes the place of the form.
    func sendForm(of package: PluginPackage, answers: [String], item: ChatItem, sessionID: UUID) {
        guard let request = package.manifest.firstMessage(answers: answers), !isWorking(sessionID) else {
            return
        }
        closeInChat(item, sessionID: sessionID)
        send(PluginMention(manifest: package.manifest, request: request).message, to: sessionID)
    }

    /// A message that uses a chat plugin, ready for the agent.
    struct ChatPluginMessage {
        var messageForAgent: String
        var canEditFiles: Bool
    }

    /// Nil for a message that uses no chat plugin.
    func chatPlugin(for message: String) -> ChatPluginMessage? {
        if pluginMention(in: message) == nil {
            return nil
        }
        // The files may have changed since the list was made.
        reloadPlugins()
        guard let mention = pluginMention(in: message), mention.manifest.kind == .chat,
              let package = installedPlugin(mention.manifest.id)?.package else {
            return nil
        }
        return ChatPluginMessage(
            messageForAgent: mention.messageForAgent(instructions: package.instructions),
            canEditFiles: package.manifest.canEditFiles == true)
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
        if let draft = pluginDraft(id), !usesSampleData, !isWorking(draft.sessionID) {
            // With an older guide the agent can still go on, so a problem here is not worth a message.
            try? storage.updateGuide(of: draft)
        }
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

    /// Installs exactly what the user saw in the dialog. `note` says what changed, and can be empty.
    func install(_ package: PluginPackage, note: String) {
        plugins.installation = nil
        let startPage = page
        Task {
            do {
                let problem = try await storage.installVersion(package, note: note)
                finishInstalling(package, from: startPage)
                if let problem {
                    errorMessage = "The plugin is installed, but Crosscode could not keep it as a version: \(problem)"
                }
            } catch {
                errorMessage = "Crosscode could not install the plugin: \(error.localizedDescription)"
            }
        }
    }

    private func finishInstalling(_ package: PluginPackage, from startPage: Page) {
        // An earlier version must not go on with the permissions that it had.
        plugins.closeInChats(pluginID: package.manifest.id)
        if case .pluginDraft(let draftID) = startPage,
           let index = library.pluginDrafts?.firstIndex(where: { $0.id == draftID }) {
            library.pluginDrafts?[index].installedID = package.manifest.id
            save()
        }
        reloadPlugins()
        if page == .pluginInfo(package.manifest.id) {
            reloadPluginVersions()
        } else if page == startPage {
            page = .plugins
        }
    }

    /// The draft that it was made from stays, so the user can install it again.
    func removePlugin(_ id: String) {
        plugins.closeInChats(pluginID: id)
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

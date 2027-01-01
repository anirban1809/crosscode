import AppKit
import CrosscodeCore
import Observation

/// Holds everything the window shows, and starts the work behind each button.
@MainActor
@Observable
final class AppModel {
    enum Page: Equatable {
        case newSession
        case session(UUID)
        case projects
        /// Nil means a new environment.
        case environment(projectID: UUID, environment: WorkEnvironment?)
        /// Projects that other agents already know.
        case importProjects
        case skills
        case plugins
        /// Asks what a new plugin should do.
        case newPlugin
        /// An installed plugin, by its id.
        case plugin(String)
        /// What an installed plugin is for and who made it, by its id.
        case pluginInfo(String)
        /// A plugin that the user is making, with its preview.
        case pluginDraft(UUID)
        case settings(SettingsPage)
    }

    /// Settings has a page for each topic. The sidebar lists them in this order.
    enum SettingsPage: CaseIterable {
        case appearance
        case sessions
        case editor
        case agents
        case languages
        case files

        var label: String {
            switch self {
            case .appearance: return "Appearance"
            case .sessions: return "Sessions"
            case .editor: return "Editor"
            case .agents: return "Agents"
            case .languages: return "Git and languages"
            case .files: return "Files"
            }
        }

        var icon: String {
            switch self {
            case .appearance: return "paintpalette"
            case .sessions: return "bubble.left"
            case .editor: return "curlybraces"
            case .agents: return "cpu"
            case .languages: return "hammer"
            case .files: return "folder"
            }
        }
    }

    /// The two ways to work. Threads from the editor don't show up in the chat view.
    enum MainView: String, CaseIterable {
        case chat
        /// Code on the left, with threads about it on the right. The user sees this as "Editor".
        case code

        var label: String {
            switch self {
            case .chat: return "Chat"
            case .code: return "Editor"
            }
        }

        var icon: String {
            switch self {
            case .chat: return "bubble.left"
            case .code: return "chevron.left.forwardslash.chevron.right"
            }
        }
    }

    enum Sheet: Identifiable {
        case newProject

        var id: String {
            switch self {
            case .newProject: return "new project"
            }
        }
    }

    var library = Library()
    var harnesses: [HarnessInfo] = HarnessKind.allCases.map { HarnessInfo(kind: $0, status: .loading) }
    /// The uncommitted changes in the session on screen.
    var files: [FileDiff] = []
    /// What each busy session is doing right now.
    var activity: [UUID: String] = [:]
    /// What agents want to do and need permission for, for each session. The first one is on screen.
    var permissionRequests: [UUID: [PermissionRequest]] = [:]
    /// The agents that wait for an answer, by the id of their request.
    private var waitingAgents: [String: CheckedContinuation<PermissionAnswer, Never>] = [:]

    var page = Page.newSession {
        didSet {
            reloadFiles()
            if page != oldValue {
                plugins.close()
                isShowingChangesOverCode = false
                code.select(nil)
                code.save()
            }
        }
    }
    var view = AppSettings.mainView {
        didSet {
            if !usesSampleData {
                AppSettings.mainView = view
            }
            code.save()
        }
    }
    /// Whether the changes are open next to a chat in the chat view.
    var isShowingChanges = false
    /// Whether the changes of an editor thread are open, in the place of the code.
    private var isShowingChangesOverCode = false
    var areChangesOnScreen: Bool {
        switch view {
        case .chat: return isShowingChanges
        case .code: return isShowingChangesOverCode
        }
    }
    var sheet: Sheet?
    /// The projects whose environments are open on the projects page. They stay open while the user
    /// edits an environment on its own page.
    var openProjectIDs: Set<UUID> = []
    private var pageBeforeEnvironment = Page.projects
    private var pageBeforeSettings = Page.newSession
    private var pageBeforeSkills = Page.newSession
    var installation: Installation?
    var errorMessage: String?

    /// Text the user typed but has not sent, for each session.
    var drafts: [UUID: String] = [:]
    /// Pictures the user added but has not sent, for each session.
    var draftImages: [UUID: [DraftImage]] = [:]
    /// Text that is selected in a conversation right now, for each session. The user can add it
    /// to their next message, or hand it off to a new chat.
    private(set) var selectedText: [UUID: SelectedText] = [:]
    /// Text the user added to their next message, for each session.
    private(set) var attachedText: [UUID: QuotedText] = [:]
    /// The code that a rewound message was about, for each session. It is sent again with the next message.
    private(set) var rewoundCode: [UUID: CodeSelection] = [:]
    /// The files that the messages of each session can link to.
    var fileNames: [UUID: FileNames] = [:]
    /// What the user may want to ask next, for each session with a new answer.
    var suggestions: [UUID: [String]] = [:]
    var newSession = NewSessionChoices()
    /// The branches of each project that a new session was opened for.
    var branches: [UUID: [Branch]] = [:]
    /// The skills of all agents that Crosscode found last. They are for work in `skillsFolder`.
    private var skills: [Skill] = []
    private var skillsFolder: String?
    let skillBrowser = SkillBrowser()
    let plugins = PluginBrowser()
    let code = CodeBrowser()
    let terminals = TerminalStore()
    let agentSignIn = AgentSignIn()
    let developerTools = DeveloperTools()

    struct SelectedText: Equatable {
        /// The message that the text is in.
        var itemID: UUID
        var ranges: [NSRange]
        var quote: QuotedText
    }

    /// Selected text that a new session will be about.
    struct Handoff: Equatable {
        /// The main session, which the new one will stand below.
        var parentID: UUID
        var quote: QuotedText
    }

    /// Nil means that the choice from the Settings page counts.
    struct NewSessionChoices {
        var message = ""
        var images: [DraftImage] = []
        var projectID: UUID?
        var environmentID: UUID?
        var agent: AgentChoice?
        var permissionMode: PermissionMode?
        var workPlace: WorkPlace?
        /// The branch to start from, for each project. A project that is not in here
        /// starts from the branch that its folder has open.
        var startBranches: [UUID: String] = [:]
        var groupID: UUID?
        /// Nil for a session that does not come from another one.
        var handoff: Handoff?
    }

    /// True while showing made-up data for screenshots, which has no files on disk.
    var usesSampleData = false
    var foundSampleProjects: [FoundProject] = []
    var sampleSkills: [Skill] = []

    let storage = Storage.standard()
    private let engine: StepEngine
    private let titleWriter = TitleWriter()
    private let suggestionWriter = SuggestionWriter()
    private var runningWork: [UUID: Task<Void, Never>] = [:]
    /// Work that stopped because the user was not signed in, for each session.
    /// It is not saved, so it is gone after the app closes.
    private var workWaitingForSignIn: [UUID: WaitingWork] = [:]
    /// The session that sent the user to Settings to add a key.
    private var sessionWaitingForKey: UUID?
    /// Sessions that are getting a better title, next to their normal work.
    private var titleWork: [UUID: Task<Void, Never>] = [:]
    /// Sessions that are getting suggestions, after an answer.
    private var suggestionWork: [UUID: Task<Void, Never>] = [:]
    /// The open file that each session's agent got last, so that the same text is not sent twice.
    private var sentFiles: [UUID: OpenFile] = [:]
    private var installWork: Task<Void, Never>?
    private var hasStarted = false
    private var fileReading: Task<Void, Never>?
    /// Long conversations are cut to this size when another agent takes over.
    private let maxTranscriptCharacters = 12_000

    init() {
        engine = StepEngine(storage: storage)
    }

    // MARK: Opening and closing

    func start() {
        if hasStarted {
            return
        }
        hasStarted = true

        do {
            library = try storage.load()
        } catch {
            errorMessage = "Crosscode could not read its saved sessions: \(error.localizedDescription)"
        }
        for index in library.sessions.indices {
            closeInterruptedWork(&library.sessions[index])
            leaveEarlierMode(&library.sessions[index])
            // Earlier versions kept every switch between agents.
            library.sessions[index].items.removeRepeatedSwitches()
        }
        newSession.projectID = library.projects.first?.id
        newSession.environmentID = library.projects.first?.environments.first?.id
        // The message box suggests them, and chats from before can have one in them.
        reloadPlugins()
        refreshHarnesses()
        Task { await developerTools.look() }
    }

    /// Work that was running when the app closed is not running any more.
    private func closeInterruptedWork(_ session: inout ChatSession) {
        session.items.closeOpenWork()
        for planIndex in session.plans.indices {
            for stepIndex in session.plans[planIndex].steps.indices
            where session.plans[planIndex].steps[stepIndex].status == .writing {
                session.plans[planIndex].steps[stepIndex].status = .failed
            }
        }
    }

    /// Earlier versions had a menu for the mode of each session. Without it, a session in
    /// "Ask only" could never change a file. It now asks before each change instead.
    private func leaveEarlierMode(_ session: inout ChatSession) {
        // A plan that is not finished still needs its own mode.
        if AppSettings.mode != .edit || session.mode == .edit || session.activePlan != nil {
            return
        }
        let choice = session.permissionMode ?? .standard
        session.permissionMode = choice.adjusted(for: .claudeCode, in: session.mode)
        session.mode = .edit
    }

    func stopEverything() {
        for work in runningWork.values {
            work.cancel()
        }
        for work in titleWork.values {
            work.cancel()
        }
        for work in suggestionWork.values {
            work.cancel()
        }
        skillBrowser.stopWriting()
        installWork?.cancel()
        plugins.close()
        plugins.closeAllInChats()
        agentSignIn.close()
        terminals.stopAll()
        code.help.stopAllServers()
    }

    func save() {
        if usesSampleData {
            return
        }
        do {
            try storage.save(library)
        } catch {
            errorMessage = "Crosscode could not save your sessions: \(error.localizedDescription)"
        }
    }

    // MARK: Looking things up

    func session(_ id: UUID) -> ChatSession? {
        return library.sessions.first { $0.id == id }
    }

    var selectedSession: ChatSession? {
        switch page {
        case .session(let id):
            return session(id)
        case .pluginDraft(let id):
            guard let draft = pluginDraft(id) else {
                return nil
            }
            return session(draft.sessionID)
        default:
            return nil
        }
    }

    func project(_ id: UUID?) -> Project? {
        if let project = library.projects.first(where: { $0.id == id }) {
            return project
        }
        // A plugin that the user is making has a project of its own, which is not in any list.
        return library.pluginDrafts?.first { $0.project.id == id }?.project
    }

    func environment(for session: ChatSession) -> WorkEnvironment? {
        return project(session.projectID)?.environments.first { $0.id == session.environmentID }
    }

    func isWorking(_ sessionID: UUID) -> Bool {
        return activity[sessionID] != nil
    }

    func reloadFiles() {
        if usesSampleData {
            return
        }
        guard let session = selectedSession, let workspace = session.workspace else {
            files = []
            return
        }
        if isWorking(session.id) {
            // Reading changes while an agent is writing could get in its way.
            return
        }
        if workspace.isProjectFolder && !session.hasChanges {
            // The user's own edits in the folder are not changes to review.
            files = []
            return
        }
        // Git refuses to read the same folder twice at once, so wait for the reading before this one.
        let earlierReading = fileReading
        fileReading = Task {
            await earlierReading?.value
            if isWorking(session.id) {
                return
            }
            do {
                let newFiles = try await Worktree(workspace: workspace, storage: storage).uncommittedDiff()
                // The user may have opened another session in the meantime.
                if selectedSession?.id == session.id {
                    files = newFiles
                }
            } catch {
                files = []
                errorMessage = error.localizedDescription
            }
        }
    }

    /// The project that a new session would be about. The code view can show another one than the chat view.
    var newSessionProject: Project? {
        return view == .code ? project(code.place?.projectID) : project(newSession.projectID)
    }

    /// Reads which branches there are. The user can also change them outside Crosscode.
    func reloadBranches(of chosenProject: Project? = nil) async {
        guard let project = chosenProject ?? newSessionProject, project.usesGit, !usesSampleData else {
            return
        }
        // A folder that was moved or deleted has no branches to choose from.
        let newBranches = (try? await Git(folder: project.folder).branches()) ?? []
        if Task.isCancelled {
            return
        }
        branches[project.id] = newBranches
        forgetUnusableStartBranch(of: project.id)
    }

    /// Another branch than the one that is open now, or nil when the user did not choose one.
    func startBranch(of projectID: UUID) -> String? {
        return newSession.startBranches[projectID]
    }

    func setStartBranch(_ branch: Branch, of projectID: UUID) {
        newSession.startBranches[projectID] = branch.isCurrent ? nil : branch.name
    }

    func setNewSessionWorkPlace(_ place: WorkPlace, projectID: UUID?) {
        newSession.workPlace = place
        if let projectID {
            forgetUnusableStartBranch(of: projectID)
        }
    }

    /// The project folder can't open a branch that another worktree has open.
    func canStart(from branch: Branch) -> Bool {
        return newSessionWorkPlace == .separateCopy || !branch.isOpenElsewhere
    }

    /// The chosen branch may be deleted or opened since the user chose it.
    private func forgetUnusableStartBranch(of projectID: UUID) {
        guard let name = newSession.startBranches[projectID] else {
            return
        }
        let branch = branches[projectID]?.first { $0.name == name }
        if let branch, !branch.isCurrent, canStart(from: branch) {
            return
        }
        newSession.startBranches[projectID] = nil
    }

    // MARK: Projects, environments and groups

    func addProject(_ project: Project) {
        if let index = library.projects.firstIndex(where: { $0.folder == project.folder }) {
            // The user may have added it again to start or stop using git.
            library.projects[index].usesGit = project.usesGit
            newSession.projectID = library.projects[index].id
            newSession.environmentID = library.projects[index].environments.first?.id
            save()
            return
        }
        library.projects.append(project)
        newSession.projectID = project.id
        newSession.environmentID = project.environments.first?.id
        save()
    }

    /// Looks for projects of other agents that are not in Crosscode yet.
    func findProjectsToImport() async -> [FoundProject] {
        if usesSampleData {
            return foundSampleProjects
        }
        let knownFolders = Set(library.projects.map { $0.folder })
        // Reads many files, so it must not hold up the window.
        let finder = Task.detached { return await ProjectFinder().find() }
        return await finder.value.filter { !knownFolders.contains($0.project.folder) }
    }

    func importProjects(_ projects: [FoundProject], includesVariables: Bool) {
        for found in projects {
            var project = found.project
            if !includesVariables {
                for index in project.environments.indices {
                    project.environments[index].variables = []
                }
            }
            library.projects.append(project)
        }
        if newSession.projectID == nil {
            newSession.projectID = library.projects.first?.id
            newSession.environmentID = library.projects.first?.environments.first?.id
        }
        save()
        page = .projects
    }

    func openEnvironment(_ environment: WorkEnvironment?, in projectID: UUID) {
        pageBeforeEnvironment = page
        page = .environment(projectID: projectID, environment: environment)
    }

    /// Goes back to the page where the environment was opened.
    func closeEnvironment() {
        page = pageBeforeEnvironment
    }

    var isShowingSettings: Bool {
        if case .settings = page {
            return true
        }
        return false
    }

    /// Does nothing when Settings is open already, so the user stays on the same settings page.
    func openSettings() {
        if !isShowingSettings {
            pageBeforeSettings = page
            page = .settings(.appearance)
        }
    }

    /// Goes back to the page where Settings was opened.
    func closeSettings() {
        page = pageBeforeSettings
    }

    /// Adds an environment, or replaces the one with the same id.
    func saveEnvironment(_ environment: WorkEnvironment, in projectID: UUID) {
        guard let projectIndex = library.projects.firstIndex(where: { $0.id == projectID }) else {
            return
        }
        let environments = library.projects[projectIndex].environments
        if let index = environments.firstIndex(where: { $0.id == environment.id }) {
            library.projects[projectIndex].environments[index] = environment
        } else {
            library.projects[projectIndex].environments.append(environment)
        }
        save()
    }

    func removeEnvironment(_ environmentID: UUID, from projectID: UUID) {
        guard let projectIndex = library.projects.firstIndex(where: { $0.id == projectID }) else {
            return
        }
        library.projects[projectIndex].environments.removeAll { $0.id == environmentID }
        save()
    }

    func addGroup(named name: String, containing sessionID: UUID?) {
        let group = SessionGroup(name: name)
        library.groups.append(group)
        if let sessionID {
            move(sessionID, toGroup: group.id)
        }
        save()
    }

    func renameGroup(_ groupID: UUID, to name: String) {
        guard let index = library.groups.firstIndex(where: { $0.id == groupID }) else {
            return
        }
        library.groups[index].name = name
        save()
    }

    /// Removes the group. Its sessions stay, without a group.
    func removeGroup(_ groupID: UUID) {
        library.groups.removeAll { $0.id == groupID }
        for index in library.sessions.indices where library.sessions[index].groupID == groupID {
            library.sessions[index].groupID = nil
        }
        save()
    }

    func move(_ sessionID: UUID, toGroup groupID: UUID?) {
        update(sessionID) { $0.groupID = groupID }
        save()
    }

    // MARK: Harnesses

    func refreshHarnesses() {
        for kind in HarnessKind.allCases {
            Task { await refreshHarness(kind) }
        }
    }

    private func refreshHarness(_ kind: HarnessKind) async {
        var info = await HarnessChecker.check(kind)
        guard let index = harnesses.firstIndex(where: { $0.kind == kind }) else {
            return
        }
        if info.limits.isEmpty {
            // Claude Code only reports this while it works, so keep the last known value.
            info.limits = harnesses[index].limits
        }
        harnesses[index] = info
    }

    func harness(_ kind: HarnessKind) -> HarnessInfo? {
        return harnesses.first { $0.kind == kind }
    }

    /// Empty when the effort of this agent's model can't be changed.
    func effortLevels(of agent: AgentChoice) -> [EffortLevel] {
        return harness(agent.harness)?.model(withID: agent.modelID)?.effortLevels ?? []
    }

    /// The agent for a new session: the user's choice, or the first one that is ready.
    var newSessionAgent: AgentChoice? {
        return newSession.agent ?? defaultAgent
    }

    var isAgentReady: Bool {
        guard let agent = newSessionAgent else {
            return false
        }
        return harness(agent.harness)?.isReady == true
    }

    /// Comes from the Settings page.
    var newSessionMode: SessionMode { return AppSettings.mode }

    var newSessionPermissionMode: PermissionMode {
        if let mode = newSession.permissionMode {
            return mode
        }
        if attachedCode == nil {
            return AppSettings.permissionMode
        }
        // Most questions about selected code need no change, so ask before making one.
        return AppSettings.permissionMode.adjusted(for: .claudeCode, in: .ask)
    }

    var newSessionWorkPlace: WorkPlace {
        return newSession.workPlace ?? AppSettings.workPlace
    }

    /// The agent from the Settings page, unless it was removed from this Mac.
    var defaultAgent: AgentChoice? {
        if let agent = AppSettings.agent, harness(agent.harness)?.isReady == true {
            return agent
        }
        guard let harness = harnesses.first(where: { $0.isReady }) else {
            return nil
        }
        return AgentChoice(harness: harness.kind, modelID: harness.defaultModel?.id)
    }

    func setDefaultAgent(_ agent: AgentChoice) {
        AppSettings.setAgent(agent)
        newSession.agent = nil
    }

    /// Another installed agent that can check this one's work.
    func reviewer(for session: ChatSession) -> HarnessInfo? {
        return harnesses.first { $0.isReady && $0.kind != session.agent.harness }
    }

    private func recordUsage(_ limits: [UsageLimit], for kind: HarnessKind) {
        guard !limits.isEmpty, let index = harnesses.firstIndex(where: { $0.kind == kind }) else {
            return
        }
        harnesses[index].limits = limits
    }

    // MARK: Signing in

    private struct WaitingWork {
        var harness: HarnessKind
        /// The entry in the chat that asks the user to sign in.
        var chatItemID: UUID
        var firstActivity: String
        var work: () async throws -> Void
    }

    /// Signs in to an agent. The session's environment can have its own account.
    /// Afterwards, the message that this session could not answer is sent again.
    func signIn(to harness: HarnessKind, for session: ChatSession? = nil) {
        if harness.usesAPIKey {
            sessionWaitingForKey = session?.id
            openSettings()
            page = .settings(.agents)
            return
        }
        var variables: [String: String] = [:]
        if let session, let environment = environment(for: session) {
            variables = environment.variableValues
        }
        agentSignIn.start(harness, variables: variables) {
            // Another account can have other models.
            Task { await self.refreshHarness(harness) }
            if let session, self.continueAfterSignIn(to: harness, sessionID: session.id) {
                // The chat shows that the agent is working, so the dialog has nothing to add.
                self.agentSignIn.close()
            }
        }
    }

    /// Does the work again that stopped because the user was not signed in.
    /// Returns false when there is no such work, or when it can't start now.
    private func continueAfterSignIn(to harness: HarnessKind, sessionID: UUID) -> Bool {
        guard let waiting = workWaitingForSignIn[sessionID], waiting.harness == harness,
              !isWorking(sessionID) else {
            return false
        }
        if isFolderTaken(for: sessionID) {
            return false
        }
        update(sessionID) { session in
            session.items.removeAll { $0.id == waiting.chatItemID }
        }
        run(sessionID, waiting.firstActivity, recordsFiles: true, work: waiting.work)
        return true
    }

    /// Fails when OpenRouter does not accept the key, and then does not save it.
    func saveOpenRouterKey(_ key: String) async throws {
        try await OpenRouterModels().checkKey(key)
        try OpenRouterKey.shared.save(key)
        await refreshHarness(.openRouter)
        if let sessionID = sessionWaitingForKey, continueAfterSignIn(to: .openRouter, sessionID: sessionID) {
            openSession(sessionID)
        }
        sessionWaitingForKey = nil
    }

    func removeOpenRouterKey() throws {
        try OpenRouterKey.shared.remove()
        Task { await refreshHarness(.openRouter) }
    }

    // MARK: Installing programs

    struct Installation: Identifiable {
        enum Phase: Equatable {
            case asking
            /// The install command cannot work without this program.
            case needsProgram(NeededProgram)
            case running(String)
            case finished
            case failed(String)
        }

        var recipe: InstallRecipe
        var phase: Phase = .asking
        /// The language server that the user may want after this. Nil when there is none, or when it is here already.
        var nextServer: LanguageServerKind?
        var id: String { return recipe.target.name }
    }

    func offerInstallation(of kind: HarnessKind) {
        installation = Installation(recipe: InstallRecipe.official(for: kind))
    }

    func offerInstallation(of server: LanguageServerKind) {
        installation = Installation(recipe: code.help.installRecipe(for: server))
        askForNeededProgram(server.installation.neededProgram)
        installation?.nextServer = server
    }

    /// `nextServer` is the language server that the user wanted to install, when it needs this tool first.
    func offerInstallation(of tool: DeveloperTool, before nextServer: LanguageServerKind? = nil) {
        installation = Installation(recipe: InstallRecipe.official(for: tool))
        installation?.nextServer = nextServer
        askForNeededProgram(tool.installation.neededProgram)
    }

    /// Finds out which languages the project of a new session uses.
    func readProjectLanguages() {
        if !usesSampleData {
            developerTools.readProject(at: project(newSession.projectID)?.folder)
        }
    }

    private func askForNeededProgram(_ neededProgram: NeededProgram?) {
        if let neededProgram, neededProgram.isMissing {
            installation?.phase = .needsProgram(neededProgram)
        }
    }

    /// Runs the install command. The user has seen it and pressed Install.
    func confirmInstallation() {
        guard let recipe = installation?.recipe else {
            return
        }
        installation?.phase = .running("Downloading...")
        installWork = Task {
            do {
                try await ProgramInstaller.install(recipe) { line in
                    Task { @MainActor in self.showInstallProgress(line) }
                }
                try await useInstalledProgram(recipe)
                installation?.phase = .finished
            } catch is CancellationError {
                installation = nil
            } catch {
                installation?.phase = .failed(error.localizedDescription)
            }
            installWork = nil
        }
    }

    /// Fails when the program is still missing after its installer ended.
    private func useInstalledProgram(_ recipe: InstallRecipe) async throws {
        let isMissing: Bool
        let programName: String
        switch recipe.target {
        case .harness(let kind):
            await refreshHarness(kind)
            // OpenRouter works through the same program as Claude Code.
            if kind == .claudeCode {
                await refreshHarness(.openRouter)
            }
            isMissing = harness(kind)?.status == .notInstalled
            programName = kind.commandName
        case .languageServer(let server):
            if server.installation.finishesInAnotherWindow {
                developerTools.looksWhenAppOpens = true
                return
            }
            isMissing = await server.findOnThisMac(rootFolder: recipe.folder) == nil
            programName = server.commands[0].program
        case .tool(let tool):
            if tool.installation.finishesInAnotherWindow {
                developerTools.looksWhenAppOpens = true
                return
            }
            await developerTools.look()
            isMissing = developerTools.isMissing(tool)
            programName = tool.programs[0]
        }
        if isMissing {
            throw CrosscodeError("The installer finished, but Crosscode can't find \"\(programName)\".")
        }
        if case .languageServer = recipe.target {
            code.help.serverWasInstalled()
            installation?.nextServer = nil
        }
        if case .tool(let tool) = recipe.target, installation?.nextServer == nil, let server = tool.languageServer {
            let isServerHere = await server.findOnThisMac(rootFolder: NSHomeDirectory()) != nil
            // The user may have closed the dialog, and opened it for something else.
            try Task.checkCancellation()
            installation?.nextServer = isServerHere ? nil : server
        }
    }

    private func showInstallProgress(_ line: String) {
        // Late lines must not replace the final result.
        if case .running = installation?.phase {
            installation?.phase = .running(line)
        }
    }

    func closeInstallation() {
        installWork?.cancel()
        installation = nil
    }

    // MARK: Commands in the message box

    func runCommand(_ command: SlashCommand) {
        switch command {
        case .skills: openSkills()
        case .plugins: openPlugins()
        }
    }

    func openSkills() {
        // On the Skills page, no session is selected any more.
        let folder = folderForSkills(in: selectedSession)
        let currentProject = selectedSession == nil ? newSessionProject : project(selectedSession?.projectID)
        let environmentID = selectedSession == nil ? newSession.environmentID : selectedSession?.environmentID
        let workEnvironment = currentProject?.environments.first { $0.id == environmentID }
        pageBeforeSkills = page
        page = .skills
        // The user can change skills on that page, so the ones that were found before may be wrong.
        skillsFolder = nil
        if usesSampleData {
            skillBrowser.showSamples(sampleSkills, of: installedAgents)
            return
        }
        let surroundings = SkillBrowser.Surroundings(
            folder: folder, hasProject: currentProject != nil, variables: workEnvironment?.variableValues ?? [:])
        Task { await skillBrowser.load(installedAgents, in: surroundings) }
    }

    /// Goes back to the page where the skills were opened.
    func closeSkills() {
        page = pageBeforeSkills
    }

    /// The agent that writes skills: the user's choice on that page, or the one from the Settings page.
    var skillWritingAgent: AgentChoice? { return skillBrowser.writingAgent ?? defaultAgent }

    func writeSkill(canChangeName: Bool) {
        guard let agent = skillWritingAgent else {
            return
        }
        skillBrowser.startWriting(with: agent, canChangeName: canChangeName) { limits in
            self.recordUsage(limits, for: agent.harness)
        }
    }

    /// Goes back to the message box, and starts a message there that uses the skill.
    func startMessage(with skill: Skill) {
        closeSkills()
        // The user may have started typing before.
        if let session = selectedSession {
            drafts[session.id] = skill.typedText + " " + (drafts[session.id] ?? "")
        } else {
            page = .newSession
            newSession.message = skill.typedText + " " + newSession.message
        }
    }

    /// Saves the file that is on screen.
    func saveOpenFile() {
        if page == .skills {
            skillBrowser.save()
        } else {
            code.save()
        }
    }

    /// The agents that have skills of their own. OpenRouter uses those of Claude Code.
    var installedAgents: [HarnessKind] {
        let agentsWithSkills = harnesses.filter { $0.kind.programOwner == $0.kind }
        return agentsWithSkills.filter { $0.status != .notInstalled }.map { $0.kind }
    }

    /// The skills that this agent can use, also those of other agents. Empty until they are found.
    func usableSkills(for harness: HarnessKind) -> [Skill] {
        return SkillUse.skills(for: harness.programOwner, from: skills)
    }

    /// Asks all agents again, because the user can add skills outside Crosscode.
    func reloadSkills() async {
        await loadSkills(folder: folderForSkills(in: selectedSession))
    }

    private func loadSkills(folder: String) async {
        if usesSampleData {
            skills = sampleSkills
            return
        }
        let kinds = installedAgents
        let foundSkills = await withTaskGroup(of: [Skill].self) { group in
            for kind in kinds {
                group.addTask {
                    // One agent with a problem must not hide the skills of the others.
                    // The "/skills" command shows the problem.
                    return (try? await SkillFinder.find(for: kind, folder: folder)) ?? []
                }
            }
            var allSkills: [Skill] = []
            for await someSkills in group {
                allSkills += someSkills
            }
            return allSkills
        }
        if Task.isCancelled {
            return
        }
        // The answers come in any order. The same skill must win every time.
        var sortedSkills: [Skill] = []
        for kind in kinds {
            sortedSkills += foundSkills.filter { $0.harness == kind }
        }
        skills = sortedSkills
        skillsFolder = folder
    }

    /// Where the agent works or would work. The project there can have skills of its own.
    private func folderForSkills(in session: ChatSession?) -> String {
        if let folder = session?.workspace?.folder, FileManager.default.fileExists(atPath: folder) {
            return folder
        }
        let currentProject = session == nil ? newSessionProject : project(session?.projectID)
        // Without a project, there are still the user's own skills.
        return currentProject?.folder ?? NSTemporaryDirectory()
    }

    /// Makes a message such as "/grill-me about this" work with every agent.
    private func addSkill(to message: String, sessionID: UUID) async throws -> String {
        guard SkillUse.mayUseSkill(message), let session = session(sessionID) else {
            return message
        }
        let folder = folderForSkills(in: session)
        if skillsFolder != folder {
            await loadSkills(folder: folder)
        }
        return try SkillUse.prepare(message, for: session.agent.harness.programOwner, from: skills)
    }

    // MARK: Code

    func showView(_ newView: MainView) {
        if newView == .chat, let session = selectedSession, session.isCodeThread {
            // Threads from the editor stay there. The project stays the same, for when the user goes back.
            openNewSession(projectID: session.projectID)
        }
        view = newView
        // From a page such as Settings, this goes back to the conversations.
        if selectedSession == nil {
            page = .newSession
        }
    }

    /// Shows the changes next to a chat, or in the place of the code for a thread from the editor.
    func showChanges() {
        if case .pluginDraft = page {
            // The files of a new plugin already have a place next to the chat.
            plugins.builderPart = .files
            return
        }
        if let session = selectedSession, session.isCodeThread {
            code.save()
            isShowingChangesOverCode = true
        } else {
            view = .chat
            plugins.closePanel()
            isShowingChanges = true
        }
    }

    func hideChanges() {
        switch view {
        case .chat: isShowingChanges = false
        case .code: isShowingChangesOverCode = false
        }
    }

    func showOrHideChanges() {
        if areChangesOnScreen {
            hideChanges()
        } else {
            showChanges()
        }
    }

    /// The code view shows the project's own folder, also when a session works in a copy.
    /// All threads are then about the same files.
    var codePlace: CodeBrowser.Place? {
        guard let project = project(selectedSession?.projectID ?? newSession.projectID) else {
            return nil
        }
        let folder = CodeFolder(folder: project.folder, usesGit: project.usesGit)
        return CodeBrowser.Place(projectID: project.id, folder: folder)
    }

    /// The lines that the next new thread will be about.
    var attachedCode: CodeSelection? {
        return view == .code && code.isAskingAboutSelection ? code.selection : nil
    }

    /// The file that the next message is about when no text is selected.
    var openFile: OpenFile? {
        guard view == .code, !areChangesOnScreen, let file = code.file else {
            return nil
        }
        return OpenFile(path: file.path, text: file.text)
    }

    /// True when the code view is on screen with a file in it.
    var isShowingFile: Bool {
        if view != .code || areChangesOnScreen || code.openPath == nil {
            return false
        }
        switch page {
        case .newSession, .session: return true
        default: return false
        }
    }

    func searchCode() {
        showView(.code)
        code.show(codePlace)
        code.isSearchRequested = true
    }

    func showCode(of projectID: UUID) {
        openNewSession(projectID: projectID)
        showView(.code)
    }

    func openFile(_ path: String, lines: ClosedRange<Int>? = nil) {
        showView(.code)
        isShowingChangesOverCode = false
        code.show(codePlace)
        code.open(path, lines: lines)
    }

    /// Lists the files that the session's agent works with, so that their names become links.
    func loadFileNames(for sessionID: UUID) async {
        guard let session = session(sessionID), let project = project(session.projectID), !usesSampleData else {
            return
        }
        var folder = project.folder
        if let workFolder = session.workspace?.folder, FileManager.default.fileExists(atPath: workFolder) {
            folder = workFolder
        }
        let codeFolder = CodeFolder(folder: folder, usesGit: project.usesGit)
        // Sorting many files takes a moment, so it must not hold up the window.
        let loading = Task.detached {
            // Without the list, full paths still become links.
            let files = (try? await codeFolder.files()) ?? []
            return FileNames(folder: codeFolder.folder, files: files)
        }
        let names = await loading.value
        if !Task.isCancelled {
            fileNames[sessionID] = names
        }
    }

    /// Opens a file that the user clicked in a message.
    func openFile(_ link: FileLink, mentionedIn sessionID: UUID) {
        guard let path = link.paths.first, let session = session(sessionID),
              let project = project(session.projectID) else {
            return
        }
        if link.paths.count > 1 {
            // The search lists all files with this name, so that the user can choose.
            searchCode()
            code.searchText = FileTree.name(of: path)
            return
        }
        let isOutside = path.hasPrefix("/")
        let isInProject = FileManager.default.fileExists(atPath: project.folder + "/" + path)
        if !isOutside && !isInProject, let workFolder = session.workspace?.folder {
            // The agent made this file in its own copy of the project.
            openFile(workFolder + "/" + path, lines: link.lines)
        } else {
            openFile(path, lines: link.lines)
        }
    }

    /// An agent that works in the project folder changes the same files that the code view shows.
    /// The user can't edit them until it is done, so that nobody's changes get lost.
    var isAgentUsingCodeFolder: Bool {
        return library.sessions.contains { session in
            let isInThisProject = session.projectID == code.place?.projectID
            return isInThisProject && isWorking(session.id) && isInProjectFolder(session)
        }
    }

    func reloadCode() {
        if view == .code {
            Task { await code.reload() }
        }
    }

    // MARK: Sessions

    func openNewSession(projectID: UUID? = nil, groupID: UUID? = nil) {
        discardHandoff()
        if let projectID {
            chooseProject(projectID)
        }
        newSession.groupID = groupID
        page = .newSession
    }

    func chooseProject(_ projectID: UUID) {
        if newSession.projectID != projectID {
            newSession.projectID = projectID
            newSession.environmentID = project(projectID)?.environments.first?.id
        }
    }

    /// Opens the start of a new session about the selected text. It will stand below this session.
    /// Nothing is made yet, so the user can still go back without leaving an empty session behind.
    func handOffSelectedText(in sessionID: UUID) {
        guard let session = session(sessionID), let selection = selectedText[sessionID] else {
            return
        }
        clearSelectedText(in: sessionID)
        openNewSession(projectID: session.projectID, groupID: session.groupID)
        newSession.environmentID = session.environmentID
        newSession.agent = session.agent
        newSession.permissionMode = session.permissionMode
        chooseWorkPlaceForHandoff(from: session)

        // There is only one level, so a sub-session of a sub-session stands next to it.
        var mainSessionID = session.id
        if let parentID = session.parentID, self.session(parentID) != nil {
            mainSessionID = parentID
        }
        let quote = QuotedText(selection.quote.text, sourceTitle: session.title)
        newSession.handoff = Handoff(parentID: mainSessionID, quote: quote)
    }

    /// The new session works in the same kind of place, unless it could not start there.
    private func chooseWorkPlaceForHandoff(from session: ChatSession) {
        if isInProjectFolder(session) {
            // The main session may still be working, or have changes that wait for a review.
            let isTaken = reasonFolderIsTaken(projectID: session.projectID) != nil
            newSession.workPlace = isTaken ? .separateCopy : .projectFolder
            newSession.startBranches[session.projectID] = nil
        } else {
            newSession.workPlace = .separateCopy
            // The new copy then has everything that the main session committed.
            newSession.startBranches[session.projectID] = session.workspace?.branchName
        }
    }

    /// Goes back to a normal new session, with the usual choices.
    func discardHandoff() {
        if newSession.handoff == nil {
            return
        }
        newSession.handoff = nil
        newSession.agent = nil
        newSession.permissionMode = nil
        newSession.workPlace = nil
        if let projectID = newSession.projectID {
            newSession.startBranches[projectID] = nil
        }
    }

    /// The view that a session was started in.
    func homeView(of session: ChatSession) -> MainView {
        return session.isCodeThread ? .code : .chat
    }

    /// Opens a session in the view that it was started in.
    func openSession(_ sessionID: UUID) {
        // Also when this session is open already, behind a question about selected lines.
        code.select(nil)
        page = .session(sessionID)
        if let session = session(sessionID) {
            view = homeView(of: session)
        }
    }

    func startNewSession() {
        let message = newSession.message.trimmingCharacters(in: .whitespacesAndNewlines)
        if attachedCode != nil || openFile != nil, let codeProjectID = code.place?.projectID {
            // The code can be from another project than the last new session.
            chooseProject(codeProjectID)
        }
        guard !message.isEmpty, let session = makeNewSession(title: makeFirstTitle(from: message)) else {
            return
        }
        let selection = attachedCode
        let quote = newSession.handoff?.quote
        let hasSelection = selection != nil || quote != nil
        let fileToSend = hasSelection ? nil : openFile
        let images = newSession.images
        clearNewSession()
        open(session, message: message, images: images, selection: selection, quote: quote, openFile: fileToSend)
    }

    /// Starts a session with a plugin in it. The agent gets nothing until the user sends a message.
    func startNewSession(with mention: PluginMention) {
        if attachedCode != nil || openFile != nil, let codeProjectID = code.place?.projectID {
            chooseProject(codeProjectID)
        }
        guard let session = makeNewSession(title: mention.manifest.name) else {
            // Without a project there is no session yet. On its own page, the plugin can ask for one.
            openPlugin(mention.manifest.id)
            return
        }
        // What the user added to their message is for the first one to the agent.
        draftImages[session.id] = newSession.images
        attachedText[session.id] = newSession.handoff?.quote
        rewoundCode[session.id] = attachedCode
        clearNewSession()
        library.sessions.insert(session, at: 0)
        isShowingChanges = false
        page = .session(session.id)
        openInChat(mention, sessionID: session.id)
    }

    /// Makes a session with the choices from the page of a new session.
    /// Nil when there is no project or agent to work with.
    private func makeNewSession(title: String) -> ChatSession? {
        guard let projectID = newSession.projectID, let agent = newSessionAgent else {
            return nil
        }
        var session = ChatSession(
            title: title, projectID: projectID,
            environmentID: newSession.environmentID, agent: agent, mode: newSessionMode)
        session.permissionMode = newSessionPermissionMode
        session.workPlace = newSessionWorkPlace
        session.startBranch = startBranch(of: projectID)
        session.groupID = newSession.groupID
        session.parentID = newSession.handoff?.parentID
        session.startedInCodeView = view == .code
        return session
    }

    /// The next new session starts with the usual choices again.
    private func clearNewSession() {
        code.select(nil)
        newSession.message = ""
        newSession.images = []
        newSession.handoff = nil
        newSession.agent = nil
        newSession.permissionMode = nil
        newSession.workPlace = nil
        if let projectID = newSession.projectID {
            newSession.startBranches[projectID] = nil
        }
    }

    /// Shows the session on its own page, unless `otherPage` has a place for it.
    func open(
        _ session: ChatSession, message: String, images: [DraftImage], on otherPage: Page? = nil, selection: CodeSelection? = nil,
        quote: QuotedText? = nil, openFile: OpenFile? = nil
    ) {
        library.sessions.insert(session, at: 0)
        isShowingChanges = false
        page = otherPage ?? .session(session.id)
        send(message, images: images, to: session.id, about: selection, quote: quote, openFile: openFile)
        improveTitle(of: session, message: message, selection: selection, quote: quote, openFile: openFile)
    }

    /// The first line of the message. The session has this title until a model has written a better one.
    func makeFirstTitle(from message: String) -> String {
        let maxCharacters = 46
        let firstLine = message.components(separatedBy: "\n")[0]
        return TitleWriter.cutAtWord(firstLine, maxCharacters: maxCharacters)
    }

    /// Has a small model name the session, while the agent already works on the message.
    private func improveTitle(
        of session: ChatSession, message: String, selection: CodeSelection?, quote: QuotedText?, openFile: OpenFile?
    ) {
        // Only the provider that the user chose for this session gets to see the message.
        let harnessKind = session.agent.harness
        guard let smallModel = harness(harnessKind)?.smallModel(for: session.agent) else {
            return
        }
        var context = ""
        if let selection {
            context = selection.explanationForAgent
        } else if let quote {
            context = quote.explanationForAgent
        } else if let openFile {
            context = "The user has \(openFile.path) open."
        }
        let choice = AgentChoice(harness: harnessKind, modelID: smallModel.id)
        let variables = environment(for: session)?.variableValues ?? [:]

        titleWork[session.id] = Task {
            do {
                let (title, limits) = try await titleWriter.writeTitle(
                    for: message, context: context, agent: choice, variables: variables)
                recordUsage(limits, for: harnessKind)
                // The user may have renamed the session in the meantime, and that name counts.
                if self.session(session.id)?.title == session.title {
                    renameSession(session.id, to: title)
                }
            } catch {
                // The session keeps its first title, which is good enough to work with.
                // Any real trouble with the agent also shows up in the chat itself.
            }
            titleWork[session.id] = nil
        }
    }

    func renameSession(_ sessionID: UUID, to title: String) {
        update(sessionID) { $0.title = title }
        save()
    }

    /// Takes a session off the list. Its branch and files stay on disk.
    func removeFromList(_ sessionID: UUID) {
        runningWork[sessionID]?.cancel()
        titleWork[sessionID]?.cancel()
        workWaitingForSignIn[sessionID] = nil
        clearSuggestions(for: sessionID)
        let isOnScreen = selectedSession?.id == sessionID
        let removedSession = session(sessionID)
        library.sessions.removeAll { $0.id == sessionID }
        if let removedSession {
            storage.removeImages(in: removedSession.items)
            plugins.closeInChat(removedSession.items)
            stopUnusedTerminal(of: removedSession)
        }
        save()
        if isOnScreen {
            page = .newSession
        }
    }

    func setPermissionMode(_ mode: PermissionMode, for sessionID: UUID) {
        update(sessionID) { $0.permissionMode = mode }
        save()
    }

    func setAgent(_ agent: AgentChoice, for sessionID: UUID) {
        if session(sessionID)?.agent.harness != agent.harness {
            // The waiting message was for the earlier agent.
            workWaitingForSignIn[sessionID] = nil
        }
        update(sessionID) { session in
            if session.agent.harness != agent.harness {
                // One agent can't open another agent's conversation, so it gets a copy.
                session.agentSessionID = nil
                session.contextUsage = nil
                session.items.addSwitch(to: agent.harness)
            }
            session.agent = agent
        }
        save()
    }

    // MARK: Talking to the agent

    /// Only one message can have selected text. Selecting nothing, such as with a click, clears it.
    func selectText(_ text: String, ranges: [NSRange], itemID: UUID, in sessionID: UUID) {
        let trimmedText = text.trimmingCharacters(in: .whitespacesAndNewlines)
        var newSelection: SelectedText?
        if !trimmedText.isEmpty {
            newSelection = SelectedText(itemID: itemID, ranges: ranges, quote: QuotedText(trimmedText))
        }
        if selectedText[sessionID] != newSelection {
            selectedText[sessionID] = newSelection
        }
    }

    func clearSelectedText(in sessionID: UUID) {
        selectedText[sessionID] = nil
    }

    /// Makes the next message in this chat about the selected text. It replaces text that was added before.
    func attachSelectedText(in sessionID: UUID) {
        guard let selection = selectedText[sessionID] else {
            return
        }
        attachedText[sessionID] = selection.quote
        clearSelectedText(in: sessionID)
    }

    func detachText(in sessionID: UUID) {
        attachedText[sessionID] = nil
    }

    func send(
        _ message: String, images: [DraftImage] = [], to sessionID: UUID, about selection: CodeSelection? = nil,
        quote: QuotedText? = nil, openFile: OpenFile? = nil
    ) {
        if isWorking(sessionID) {
            return
        }
        let savedImages: [AttachedImage]
        do {
            savedImages = try storage.saveImages(images)
        } catch {
            errorMessage = "Crosscode could not save your pictures: \(error.localizedDescription)"
            // Puts the message back in the box, so that the user can try again.
            drafts[sessionID] = message
            draftImages[sessionID] = images
            return
        }
        clearSuggestions(for: sessionID)
        let plugin = chatPlugin(for: message)
        let imagePaths = savedImages.map { $0.path }
        // The agent has to see the same code as the user.
        code.save()
        // The copy for a new agent must not repeat the message being sent now.
        let earlierItems = session(sessionID)?.items ?? []
        if let selection {
            append(.code(selection), to: sessionID)
        }
        // Showing the same file above every reply would only fill up the chat.
        if let openFile, openFile.path != earlierItems.latestFilePath {
            append(.openFile(openFile.path), to: sessionID)
        }
        if let quote {
            append(.quote(quote), to: sessionID)
        }
        if !savedImages.isEmpty {
            append(.images(savedImages), to: sessionID)
        }
        let messageItem = ChatItem(.user(message))
        update(sessionID) { session in
            session.items.append(messageItem)
            session.updatedAt = Date()
        }
        if isFolderTaken(for: sessionID) {
            return
        }
        run(sessionID, "Getting ready", recordsFiles: true) {
            var messageForAgent = try await self.addSkill(to: message, sessionID: sessionID)
            if let plugin {
                messageForAgent = plugin.messageForAgent
            }
            if let quote {
                messageForAgent = quote.explanationForAgent + "\n\n" + messageForAgent
            }
            messageForAgent = await self.addCode(selection, to: messageForAgent, sessionID: sessionID)
            messageForAgent = await self.addOpenFile(openFile, to: messageForAgent, sessionID: sessionID)
            let workspace = try await self.prepareWorkspace(sessionID)
            try await self.recordFilesBeforeChange(sessionID, workspace: workspace)
            await self.recordFiles(beforeAnswerTo: messageItem.id, in: sessionID, workspace: workspace)
            // A plugin says before it is installed whether it changes files. One that doesn't has no use for steps.
            let canEditFiles = plugin?.canEditFiles ?? true
            if self.session(sessionID)?.mode == .steps && canEditFiles {
                try await self.answerInSteps(
                    messageForAgent, imagePaths: imagePaths, sessionID: sessionID, workspace: workspace)
            } else {
                try await self.answer(
                    messageForAgent, imagePaths: imagePaths, earlierItems: earlierItems,
                    canEditFiles: canEditFiles, sessionID: sessionID, workspace: workspace)
                if let openFile {
                    // Only now is it certain that the agent got it.
                    self.sentFiles[sessionID] = openFile
                }
                self.suggestNextActions(in: sessionID)
            }
        }
    }

    /// Has a small model suggest what to ask next. "Step by step" has its own buttons for that.
    private func suggestNextActions(in sessionID: UUID) {
        guard AppSettings.shouldSuggestActions, let session = session(sessionID) else {
            return
        }
        // Only the provider that the user chose for this session gets to see the conversation.
        let harnessKind = session.agent.harness
        guard let smallModel = harness(harnessKind)?.smallModel(for: session.agent) else {
            return
        }
        let choice = AgentChoice(harness: harnessKind, modelID: smallModel.id)
        let variables = environment(for: session)?.variableValues ?? [:]

        suggestionWork[sessionID] = Task {
            do {
                let (newSuggestions, limits) = try await suggestionWriter.writeSuggestions(
                    after: session.items, agent: choice, variables: variables)
                recordUsage(limits, for: harnessKind)
                // The user may have sent another message in the meantime.
                if !Task.isCancelled {
                    suggestions[sessionID] = newSuggestions
                }
            } catch {
                // The answer is complete without suggestions, so there is nothing to tell the user.
            }
        }
    }

    private func clearSuggestions(for sessionID: UUID) {
        suggestionWork[sessionID]?.cancel()
        suggestionWork[sessionID] = nil
        suggestions[sessionID] = nil
    }

    /// Puts a suggestion in the message box. The user can still change it before sending it.
    func useSuggestion(_ suggestion: String, in sessionID: UUID) {
        drafts[sessionID] = suggestion
    }

    private func addCode(_ selection: CodeSelection?, to message: String, sessionID: UUID) async -> String {
        guard var selection else {
            return message
        }
        if let session = session(sessionID), session.workspace == nil, mayHaveOtherFiles(session),
           let project = project(session.projectID) {
            // The agent is about to get its own copy, made from a commit, or another branch.
            let folder = CodeFolder(folder: project.folder, usesGit: project.usesGit)
            selection.hasUncommittedEdits = await folder.hasUncommittedEdits(
                selection.path, startBranch: session.startBranch)
        }
        return selection.explanationForAgent + "\n\n" + message
    }

    private func addOpenFile(_ openFile: OpenFile?, to message: String, sessionID: UUID) async -> String {
        guard let openFile, let session = session(sessionID), let project = project(session.projectID) else {
            return message
        }
        var hasUncommittedEdits = false
        if mayHaveOtherFiles(session) {
            let folder = CodeFolder(folder: project.folder, usesGit: project.usesGit)
            hasUncommittedEdits = await folder.hasUncommittedEdits(
                openFile.path, startBranch: session.startBranch)
        }
        // Without an agent session, the agent does not remember the earlier messages.
        let wasSentBefore = session.agentSessionID != nil && sentFiles[sessionID] == openFile
        let explanation = openFile.explanationForAgent(
            hasUncommittedEdits: hasUncommittedEdits, wasSentBefore: wasSentBefore)
        return explanation + "\n\n" + message
    }

    /// In the project folder, the agent sees the same files as the user,
    /// unless the folder is about to switch to another branch.
    private func mayHaveOtherFiles(_ session: ChatSession) -> Bool {
        let isAboutToSwitch = session.workspace == nil && session.startBranch != nil
        return !isInProjectFolder(session) || isAboutToSwitch
    }

    func stop(_ sessionID: UUID) {
        runningWork[sessionID]?.cancel()
    }

    /// Sessions that work in the project folder share it. Two of them can't change it
    /// at the same time, because nobody could tell whose changes are whose.
    /// Returns the reason why this session has to wait, or nil when it can start.
    private func reasonToWait(for sessionID: UUID) -> String? {
        guard let session = session(sessionID), isInProjectFolder(session) else {
            return nil
        }
        return reasonFolderIsTaken(projectID: session.projectID, ignoring: sessionID)
    }

    /// Nil when no session is using the project folder.
    private func reasonFolderIsTaken(projectID: UUID, ignoring ignoredID: UUID? = nil) -> String? {
        for other in library.sessions where other.id != ignoredID && other.projectID == projectID {
            if !isInProjectFolder(other) {
                continue
            }
            if isWorking(other.id) {
                return "\"\(other.title)\" is working in this folder. Wait until it is done, then try again."
            }
            if other.hasChanges {
                return "\"\(other.title)\" has changes in this folder. Keep or discard those first, then try again."
            }
        }
        return nil
    }

    /// Checked before any work starts, so that of two sessions the first one gets the folder.
    private func isFolderTaken(for sessionID: UUID) -> Bool {
        guard let reason = reasonToWait(for: sessionID) else {
            return false
        }
        append(.problem(reason), to: sessionID)
        save()
        return true
    }

    /// True when the session works in the project folder, or will once it starts.
    func isInProjectFolder(_ session: ChatSession) -> Bool {
        return session.worksInProjectFolder(of: project(session.projectID))
    }

    /// In the project folder, the user may have edited files since the last change.
    /// Recording them first keeps them out of the agent's changes, and safe from "Discard".
    private func recordFilesBeforeChange(_ sessionID: UUID, workspace: Workspace) async throws {
        if !workspace.isProjectFolder || session(sessionID)?.hasChanges == true {
            return
        }
        let worktree = try Worktree(workspace: workspace, storage: storage)
        _ = try await worktree.commitAll(message: "Before a change")
    }

    /// Gets the session's folder ready, the first time it is needed.
    private func prepareWorkspace(_ sessionID: UUID) async throws -> Workspace {
        guard let session = session(sessionID), let project = project(session.projectID) else {
            throw CrosscodeError("This session's project is no longer in Crosscode.")
        }
        if let workspace = session.workspace {
            return workspace
        }

        let workspace: Workspace
        if isInProjectFolder(session) {
            if let startBranch = session.startBranch {
                activity[sessionID] = "Switching to \(startBranch)"
                try await Git(folder: project.folder).switchBranch(to: startBranch)
                reloadCode()
            }
            activity[sessionID] = "Reading the project folder"
            workspace = try await Workspace.useFolder(of: project, storage: storage)
        } else {
            activity[sessionID] = "Making a copy of the project"
            workspace = try await Workspace.create(
                name: session.title, projectFolder: project.folder, storage: storage,
                branchPrefix: AppSettings.branchPrefixText, startBranch: session.startBranch)
        }
        update(sessionID) { $0.workspace = workspace }
        return workspace
    }

    /// `canEditFiles` is false when this one answer must not change files, whatever the session allows.
    private func answer(
        _ message: String, imagePaths: [String], earlierItems: [ChatItem], canEditFiles: Bool, sessionID: UUID,
        workspace: Workspace
    ) async throws {
        guard let session = session(sessionID) else {
            return
        }
        let worktree = try Worktree(workspace: workspace, storage: storage)
        let filesBefore = try await worktree.uncommittedDiff()
        let turn = ChatTurn(
            message: addInstructions(to: addTranscript(earlierItems, to: message, for: session), for: session),
            canEditFiles: canEditFiles && session.mode != .ask,
            folder: workspace.folder,
            modelID: session.agent.modelID,
            effort: session.agent.effort,
            sessionID: session.agentSessionID,
            extraEnvironment: environment(for: session)?.variableValues ?? [:],
            imagePaths: imagePaths,
            permissions: permissions(for: session),
            shouldKeepChecklist: true
        )

        activity[sessionID] = "Thinking"
        let agent = try AgentFactory.makeAgent(for: session.agent.harness)
        // The stream keeps events in the order the agent sent them.
        let (events, sender) = AsyncStream.makeStream(of: ChatEvent.self)
        let reader = Task {
            var isMessageOpen = false
            for await event in events {
                show(event, in: sessionID, isMessageOpen: &isMessageOpen)
            }
        }
        let reply: ChatReply
        do {
            reply = try await agent.chat(turn) { sender.yield($0) }
        } catch {
            // Show everything the agent said before showing what went wrong.
            sender.finish()
            await reader.value
            throw error
        }
        sender.finish()
        await reader.value

        recordUsage(reply.limits, for: session.agent.harness)
        update(sessionID) { session in
            session.agentSessionID = reply.sessionID
            session.contextUsage = reply.contextUsage
        }

        let filesNow = try await worktree.uncommittedDiff()
        if filesNow != filesBefore {
            try await showChanges(filesNow, in: sessionID, workspace: workspace)
        }
    }

    /// An agent that joins later has not seen the conversation, so include it once.
    private func addTranscript(_ items: [ChatItem], to message: String, for session: ChatSession) -> String {
        let transcript = items.transcript(maxCharacters: maxTranscriptCharacters)
        if session.agentSessionID != nil || transcript.isEmpty {
            return message
        }
        return """
            Here is the conversation so far. The files already contain any changes it mentions.

            \(transcript)

            The user now says:
            \(message)
            """
    }

    /// Tells an agent that is new to the session how to work in it.
    private func addInstructions(to message: String, for session: ChatSession) -> String {
        guard let instructions = session.instructions, session.agentSessionID == nil else {
            return message
        }
        return """
            These are the instructions for this conversation. Follow them, and do not repeat them to the user.

            \(instructions)

            The user's message:
            \(message)
            """
    }

    private func show(_ event: ChatEvent, in sessionID: UUID, isMessageOpen: inout Bool) {
        update(sessionID) { $0.items.apply(event, isMessageOpen: &isMessageOpen) }
        guard isWorking(sessionID) else {
            return
        }
        switch event {
        case .toolStarted(let tool): activity[sessionID] = tool.title
        case .textAdded: activity[sessionID] = "Writing"
        case .toolFinished, .textFinished, .checklistChanged: activity[sessionID] = "Thinking"
        }
    }

    private func openChangesIfWanted() {
        if case .pluginDraft = page {
            // The preview of the plugin is there.
            return
        }
        if AppSettings.shouldOpenChanges {
            isShowingChanges = true
        }
    }

    private func showChanges(_ changedFiles: [FileDiff], in sessionID: UUID, workspace: Workspace) async throws {
        append(.changes(changedFiles.map { ChangedFile($0) }), to: sessionID)
        update(sessionID) { $0.hasChanges = !changedFiles.isEmpty }
        if selectedSession?.id == sessionID {
            files = changedFiles
            openChangesIfWanted()
        }

        guard AppSettings.shouldRunChecks, let session = session(sessionID),
              let environment = environment(for: session) else {
            return
        }
        if !environment.checkCommand.isEmpty {
            activity[sessionID] = "Running \(environment.checkCommand)"
        }
        let check = try await StepEngine.runCommand(
            environment.checkCommand, folder: workspace.folder, variables: environment.variableValues)
        if let check {
            append(.check(check), to: sessionID)
        }
    }

    func askToFix(_ check: CheckResult, in sessionID: UUID) {
        let maxOutputCharacters = 4_000
        let output = check.output.suffix(maxOutputCharacters)
        send("`\(check.command)` failed. Please fix it.\n\n```\n\(output)\n```", to: sessionID)
    }

    // MARK: Asking for permission

    private func permissions(for session: ChatSession) -> TurnPermissions {
        let sessionID = session.id
        return TurnPermissions(mode: session.permissionMode ?? .standard) { request in
            return await self.askUser(request, in: sessionID)
        }
    }

    /// Shows the request above the message box, and waits until the user answers.
    private func askUser(_ request: PermissionRequest, in sessionID: UUID) async -> PermissionAnswer {
        return await withTaskCancellationHandler {
            // Nobody would answer a request that comes after the work has ended.
            if Task.isCancelled || !isWorking(sessionID) {
                return .deny
            }
            return await withCheckedContinuation { waitingAgent in
                waitingAgents[request.id] = waitingAgent
                permissionRequests[sessionID, default: []].append(request)
            }
        } onCancel: {
            // The agent took its request back.
            Task { @MainActor in self.answer(request, with: .deny, in: sessionID) }
        }
    }

    func answer(_ request: PermissionRequest, with answer: PermissionAnswer, in sessionID: UUID) {
        guard let waitingAgent = waitingAgents.removeValue(forKey: request.id) else {
            return
        }
        permissionRequests[sessionID]?.removeAll { $0.id == request.id }
        if request.kind == .plan && answer == .allow {
            // The plan is done, so the next message is about the work itself.
            setPermissionMode(.acceptEdits, for: sessionID)
        }
        waitingAgent.resume(returning: answer)
    }

    private func denyAllRequests(in sessionID: UUID) {
        for request in permissionRequests[sessionID] ?? [] {
            answer(request, with: .deny, in: sessionID)
        }
        permissionRequests[sessionID] = nil
    }

    /// What to show for a busy session. Nil when it is not working.
    func visibleActivity(of sessionID: UUID) -> String? {
        if isWorking(sessionID), permissionRequests[sessionID]?.isEmpty == false {
            return "Waiting for your permission"
        }
        return activity[sessionID]
    }

    // MARK: Step by step

    /// While a step waits for review, a message asks for a change to that step.
    /// Otherwise it asks for a new plan.
    private func answerInSteps(
        _ message: String, imagePaths: [String], sessionID: UUID, workspace: Workspace
    ) async throws {
        guard let session = session(sessionID) else {
            return
        }
        if let plan = session.activePlan, let stepIndex = plan.currentStepIndex,
           plan.steps[stepIndex].status == .review {
            try await workOnStep(sessionID, stepIndex: stepIndex) { engine, plan, permissions, onActivity in
                try await engine.changeStep(
                    plan, stepIndex: stepIndex, instructions: message, imagePaths: imagePaths,
                    permissions: permissions, onActivity: onActivity)
            }
            return
        }

        let environment = environment(for: session)
        let request = CodingTask(
            title: session.title, request: message,
            worktreePath: workspace.folder, branchName: workspace.branchName, recordFolder: workspace.recordFolder,
            agent: session.agent, checkCommand: environment?.checkCommand ?? "",
            variables: environment?.variableValues ?? [:], sessionID: session.agentSessionID)
        activity[sessionID] = "Planning the steps"
        let (plan, limits) = try await engine.plan(
            request, imagePaths: imagePaths, permissions: permissions(for: session),
            onActivity: activityHandler(for: sessionID))
        recordUsage(limits, for: session.agent.harness)
        update(sessionID) { session in
            session.plans.append(plan)
            session.agentSessionID = plan.sessionID
            session.contextUsage = plan.contextUsage
        }
        append(.plan(plan.id), to: sessionID)
    }

    func writeCurrentStep(_ sessionID: UUID) {
        guard let stepIndex = session(sessionID)?.activePlan?.currentStepIndex else {
            return
        }
        if isFolderTaken(for: sessionID) {
            return
        }
        run(sessionID, "Starting") {
            if let workspace = self.session(sessionID)?.workspace {
                try await self.recordFilesBeforeChange(sessionID, workspace: workspace)
            }
            try await self.workOnStep(sessionID, stepIndex: stepIndex) { engine, plan, permissions, onActivity in
                try await engine.writeStep(
                    plan, stepIndex: stepIndex, permissions: permissions, onActivity: onActivity)
            }
        }
    }

    private typealias StepWork = @Sendable (
        StepEngine, CodingTask, TurnPermissions, @escaping @Sendable (String) -> Void
    ) async throws -> (CodingTask, [UsageLimit])

    /// Has the agent write or change a step, then shows the result in the chat.
    private func workOnStep(_ sessionID: UUID, stepIndex: Int, _ work: StepWork) async throws {
        guard let session = session(sessionID), let plan = currentPlan(sessionID) else {
            return
        }
        let statusBefore = plan.steps[stepIndex].status
        updatePlan(sessionID) { $0.steps[stepIndex].status = .writing }

        let newPlan: CodingTask
        do {
            let limits: [UsageLimit]
            (newPlan, limits) = try await work(
                engine, plan, permissions(for: session), activityHandler(for: sessionID))
            recordUsage(limits, for: plan.agent.harness)
        } catch {
            let isRewrite = statusBefore == .review
            // After a failed change, the earlier version is still there to review.
            updatePlan(sessionID) { $0.steps[stepIndex].status = isRewrite ? .review : .failed }
            throw error
        }

        replacePlan(sessionID, with: newPlan)
        let step = newPlan.steps[stepIndex]
        let changedFiles = try await engine.diff(for: newPlan, stepIndex: stepIndex)
        append(.agent("**Step \(stepIndex + 1): \(step.title).** \(step.summary)"), to: sessionID)
        append(.changes(changedFiles.map { ChangedFile($0) }), to: sessionID)
        if let check = step.check {
            append(.check(check), to: sessionID)
        }
        update(sessionID) { $0.hasChanges = !changedFiles.isEmpty }
        if selectedSession?.id == sessionID {
            files = changedFiles
            openChangesIfWanted()
        }
    }

    /// Saves the step as a commit, then has the agent write the next one.
    func acceptStep(_ sessionID: UUID) {
        guard let stepIndex = session(sessionID)?.activePlan?.currentStepIndex else {
            return
        }
        run(sessionID, "Saving the step") {
            guard let plan = self.currentPlan(sessionID) else {
                return
            }
            let newPlan = try await self.engine.acceptStep(plan, stepIndex: stepIndex)
            self.replacePlan(sessionID, with: newPlan)
            self.update(sessionID) { $0.hasChanges = false }
            let result = plan.workspace.isProjectFolder ? "accepted" : "accepted and committed"
            self.append(.notice("Step \(stepIndex + 1) \(result)."), to: sessionID)
            if self.selectedSession?.id == sessionID {
                self.files = []
            }
            guard let nextIndex = newPlan.currentStepIndex else {
                let place = plan.workspace.isProjectFolder ? "in your project folder" : "on branch \(newPlan.branchName)"
                self.append(.notice("All steps are done, \(place)."), to: sessionID)
                return
            }
            try await self.workOnStep(sessionID, stepIndex: nextIndex) { engine, plan, permissions, onActivity in
                try await engine.writeStep(
                    plan, stepIndex: nextIndex, permissions: permissions, onActivity: onActivity)
            }
        }
    }

    /// Asks about the changes in this step that have no explanation.
    func askWhy(_ sessionID: UUID) {
        guard let plan = session(sessionID)?.activePlan, let stepIndex = plan.currentStepIndex else {
            return
        }
        let notes = NoteMatcher.match(step: plan.steps[stepIndex], files: files)
        var unexplained: [(file: String, hunk: Hunk)] = []
        for file in files {
            for hunk in file.hunks where notes[hunk.id]?.explanations.isEmpty == true {
                unexplained.append((file.path, hunk))
            }
        }
        let hunksToExplain = unexplained
        run(sessionID, "Asking for the reason") {
            guard let plan = self.currentPlan(sessionID) else {
                return
            }
            let (newPlan, limits) = try await self.engine.explainMissing(
                plan, stepIndex: stepIndex, hunks: hunksToExplain, onActivity: self.activityHandler(for: sessionID))
            self.recordUsage(limits, for: plan.agent.harness)
            self.replacePlan(sessionID, with: newPlan)
        }
    }

    func askForSecondOpinion(_ sessionID: UUID) {
        guard let session = session(sessionID), let stepIndex = session.activePlan?.currentStepIndex,
              let reviewer = reviewer(for: session) else {
            return
        }
        let choice = AgentChoice(harness: reviewer.kind, modelID: reviewer.defaultModel?.id)
        run(sessionID, "\(reviewer.kind.name) is checking the step") {
            guard let plan = self.currentPlan(sessionID) else {
                return
            }
            let (newPlan, limits) = try await self.engine.reviewStep(
                plan, stepIndex: stepIndex, reviewer: choice, onActivity: self.activityHandler(for: sessionID))
            self.recordUsage(limits, for: reviewer.kind)
            self.replacePlan(sessionID, with: newPlan)
            let problemCount = newPlan.steps[stepIndex].reviewNotes.count
            if problemCount == 0 {
                self.append(.notice("\(reviewer.kind.name) checked this step and found no problems."), to: sessionID)
            } else {
                self.append(.notice("\(reviewer.kind.name) left \(problemCount) notes next to the changes."), to: sessionID)
            }
        }
    }

    /// The plan in use, with the session's latest agent and conversation.
    private func currentPlan(_ sessionID: UUID) -> CodingTask? {
        guard let session = session(sessionID), var plan = session.activePlan else {
            return nil
        }
        plan.agent = session.agent
        plan.sessionID = session.agentSessionID
        return plan
    }

    private func updatePlan(_ sessionID: UUID, _ change: (inout CodingTask) -> Void) {
        update(sessionID) { session in
            guard !session.plans.isEmpty else {
                return
            }
            change(&session.plans[session.plans.count - 1])
        }
    }

    private func replacePlan(_ sessionID: UUID, with newPlan: CodingTask) {
        updatePlan(sessionID) { $0 = newPlan }
        update(sessionID) { session in
            session.agentSessionID = newPlan.sessionID
            session.contextUsage = newPlan.contextUsage
        }
    }

    // MARK: Going back to an earlier message

    /// "Step by step" has a plan that depends on the commits of its steps, so it can't go back this way.
    func canRewind(_ session: ChatSession) -> Bool {
        return session.mode != .steps && !isWorking(session.id)
    }

    /// The files that would go back to how they were before this message.
    /// Throws an error that says why when the files can't go back.
    func filesToRewind(to messageID: UUID, in sessionID: UUID) async throws -> [String] {
        guard let session = session(sessionID), let workspace = session.workspace,
              session.fileRecords?[messageID] != nil else {
            throw CrosscodeError("Crosscode has no record of the files from before this message.")
        }
        if let reason = reasonToWait(for: sessionID) {
            throw CrosscodeError(reason)
        }
        // Git refuses to read the same folder twice at once.
        await fileReading?.value
        let worktree = try Worktree(workspace: workspace, storage: storage)
        return try await worktree.filesToRestore(session.fileRecords(startingAt: messageID))
    }

    /// Takes a message and everything after it out of the chat, and puts the message back in the box.
    func rewind(to messageID: UUID, in sessionID: UUID, restoresFiles: Bool) {
        guard let session = session(sessionID), canRewind(session) else {
            return
        }
        if !restoresFiles {
            clearSuggestions(for: sessionID)
            rewindChat(to: messageID, in: sessionID)
            save()
            return
        }
        guard let workspace = session.workspace else {
            return
        }
        // Another session may have started since the user was asked.
        if let reason = reasonToWait(for: sessionID) {
            errorMessage = reason
            return
        }
        // Edits that are still only in the editor must not overwrite the restored files later.
        code.save()
        run(sessionID, "Rewinding") {
            try await self.recordFilesBeforeChange(sessionID, workspace: workspace)
            let worktree = try Worktree(workspace: workspace, storage: self.storage)
            try await worktree.restoreFiles(session.fileRecords(startingAt: messageID))
            let changes = try await worktree.uncommittedDiff()
            self.update(sessionID) { $0.hasChanges = !changes.isEmpty }
            // Only now, so that the chat stays complete when the files could not go back.
            self.rewindChat(to: messageID, in: sessionID)
            self.reloadCode()
        }
    }

    private func rewindChat(to messageID: UUID, in sessionID: UUID) {
        var rewoundMessage: RewoundMessage?
        update(sessionID) { session in
            rewoundMessage = session.rewind(to: messageID)
            session.updatedAt = Date()
        }
        guard let message = rewoundMessage else {
            return
        }
        // Text that the user already typed stays, below the old message.
        let typedText = drafts[sessionID] ?? ""
        drafts[sessionID] = typedText.isEmpty ? message.text : message.text + "\n\n" + typedText
        let images = storage.readImages(message.images) + (draftImages[sessionID] ?? [])
        draftImages[sessionID] = Array(images.prefix(DraftImage.maxImagesPerMessage))
        storage.removeImages(in: message.removedItems)
        plugins.closeInChat(message.removedItems)
        attachedText[sessionID] = message.quote
        rewoundCode[sessionID] = message.code
        clearSelectedText(in: sessionID)
        workWaitingForSignIn[sessionID] = nil
        sentFiles[sessionID] = nil
    }

    func detachRewoundCode(in sessionID: UUID) {
        rewoundCode[sessionID] = nil
    }

    /// Lets the user go back to how the files were before this message.
    private func recordFiles(beforeAnswerTo messageID: UUID, in sessionID: UUID, workspace: Workspace) async {
        // After signing in, the same message is sent again. The first record is the right one.
        if session(sessionID)?.fileRecords?[messageID] != nil {
            return
        }
        // The agent can answer without a record. Rewinding then only changes the chat.
        guard let worktree = try? Worktree(workspace: workspace, storage: storage),
              let files = try? await worktree.recordFiles(name: "\(messageID.uuidString.lowercased())-before") else {
            return
        }
        update(sessionID) { session in
            var records = session.fileRecords ?? [:]
            records[messageID] = FileRecord(before: files)
            session.fileRecords = records
        }
    }

    private func recordFilesAfterAnswer(in sessionID: UUID) async {
        guard let session = session(sessionID), let workspace = session.workspace,
              let messageID = session.items.last(where: { session.fileRecords?[$0.id] != nil })?.id else {
            return
        }
        // This work may be stopped already, and then git would not run. A new task is not.
        let recording = Task {
            let worktree = try Worktree(workspace: workspace, storage: storage)
            return try await worktree.recordFiles(name: "\(messageID.uuidString.lowercased())-after")
        }
        // Without this record, rewinding compares with the files as they are at that time.
        if let files = try? await recording.value {
            update(sessionID) { $0.fileRecords?[messageID]?.after = files }
        }
    }

    // MARK: Keeping or discarding changes

    func commitChanges(_ sessionID: UUID) {
        guard let session = session(sessionID), let workspace = session.workspace else {
            return
        }
        run(sessionID, workspace.isProjectFolder ? "Keeping the changes" : "Committing") {
            let worktree = try Worktree(workspace: workspace, storage: self.storage)
            _ = try await worktree.commitAll(message: session.title)
            self.update(sessionID) { $0.hasChanges = false }
            let notice = workspace.isProjectFolder ? "Changes kept." : "Changes committed to \(workspace.branchName)."
            self.append(.notice(notice), to: sessionID)
        }
    }

    func discardChanges(_ sessionID: UUID) {
        guard let session = session(sessionID), let workspace = session.workspace else {
            return
        }
        run(sessionID, "Discarding", recordsFiles: true) {
            if let plan = self.currentPlan(sessionID), let stepIndex = plan.currentStepIndex {
                let newPlan = try await self.engine.discardStep(plan, stepIndex: stepIndex)
                self.replacePlan(sessionID, with: newPlan)
            } else {
                try await Worktree(workspace: workspace, storage: self.storage).reset(to: "HEAD")
            }
            self.update(sessionID) { $0.hasChanges = false }
            self.append(.notice("Changes discarded."), to: sessionID)
        }
    }

    var storageFolder: URL { return storage.folder }

    func showStorageInFinder() {
        do {
            // The folder does not exist until something is saved.
            try FileManager.default.createDirectory(at: storage.folder, withIntermediateDirectories: true)
            NSWorkspace.shared.open(storage.folder)
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    func showInFinder(_ workspace: Workspace) {
        NSWorkspace.shared.open(URL(fileURLWithPath: workspace.folder))
    }

    func showInFinder(_ file: CodeFile) {
        guard let place = code.place else {
            return
        }
        showInFinder(path: URL(fileURLWithPath: place.folder.folder).appendingPathComponent(file.path).path)
    }

    func showInFinder(path: String) {
        NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: path)])
    }

    // MARK: Running work

    private func append(_ content: ChatItem.Content, to sessionID: UUID) {
        update(sessionID) { session in
            session.items.append(ChatItem(content))
            session.updatedAt = Date()
        }
    }

    func update(_ sessionID: UUID, _ change: (inout ChatSession) -> Void) {
        guard let index = library.sessions.firstIndex(where: { $0.id == sessionID }) else {
            return
        }
        change(&library.sessions[index])
    }

    private func activityHandler(for sessionID: UUID) -> @Sendable (String) -> Void {
        return { text in
            Task { @MainActor in
                // A late report must not make a finished session look busy.
                if self.isWorking(sessionID) {
                    self.activity[sessionID] = text
                }
            }
        }
    }

    /// Runs one piece of work for a session, and shows any error in its chat.
    /// `recordsFiles` is true for work whose changes belong to the latest message.
    private func run(
        _ sessionID: UUID, _ firstActivity: String, recordsFiles: Bool = false, work: @escaping () async throws -> Void
    ) {
        if isWorking(sessionID) {
            return
        }
        clearSuggestions(for: sessionID)
        // Newer work takes the place of a message that still waited.
        workWaitingForSignIn[sessionID] = nil
        activity[sessionID] = firstActivity
        save()

        runningWork[sessionID] = Task {
            await fileReading?.value
            do {
                try await work()
            } catch is CancellationError {
                append(.notice("You stopped this."), to: sessionID)
                await findUnfinishedChanges(sessionID)
            } catch let error as SignInNeededError {
                update(sessionID) { session in
                    let itemID = session.items.addSignInNeeded(error)
                    session.updatedAt = Date()
                    workWaitingForSignIn[sessionID] = WaitingWork(
                        harness: error.harness, chatItemID: itemID, firstActivity: firstActivity, work: work)
                }
                await findUnfinishedChanges(sessionID)
            } catch {
                append(.problem(error.localizedDescription), to: sessionID)
                await findUnfinishedChanges(sessionID)
            }
            if recordsFiles {
                await recordFilesAfterAnswer(in: sessionID)
            }
            update(sessionID) { $0.items.closeOpenWork() }
            denyAllRequests(in: sessionID)
            activity[sessionID] = nil
            runningWork[sessionID] = nil
            save()
            reloadFiles()
        }
    }

    /// An agent that stopped halfway may have changed files. The user must be able to see and discard those.
    private func findUnfinishedChanges(_ sessionID: UUID) async {
        guard let session = session(sessionID), let workspace = session.workspace else {
            return
        }
        if reasonToWait(for: sessionID) != nil {
            // The changes in the folder belong to another session.
            return
        }
        // This work may be stopped already, and then git would not run. A new task is not.
        let search = Task {
            return try await Worktree(workspace: workspace, storage: storage).uncommittedDiff()
        }
        // The user has already been told what went wrong, so a second error adds nothing.
        if let changes = try? await search.value {
            update(sessionID) { $0.hasChanges = !changes.isEmpty }
        }
    }
}

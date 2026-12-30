import CrosscodeCore
import Foundation
import Observation

/// What the Skills page shows and does: the skills of each agent, the chosen one, and edits that are not saved yet.
@MainActor
@Observable
final class SkillBrowser {
    enum Answer {
        case found([Skill])
        case failed(String)
    }

    enum SaveProblem: Equatable {
        /// Another app changed the file. The user has to choose which version to keep.
        case otherVersion
        case message(String)
    }

    /// Where the user was when they opened the page.
    struct Surroundings {
        /// Where the agents would work. The project there can have skills of its own.
        var folder = ""
        var hasProject = false
        /// The variables of the environment that the user chose. Agents can need them to sign in.
        var variables: [String: String] = [:]
    }

    /// A skill that has no file yet. It will be for all agents.
    @MainActor
    struct NewSkill {
        let assistant = SkillAssistant()
        /// Personal or project.
        var origin: Skill.Origin
        var text: SkillText
        fileprivate let startText: SkillText
        /// The skill that this one is a copy of.
        let source: Skill?

        init(origin: Skill.Origin, text: SkillText = SkillText(), source: Skill? = nil) {
            self.origin = origin
            self.text = text
            self.source = source
            startText = text
        }

        var hasEdits: Bool { return text != startText }
    }

    /// An agent that is not in here is still being asked.
    private(set) var answers: [HarnessKind: Answer] = [:]
    private(set) var selectedSkill: Skill?
    /// Why the file of the chosen skill can't be shown.
    private(set) var readProblem: String?
    private(set) var saveProblem: SaveProblem?
    /// The file of the chosen skill, as it is on disk.
    private var savedDocument: SkillDocument?
    /// The files that the user is editing, by their real path. They stay here when the user looks at
    /// another skill or page, so nothing that was typed gets lost.
    private var editedDocuments: [String: SkillDocument] = [:]
    /// The agents that help with these edits, by the same path.
    private var assistants: [String: SkillAssistant] = [:]
    private let writer = SkillWriter()
    /// The agent that the user chose to write skills. Nil means the one from the Settings page.
    var writingAgent: AgentChoice?
    /// Stays here too when the user looks at something else.
    private(set) var newSkill: NewSkill?
    private(set) var isShowingNewSkill = false

    /// The agents that have skills.
    private(set) var kinds: [HarnessKind] = []
    private var surroundings = Surroundings()
    private var folder: String { return surroundings.folder }
    var hasProject: Bool { return surroundings.hasProject }
    private var isShowingSamples = false

    private var storage: SkillStorage { return SkillStorage(projectFolder: folder) }

    // MARK: Finding skills

    /// Asks all agents at the same time, and shows each answer as soon as it is there.
    func load(_ kinds: [HarnessKind], in newSurroundings: Surroundings) async {
        // In the same folder, the skills are most likely still the same. Showing them while
        // the agents answer looks calmer than an empty list.
        if newSurroundings.folder != folder {
            answers = [:]
            findSharedSkills()
        }
        self.kinds = kinds
        surroundings = newSurroundings
        await reload()
        chooseFirstSkill()
    }

    private func reload() async {
        if isShowingSamples {
            return
        }
        await withTaskGroup(of: Void.self) { group in
            for kind in kinds {
                group.addTask { await self.reload(kind) }
            }
        }
        showNewVersionOfSelectedSkill()
    }

    private func reload(_ kind: HarnessKind) async {
        let askedFolder = folder
        let answer: Answer
        do {
            answer = .found(try await SkillFinder.find(for: kind, folder: askedFolder))
        } catch {
            answer = .failed(error.localizedDescription)
        }
        // The user can open the page for another project while the agent answers.
        if askedFolder == folder {
            answers[kind] = answer
            findSharedSkills()
        }
    }

    /// For screenshots, which must not show the user's own skills.
    func showSamples(_ skills: [Skill], of kinds: [HarnessKind]) {
        isShowingSamples = true
        surroundings.hasProject = true
        self.kinds = kinds
        for kind in kinds {
            answers[kind] = .found(skills.filter { $0.harness == kind })
        }
        chooseFirstSkill()
    }

    func skills(of kind: HarnessKind) -> [Skill] {
        guard case .found(let skills) = answers[kind] else {
            return []
        }
        return skills
    }

    private var allSkills: [Skill] { return kinds.flatMap { skills(of: $0) } }

    /// The skills that are for all agents. Every agent has them, but each one is in here once.
    private(set) var sharedSkills: [Skill] = []
    private var sharedFiles: Set<String> = []

    /// The skills that only this agent has in its folders.
    func ownSkills(of kind: HarnessKind) -> [Skill] {
        return skills(of: kind).filter { !isShared($0) }
    }

    func isShared(_ skill: Skill) -> Bool {
        guard let file = SkillStorage.realFile(of: skill) else {
            return false
        }
        return sharedFiles.contains(file)
    }

    /// Looks at the disk, so this only happens when the lists have changed.
    private func findSharedSkills() {
        var newSharedSkills: [Skill] = []
        var newSharedFiles: Set<String> = []
        for skill in allSkills {
            guard let file = SkillStorage.realFile(of: skill), !newSharedFiles.contains(file) else {
                continue
            }
            if storage.isShared(skill) {
                newSharedSkills.append(skill)
                newSharedFiles.insert(file)
            }
        }
        newSharedSkills.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        sharedSkills = newSharedSkills
        sharedFiles = newSharedFiles
    }

    /// In the order of the list on the page.
    private var shownSkills: [Skill] { return sharedSkills + kinds.flatMap { ownSkills(of: $0) } }

    /// Keeps the skill that was chosen before, if it is still there.
    private func chooseFirstSkill() {
        if isShowingNewSkill {
            return
        }
        let sameSkill = shownSkills.first { $0.id == selectedSkill?.id }
        if let skill = sameSkill ?? shownSkills.first {
            select(skill)
        } else {
            selectedSkill = nil
        }
    }

    /// The agent can know the skill by another name than the one in the file.
    private func showNewVersionOfSelectedSkill() {
        guard let selectedSkill, let file = SkillStorage.realFile(of: selectedSkill) else {
            return
        }
        let sameSkills = shownSkills.filter { SkillStorage.realFile(of: $0) == file }
        let newVersion = sameSkills.first { $0.harness == selectedSkill.harness } ?? sameSkills.first
        if let newVersion {
            self.selectedSkill = newVersion
        } else if !FileManager.default.fileExists(atPath: file) && !isEditing {
            // It was deleted, by another app or through an agent that shares the folder.
            self.selectedSkill = nil
            chooseFirstSkill()
        }
    }

    // MARK: Reading

    func select(_ skill: Skill) {
        isShowingNewSkill = false
        selectedSkill = skill
        saveProblem = nil
        reloadDocument()
    }

    /// Reads the file again, because another app can change it too. Edits are not touched.
    func reloadDocument() {
        savedDocument = nil
        readProblem = nil
        guard let selectedSkill else {
            return
        }
        do {
            savedDocument = try SkillDocument(skill: selectedSkill)
        } catch {
            readProblem = error.localizedDescription
        }
    }

    /// The version that is on screen.
    var document: SkillDocument? { return editedDocument ?? savedDocument }

    private var editedDocument: SkillDocument? {
        guard let selectedFile else {
            return nil
        }
        return editedDocuments[selectedFile]
    }

    private var selectedFile: String? {
        guard let selectedSkill else {
            return nil
        }
        return SkillStorage.realFile(of: selectedSkill)
    }

    // MARK: Editing

    var isEditing: Bool { return editedDocument != nil }

    func hasUnsavedEdits(_ skill: Skill) -> Bool {
        guard let file = SkillStorage.realFile(of: skill) else {
            return false
        }
        return editedDocuments[file]?.hasUnsavedEdits == true
    }

    var hasUnsavedEdits: Bool {
        return newSkill?.hasEdits == true || editedDocuments.values.contains { $0.hasUnsavedEdits }
    }

    func startEditing() {
        reloadDocument()
        if let savedDocument, let selectedFile {
            editedDocuments[selectedFile] = savedDocument
            assistants[selectedFile] = SkillAssistant()
        }
    }

    /// Called after each change that the user makes.
    func edit(_ newText: SkillText) {
        // Text fields also report a change when they get the keyboard.
        let currentText = isShowingNewSkill ? newSkill?.text : document?.text
        if newText == currentText {
            return
        }
        if isShowingNewSkill {
            newSkill?.text = newText
        } else if let selectedFile {
            editedDocuments[selectedFile]?.text = newText
        }
        // The user is most likely fixing it. The question about two versions still needs an answer.
        if saveProblem != .otherVersion {
            saveProblem = nil
        }
    }

    /// Throws the edits away and shows what is on disk.
    func stopEditing() {
        if let selectedFile {
            forgetEdits(of: selectedFile)
        }
        saveProblem = nil
        reloadDocument()
    }

    private func forgetEdits(of file: String) {
        editedDocuments[file] = nil
        assistants[file]?.stop()
        assistants[file] = nil
    }

    // MARK: Writing with an agent

    /// The one for the skill on screen. Nil when the user is only reading.
    var assistant: SkillAssistant? {
        if isShowingNewSkill {
            return newSkill?.assistant
        }
        guard let selectedFile else {
            return nil
        }
        return assistants[selectedFile]
    }

    /// Has the agent fill in the form on screen. The user can look at other skills in the meantime.
    func startWriting(
        with agent: AgentChoice, canChangeName: Bool, onUsage: @escaping ([UsageLimit]) -> Void
    ) {
        guard let assistant, let current = isShowingNewSkill ? newSkill?.text : document?.text else {
            return
        }
        let isNew = isShowingNewSkill
        let file = selectedFile
        let origin = isNew ? newSkill?.origin : selectedSkill?.origin
        let projectFolder = origin == .project ? folder : nil
        let variables = surroundings.variables

        assistant.start(current: current) { [writer] request, onActivity in
            var (text, limits) = try await writer.write(
                request, current: current, projectFolder: projectFolder, agent: agent, variables: variables,
                onActivity: onActivity)
            onUsage(limits)
            if !canChangeName {
                text.name = current.name
            }
            return text
        } onFinish: { text in
            // The assistant stops when its skill is gone, so this is still the same one.
            if isNew {
                self.newSkill?.text = text
            } else if let file {
                self.editedDocuments[file]?.text = text
            }
            self.saveProblem = nil
        }
    }

    func undoWriting() {
        if let text = assistant?.undo() {
            edit(text)
        }
    }

    /// Agents must not keep working after the app closes.
    func stopWriting() {
        newSkill?.assistant.stop()
        for assistant in assistants.values {
            assistant.stop()
        }
    }

    // MARK: Saving

    /// Saves what is on screen. When that does not work, `saveProblem` says why.
    func save(replacesOtherVersion: Bool = false) {
        // The agent's text would come too late.
        if assistant?.isWorking == true {
            return
        }
        do {
            if isShowingNewSkill {
                try createNewSkill()
            } else if let selectedFile {
                try saveDocument(selectedFile, replacesOtherVersion: replacesOtherVersion)
                saveProblem = nil
                reloadDocument()
            }
            Task { await reload() }
        } catch is SkillDocument.OtherVersionError {
            saveProblem = .otherVersion
        } catch {
            saveProblem = .message(error.localizedDescription)
        }
    }

    private func saveDocument(_ file: String, replacesOtherVersion: Bool = false) throws {
        guard var document = editedDocuments[file] else {
            return
        }
        let oldSkill = document.skill
        // A shared skill is in the list of each agent. Its old path leads nowhere after a new name.
        let oldVersions = isShared(oldSkill) ? allSkills.filter { SkillStorage.realFile(of: $0) == file } : [oldSkill]
        if document.hasUnsavedEdits {
            try storage.save(&document, replacesOtherVersion: replacesOtherVersion)
        }
        forgetEdits(of: file)
        // Asking the agent takes a few seconds, so the list shows the new name before that.
        for oldVersion in oldVersions {
            removeFromList(oldVersion)
            var newVersion = document.skill
            newVersion.harness = oldVersion.harness
            addToList(newVersion)
        }
        if selectedSkill?.id == oldSkill.id {
            selectedSkill = document.skill
        }
    }

    /// Saves everything before the app closes. Stops at the first skill that can't be saved.
    func saveAll() throws {
        for (file, document) in editedDocuments {
            do {
                try saveDocument(file)
            } catch is SkillDocument.OtherVersionError {
                throw CrosscodeError("Something else changed the skill \"\(document.skill.shortName)\" while you were "
                    + "editing it. Open the skill to choose which version to keep.")
            } catch {
                throw CrosscodeError("Crosscode could not save the skill \"\(document.skill.shortName)\". "
                    + error.localizedDescription)
            }
        }
        if newSkill?.hasEdits == true {
            do {
                try createNewSkill()
            } catch {
                throw CrosscodeError("Crosscode could not create your new skill. \(error.localizedDescription)")
            }
        }
        reloadDocument()
    }

    private func addToList(_ skill: Skill) {
        var newSkills = skills(of: skill.harness) + [skill]
        newSkills.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        answers[skill.harness] = .found(newSkills)
        findSharedSkills()
    }

    private func removeFromList(_ skill: Skill) {
        answers[skill.harness] = .found(skills(of: skill.harness).filter { $0.id != skill.id })
        findSharedSkills()
    }

    // MARK: New skills

    /// Opens an empty form, or the one that the user was filling in.
    func startNewSkill() {
        if newSkill == nil {
            newSkill = NewSkill(origin: .personal)
        }
        showNewSkill()
    }

    func showNewSkill() {
        saveProblem = nil
        isShowingNewSkill = newSkill != nil
    }

    /// Opens the form with the text of this skill in it. The original stays as it is.
    func startCopy(of skill: Skill) throws {
        var text = try SkillDocument(skill: skill).text
        text.name = skill.shortName
        if text.details.isEmpty {
            text.details = skill.details
        }
        let isPersonal = skill.origin == .personal
        if isPersonal {
            text.name += "-copy"
        }
        newSkill?.assistant.stop()
        newSkill = NewSkill(origin: .personal, text: text, source: skill)
        showNewSkill()
    }

    func chooseOrigin(_ origin: Skill.Origin) {
        newSkill?.origin = origin
        saveProblem = nil
    }

    func folderForNewSkill(origin: Skill.Origin) -> String {
        return storage.sharedFolder(for: origin)
    }

    func discardNewSkill() {
        newSkill?.assistant.stop()
        newSkill = nil
        isShowingNewSkill = false
        saveProblem = nil
        chooseFirstSkill()
    }

    private func createNewSkill() throws {
        guard let newSkill else {
            return
        }
        let skills = try storage.create(
            newSkill.text, for: kinds, origin: newSkill.origin, copying: newSkill.source)
        newSkill.assistant.stop()
        self.newSkill = nil
        for skill in skills {
            addToList(skill)
        }
        if let firstSkill = skills.first {
            select(firstSkill)
        }
    }

    // MARK: Deleting

    /// Nil when only the plugin or the account can remove the skill.
    func deletion(of skill: Skill) -> SkillStorage.Deletion? {
        return storage.deletion(of: skill)
    }

    /// Agents can share a folder. The skill is then in the list of each of them.
    func otherAgents(with skill: Skill) -> [HarnessKind] {
        guard let file = SkillStorage.realFile(of: skill) else {
            return []
        }
        let sameSkills = allSkills.filter { SkillStorage.realFile(of: $0) == file }
        return sameSkills.map { $0.harness }.filter { $0 != skill.harness }
    }

    func delete(_ skill: Skill) throws {
        let place = shownSkills.firstIndex { $0.id == skill.id } ?? 0
        let file = SkillStorage.realFile(of: skill)
        let sameSkills = isShared(skill) ? allSkills.filter { SkillStorage.realFile(of: $0) == file } : [skill]
        try storage.delete(skill)
        if let file {
            forgetEdits(of: file)
        }
        for sameSkill in sameSkills {
            removeFromList(sameSkill)
        }
        if selectedSkill?.id == skill.id {
            selectedSkill = nil
            // The next skill takes its place, as in other lists.
            let skillsLeft = shownSkills
            if let nextSkill = skillsLeft.dropFirst(place).first ?? skillsLeft.last, !isShowingNewSkill {
                select(nextSkill)
            }
            chooseFirstSkill()
        }
        Task { await reload() }
    }
}

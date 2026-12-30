import AppKit
import CrosscodeCore
import Observation

/// Holds what the code view shows. It outlives the view, so the user finds the same
/// file and search again after looking at a chat.
@MainActor
@Observable
final class CodeBrowser {
    /// The folder that the files come from.
    struct Place: Equatable {
        var projectID: UUID
        var folder: CodeFolder
    }

    private(set) var place: Place?
    private(set) var files: [String] = []
    private(set) var isLoadingFiles = false
    /// Why the files could not be listed or searched.
    private(set) var listProblem: String?
    private(set) var tree = FileTree(files: [])
    /// How the files differ from the last commit.
    private(set) var changes = FileChanges()
    var openFolders: Set<String> = []

    var searchText = ""
    var matchesCase = false
    /// Nil until a search has finished.
    private(set) var results: [FileMatches]?
    /// Files with the searched text in their name.
    private(set) var nameMatches: [String] = []

    /// All open files. Everything below is about the one on screen.
    private(set) var tabs = FileTabs()
    /// The tabs of the other projects, for when the user comes back to them.
    private var tabsByProject: [UUID: FileTabs] = [:]
    var openPath: String? { return tabs.selectedPath }
    private(set) var file: CodeFile?
    /// Why the file could not be opened.
    private(set) var fileProblem: String?
    private(set) var selectedLines: ClosedRange<Int>?
    /// True when the user selected the lines, to start a thread about them.
    /// Lines from a search result or an earlier thread are only pointed out.
    private(set) var isAskingAboutSelection = false
    /// The version on screen has edits that are not on disk yet.
    private(set) var hasUnsavedEdits = false
    /// Why the edits could not be saved. The user then has to choose what to do with them.
    private(set) var saveProblem: String?
    /// Goes up when the text is replaced by something else than the user's typing.
    private(set) var textVersion = 0
    let help = CodeHelp()

    /// Where the cursor and the pointer are in the open file.
    @ObservationIgnored var cursor = TextPosition(line: 0, character: 0)
    @ObservationIgnored var pointer = TextPosition(line: 0, character: 0)
    /// How far down each file was scrolled, for when the user comes back to its tab.
    @ObservationIgnored var scrollHeights: [String: Double] = [:]

    /// A suggestion that the user clicked. The editor puts it into the text.
    var chosenSuggestion: Completion?

    /// The text as it was on disk when it was last read or saved.
    private var savedText = ""
    /// What the user wanted to open when the edits could not be saved.
    private var waitingForSave: [() -> Void] = []
    /// When each file was last changed, to find out what other apps have changed.
    private var changeDates: [String: Date]?

    /// A place to go back to.
    private struct EarlierPlace {
        var path: String
        var lineNumber: Int
    }
    private var earlierPlaces: [EarlierPlace] = []

    /// True until the search field has taken the keyboard.
    var isSearchRequested = false

    /// True while showing made-up data for screenshots, which has no files on disk.
    private var usesSampleData = false

    static let shortestSearch = 2
    private static let maxNameMatches = 30

    // MARK: Files

    func show(_ newPlace: Place?) {
        if newPlace == place {
            return
        }
        if usesSampleData {
            place = newPlace
            return
        }
        if !save() {
            waitingForSave.append { [weak self] in
                self?.show(newPlace)
                Task { await self?.reload() }
            }
            return
        }
        if let place {
            tabsByProject[place.projectID] = tabs
        }
        place = newPlace
        help.stopAllServers()
        changeDates = nil
        earlierPlaces = []
        files = []
        tree = FileTree(files: [])
        changes = FileChanges()
        openFolders = []
        results = nil
        nameMatches = []
        file = nil
        fileProblem = nil
        select(nil)
        tabs = FileTabs()
        scrollHeights = [:]
        if let newPlace, let earlierTabs = tabsByProject[newPlace.projectID] {
            tabs = earlierTabs
            showSelectedTab()
        }
    }

    /// Called when the user selects lines, or clears the selection.
    func select(_ lines: ClosedRange<Int>?) {
        let isAsking = lines != nil
        // Runs after every typed letter. Without this check, the whole view would be drawn again.
        if selectedLines != lines || isAskingAboutSelection != isAsking {
            selectedLines = lines
            isAskingAboutSelection = isAsking
        }
    }

    private var folder: CodeFolder? { return place?.folder }

    /// Reads the list of files again, and the open file, because other apps may have changed them.
    func reload() async {
        guard let folder, !usesSampleData else {
            return
        }
        isLoadingFiles = files.isEmpty
        defer { isLoadingFiles = false }
        do {
            // Sorting many files takes a moment, so it must not hold up the window.
            let loading = Task.detached {
                let newFiles = try await folder.files()
                return (newFiles, FileTree(files: newFiles), folder.changeDates(of: newFiles))
            }
            let (newFiles, newTree, newDates) = try await loading.value
            if folder != self.folder {
                // The user chose another project in the meantime.
                return
            }
            listProblem = nil
            if newFiles != files {
                files = newFiles
                tree = newTree
            }
            if let changeDates {
                help.filesChanged(OutsideChange.find(from: changeDates, to: newDates, in: folder.folder))
            }
            changeDates = newDates
        } catch {
            listProblem = error.localizedDescription
        }
        reloadOpenFile()
        await reloadChanges()
    }

    /// Asks git again which files changed. In a big project this takes longer than
    /// listing the files, so the list does not wait for it.
    func reloadChanges() async {
        guard let folder, !usesSampleData else {
            return
        }
        do {
            let newChanges = try await folder.changes()
            // The user may have chosen another project in the meantime.
            if folder == self.folder && newChanges != changes {
                changes = newChanges
            }
        } catch {
            // The view stops this work when it starts a newer one. That is not a problem to show.
            if folder == self.folder && !Task.isCancelled {
                changes = FileChanges()
                listProblem = error.localizedDescription
            }
        }
    }

    private func reloadOpenFile() {
        guard let folder, let openPath else {
            return
        }
        do {
            let newFile = try folder.open(openPath)
            if hasUnsavedEdits {
                if newFile.text != savedText {
                    saveProblem = changedElsewhere(openPath)
                }
                return
            }
            if newFile != file {
                let wasMissing = file == nil
                showText(of: newFile)
                if wasMissing {
                    help.open(path: openPath, text: newFile.text, projectFolder: folder.folder)
                } else {
                    help.edited(newFile.text)
                }
                // The selected lines may be somewhere else now.
                select(nil)
            }
            fileProblem = nil
        } catch {
            if hasUnsavedEdits {
                saveProblem = error.localizedDescription
            } else {
                showProblem(error)
            }
        }
    }

    /// Opens a file, and points out these lines in it.
    func open(_ path: String, lines: ClosedRange<Int>? = nil) {
        guard let folder, !usesSampleData else {
            return
        }
        if !save() {
            waitingForSave.append { [weak self] in self?.open(path, lines: lines) }
            return
        }
        select(nil)
        let isOpenAlready = path == openPath && file != nil
        tabs.open(path)
        openFolders.formUnion(FileTree.folders(above: path))
        if isOpenAlready {
            reloadOpenFile()
        } else {
            do {
                let newFile = try folder.open(path)
                showText(of: newFile)
                fileProblem = nil
                help.open(path: path, text: newFile.text, projectFolder: folder.folder)
            } catch {
                showProblem(error)
            }
        }
        if let file {
            selectedLines = lines?.clamped(to: 1...file.lines.count)
        }
    }

    // MARK: Tabs

    func close(_ path: String) {
        if usesSampleData {
            return
        }
        if path != openPath {
            tabs.close(path)
            return
        }
        if !save() {
            waitingForSave.append { [weak self] in self?.close(path) }
            return
        }
        tabs.close(path)
        showSelectedTab()
    }

    func closeOthers(_ path: String) {
        if usesSampleData {
            return
        }
        if !save() {
            waitingForSave.append { [weak self] in self?.closeOthers(path) }
            return
        }
        let isOnScreen = path == openPath
        tabs.closeOthers(path)
        if !isOnScreen {
            showSelectedTab()
        }
    }

    func showNextTab() {
        if let path = tabs.nextPath {
            open(path)
        }
    }

    func showPreviousTab() {
        if let path = tabs.previousPath {
            open(path)
        }
    }

    /// Reads the file of the selected tab, after that tab took the place of another one.
    private func showSelectedTab() {
        // Otherwise the old file would be taken for an earlier version of the new one.
        file = nil
        fileProblem = nil
        if let openPath {
            open(openPath)
        } else {
            help.closeFile()
            select(nil)
        }
    }

    private func showText(of newFile: CodeFile) {
        file = newFile
        savedText = newFile.text
        hasUnsavedEdits = false
        saveProblem = nil
        textVersion += 1
    }

    private func showProblem(_ error: Error) {
        file = nil
        hasUnsavedEdits = false
        saveProblem = nil
        fileProblem = error.localizedDescription
        help.closeFile()
        select(nil)
    }

    // MARK: Editing

    /// Called after each change that the user makes.
    func edit(_ newText: String) {
        // Someone who types on wants to stay in this file for now.
        waitingForSave = []
        file?.replaceText(newText)
        let text = file?.text ?? ""
        hasUnsavedEdits = text != savedText
        if !hasUnsavedEdits {
            saveProblem = nil
        }
        help.edited(text)
    }

    /// Writes the edits to disk. Returns false when that did not work, and then `saveProblem` says why.
    /// `replacesOtherVersion` also writes over changes that another app made in the meantime.
    @discardableResult
    func save(replacesOtherVersion: Bool = false) -> Bool {
        guard let folder, let file, hasUnsavedEdits else {
            return true
        }
        do {
            if !replacesOtherVersion {
                let textOnDisk = try folder.open(file.path).text
                if textOnDisk != savedText && textOnDisk != file.text {
                    saveProblem = changedElsewhere(file.path)
                    return false
                }
            }
            try folder.save(file)
        } catch {
            saveProblem = error.localizedDescription
            return false
        }
        savedText = file.text
        hasUnsavedEdits = false
        saveProblem = nil
        help.saved()
        Task { await reloadChanges() }
        finishWaiting()
        return true
    }

    /// Throws the edits away and shows what is on disk.
    func discardEdits() {
        hasUnsavedEdits = false
        saveProblem = nil
        reloadOpenFile()
        finishWaiting()
    }

    private func finishWaiting() {
        let actions = waitingForSave
        waitingForSave = []
        for action in actions {
            action()
        }
    }

    private func changedElsewhere(_ path: String) -> String {
        return "Something else changed \(FileTree.name(of: path)) while you were editing it."
    }

    // MARK: Definitions

    /// Opens the place where the name at this position is defined.
    func goToDefinition(at position: TextPosition) {
        guard let openPath else {
            return
        }
        Task {
            guard let location = await help.definition(at: position), let folder else {
                NSSound.beep()
                return
            }
            if self.openPath != openPath {
                // The user went somewhere else in the meantime.
                return
            }
            earlierPlaces.append(EarlierPlace(path: openPath, lineNumber: position.line + 1))
            let lineNumber = location.range.start.line + 1
            open(Self.path(location.file, in: folder), lines: lineNumber...lineNumber)
        }
    }

    /// Points out one line of the open file.
    func showLine(_ lineNumber: Int) {
        if let file {
            select(nil)
            selectedLines = min(lineNumber, file.lines.count)...min(lineNumber, file.lines.count)
        }
    }

    var canGoBack: Bool { return !earlierPlaces.isEmpty }

    /// Goes back to where the user was before the last jump to a definition.
    func goBack() {
        if let place = earlierPlaces.popLast() {
            open(place.path, lines: place.lineNumber...place.lineNumber)
        }
    }

    /// The path inside the project, or the full path for a file somewhere else.
    private static func path(_ file: String, in folder: CodeFolder) -> String {
        let projectFolder = URL(fileURLWithPath: folder.folder).resolvingSymlinksInPath().path + "/"
        let realFile = URL(fileURLWithPath: file).resolvingSymlinksInPath().path
        return realFile.hasPrefix(projectFolder) ? String(realFile.dropFirst(projectFolder.count)) : file
    }

    /// Called after the user turned language servers on or off.
    func languageServerSettingChanged() {
        help.stopAllServers()
        if let folder, let file {
            help.open(path: file.path, text: file.text, projectFolder: folder.folder)
        }
    }

    // MARK: Searching

    /// What the user searches for, or nil when it is too short to be useful.
    var searchedText: String? {
        let text = searchText.trimmingCharacters(in: .whitespaces)
        return text.count >= Self.shortestSearch ? text : nil
    }

    /// Files with the text in their name come before files with the text in a folder's name.
    private func findNames(with text: String) -> [String] {
        var inName: [String] = []
        var inFolder: [String] = []
        for path in files where path.localizedCaseInsensitiveContains(text) {
            if FileTree.name(of: path).localizedCaseInsensitiveContains(text) {
                inName.append(path)
            } else {
                inFolder.append(path)
            }
        }
        return Array((inName + inFolder).prefix(Self.maxNameMatches))
    }

    /// Runs again after each typed letter. The view cancels the search before it.
    func search() async {
        if usesSampleData {
            return
        }
        guard let folder, let searchedText else {
            results = nil
            nameMatches = []
            return
        }
        // Wait until the user stops typing for a moment.
        try? await Task.sleep(for: .milliseconds(250))
        if Task.isCancelled {
            return
        }
        nameMatches = findNames(with: searchedText)
        do {
            let found = try await folder.search(searchedText, matchesCase: matchesCase)
            if Task.isCancelled {
                return
            }
            results = found
            listProblem = nil
        } catch {
            if !Task.isCancelled {
                results = nil
                listProblem = error.localizedDescription
            }
        }
    }

    /// The selected lines, as they get sent to the agent.
    var selection: CodeSelection? {
        guard let file, let selectedLines else {
            return nil
        }
        return file.selection(selectedLines)
    }

    func showSample(
        files: [String], changes: FileChanges, openPaths: [String], file: CodeFile, selectedLines: ClosedRange<Int>?,
        searchText: String, results: [FileMatches]?
    ) {
        usesSampleData = true
        self.files = files
        tree = FileTree(files: files)
        self.changes = changes
        openFolders = Set(FileTree.folders(above: file.path))
        self.file = file
        for path in openPaths {
            tabs.open(path)
        }
        tabs.open(file.path)
        select(selectedLines)
        self.searchText = searchText
        self.results = results
    }
}

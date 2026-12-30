import AppKit
import CrosscodeCore
import Observation

/// The help that language servers give for the open file: its problems, suggestions while
/// typing, and explanations. It also keeps the servers running.
@MainActor
@Observable
final class CodeHelp {
    enum Status: Equatable {
        /// No file is open, or there is no server for this kind of file.
        case none
        case notInstalled(LanguageServerKind)
        /// The name of the language.
        case starting(String)
        /// The name of the server.
        case ready(String)
        /// The reason.
        case failed(String)
    }

    /// The list that opens while the user types.
    struct Suggestions {
        var matches: [Completion]
        var selectedIndex = 0
        /// Where the word that is being typed starts in the text.
        var wordStart: Int
        /// The place that the server was asked about.
        var position: TextPosition
        /// The place of the word on screen, measured from the top left of the code.
        var anchor: CGRect
    }

    /// The card that opens when the pointer rests on a name.
    struct Explanation {
        var text: String
        var problems: [CodeProblem]
        var anchor: CGRect
    }

    private struct ServerKey: Hashable {
        var languageName: String
        var rootFolder: String
    }

    private struct OpenFile {
        /// The full path on this Mac.
        var path: String
        var text: String
        var kind: LanguageServerKind
        var rootFolder: String

        var serverKey: ServerKey { return ServerKey(languageName: kind.languageName, rootFolder: rootFolder) }
    }

    private(set) var status = Status.none
    private var hiddenServerOffers = AppSettings.hiddenServerOffers
    private(set) var suggestions: Suggestions?
    private(set) var explanation: Explanation?
    /// Where the card with the explanation is. The pointer can move into it, to scroll.
    var explanationPlace = CGRect.zero

    private var problemsByFile: [String: [CodeProblem]] = [:]
    private var openFile: OpenFile?
    private var servers: [ServerKey: LanguageServer] = [:]
    /// The server of the open file, once it is ready.
    private var server: LanguageServer?
    private var connecting: Task<Void, Never>?
    private var suggesting: Task<Void, Never>?
    private var explaining: Task<Void, Never>?
    /// Everything the server suggested for the word that is being typed.
    private var allSuggestions: [Completion] = []

    /// Nobody scrolls further than this, and a longer list is slow to draw.
    private static let maxSuggestions = 100

    // MARK: The open file

    /// `path` is the path inside the project, or a full path for a file outside it.
    func open(path: String, text: String, projectFolder: String) {
        let previousFile = openFile
        closeFile()
        guard AppSettings.usesLanguageServers, let kind = LanguageServerKind.find(forPath: path) else {
            return
        }
        var file = OpenFile(path: projectFolder + "/" + path, text: text, kind: kind, rootFolder: "")
        file.rootFolder = kind.rootFolder(forPath: path, projectFolder: projectFolder)
        if path.hasPrefix("/") {
            file.path = path
            // The server that led the user to this file also knows the most about it.
            let isSameLanguage = previousFile?.kind == kind
            file.rootFolder = isSameLanguage ? previousFile?.rootFolder ?? projectFolder : projectFolder
        }
        openFile = file
        connecting = Task { await connect(file) }
    }

    private func connect(_ file: OpenFile) async {
        status = .starting(file.kind.languageName)
        do {
            guard let newServer = await findServer(for: file) else {
                if !Task.isCancelled {
                    status = .notInstalled(file.kind)
                }
                return
            }
            try await newServer.waitUntilReady()
            // The user may have opened another file, or edited this one, while the server started.
            guard !Task.isCancelled, let currentFile = openFile else {
                return
            }
            newServer.open(currentFile.path, text: currentFile.text)
            server = newServer
            status = .ready(newServer.name)
        } catch {
            servers[file.serverKey] = nil
            if !Task.isCancelled {
                status = .failed(error.localizedDescription)
            }
        }
    }

    /// Nil when the server is not on this Mac.
    private func findServer(for file: OpenFile) async -> LanguageServer? {
        let key = file.serverKey
        if let runningServer = servers[key] {
            return runningServer
        }
        let kind = file.kind
        guard let found = await kind.findOnThisMac(rootFolder: file.rootFolder), !Task.isCancelled else {
            return nil
        }
        if let runningServer = servers[key] {
            return runningServer
        }
        let newServer = LanguageServer(
            kind: kind, command: found.command, program: found.program, rootFolder: file.rootFolder)
        newServer.onProblems = { [weak self] path, problems in
            self?.problemsByFile[Self.realPath(path)] = problems
        }
        newServer.onStop = { [weak self] reason in
            self?.serverStopped(key, reason: reason)
        }
        servers[key] = newServer
        return newServer
    }

    private func serverStopped(_ key: ServerKey, reason: String) {
        servers[key] = nil
        if openFile?.serverKey == key {
            server = nil
            problemsByFile = [:]
            closePopups()
            status = .failed(reason)
        }
    }

    func edited(_ text: String) {
        guard let path = openFile?.path else {
            return
        }
        openFile?.text = text
        server?.change(path, text: text)
        closeExplanation()
    }

    func saved() {
        if let path = openFile?.path {
            server?.saved(path)
        }
    }

    func closeFile() {
        connecting?.cancel()
        closePopups()
        if let path = openFile?.path {
            server?.close(path)
        }
        openFile = nil
        server = nil
        status = .none
    }

    /// Other apps and agents change files too. The servers do not notice that by themselves.
    func filesChanged(_ changes: [OutsideChange]) {
        for runningServer in servers.values where !changes.isEmpty {
            runningServer.filesChanged(changes)
        }
    }

    func restartServer() {
        guard let file = openFile else {
            return
        }
        closePopups()
        server = nil
        servers.removeValue(forKey: file.serverKey)?.stop()
        problemsByFile = [:]
        connecting?.cancel()
        connecting = Task { await connect(file) }
    }

    // MARK: Installing a server

    /// The server that Crosscode offers to install, in a bar above the code.
    var offeredServer: LanguageServerKind? {
        guard case .notInstalled(let kind) = status, !hiddenServerOffers.contains(kind.languageName) else {
            return nil
        }
        return kind
    }

    /// The menu at the top of the code still has the offer.
    func hideServerOffer(for kind: LanguageServerKind) {
        hiddenServerOffers.append(kind.languageName)
        AppSettings.hiddenServerOffers = hiddenServerOffers
    }

    func installRecipe(for kind: LanguageServerKind) -> InstallRecipe {
        return InstallRecipe.official(for: kind, rootFolder: openFile?.rootFolder ?? NSHomeDirectory())
    }

    /// Starts the server for the open file, if that was waiting for the installation.
    func serverWasInstalled() {
        if case .notInstalled = status {
            restartServer()
        }
    }

    func stopAllServers() {
        closeFile()
        for runningServer in servers.values {
            runningServer.stop()
        }
        servers = [:]
        problemsByFile = [:]
    }

    // MARK: Problems

    /// What is wrong in the open file, from top to bottom.
    var problems: [CodeProblem] {
        guard let path = openFile?.path else {
            return []
        }
        let found = problemsByFile[Self.realPath(path)] ?? []
        return found.sorted { $0.lineNumber < $1.lineNumber }
    }

    /// A server can use another path to the same file, because of links between folders.
    private static func realPath(_ path: String) -> String {
        return URL(fileURLWithPath: path).resolvingSymlinksInPath().path
    }

    // MARK: Suggestions

    /// True when typing this character asks for suggestions, such as the dot after a name.
    func startsSuggestions(_ typed: String) -> Bool {
        return server?.completionTriggers.contains(typed) == true
    }

    /// `word` is the part that the user has typed so far. `findAnchor` gives its place on screen.
    func suggest(
        _ word: String, wordStart: Int, position: TextPosition, typed: String?, findAnchor: @escaping () -> CGRect
    ) {
        closeExplanation()
        suggesting?.cancel()
        guard let server, let path = openFile?.path else {
            closeSuggestions()
            return
        }
        if suggestions?.wordStart == wordStart {
            // Shows what fits right away. The new answer of the server follows a moment later.
            showSuggestions(for: word, wordStart: wordStart, position: position, anchor: findAnchor())
        } else {
            suggestions = nil
        }
        suggesting = Task {
            // Without an answer there is nothing to suggest, and the user can type on.
            let answer = try? await server.completions(in: path, at: position, typed: typed)
            if Task.isCancelled {
                return
            }
            allSuggestions = answer ?? []
            showSuggestions(for: word, wordStart: wordStart, position: position, anchor: findAnchor())
        }
    }

    private func showSuggestions(for word: String, wordStart: Int, position: TextPosition, anchor: CGRect) {
        let matches = Array(Completion.matching(word, in: allSuggestions).prefix(Self.maxSuggestions))
        // A list with only the word that is there already would be in the way of the Return key.
        let isAlreadyTyped = matches.first?.newText == word
        if matches.isEmpty || isAlreadyTyped {
            suggestions = nil
            return
        }
        suggestions = Suggestions(matches: matches, wordStart: wordStart, position: position, anchor: anchor)
    }

    func moveSelection(by change: Int) {
        guard let current = suggestions else {
            return
        }
        let count = current.matches.count
        // Goes around: up from the first one leads to the last one.
        suggestions?.selectedIndex = (current.selectedIndex + change + count) % count
    }

    func closeSuggestions() {
        suggesting?.cancel()
        if suggestions != nil {
            suggestions = nil
        }
    }

    /// Changes that a suggestion needs in other places, such as an import at the top of the file.
    func otherEdits(for completion: Completion) async -> [TextEdit] {
        // The name itself is in the text already. Without an answer, the user has to add the import.
        return (try? await server?.otherEdits(for: completion)) ?? []
    }

    // MARK: Explanations

    func explain(_ position: TextPosition, problems: [CodeProblem], anchor: CGRect) {
        explaining?.cancel()
        let server = server
        let path = openFile?.path ?? ""
        explaining = Task {
            // Most places in a file have nothing to explain, and some servers call that an error.
            let text = (try? await server?.hover(in: path, at: position)) ?? ""
            if Task.isCancelled || (text.isEmpty && problems.isEmpty) {
                return
            }
            explanation = Explanation(text: text, problems: problems, anchor: anchor)
        }
    }

    func closeExplanation() {
        explaining?.cancel()
        explanationPlace = .zero
        if explanation != nil {
            explanation = nil
        }
    }

    func closePopups() {
        closeSuggestions()
        closeExplanation()
    }

    // MARK: Definitions

    var canFindDefinitions: Bool { return server != nil }

    func definition(at position: TextPosition) async -> CodeLocation? {
        guard let server, let path = openFile?.path else {
            return nil
        }
        return try? await server.definition(in: path, at: position)
    }

    // MARK: Screenshots

    func showSample(status: Status, problems: [CodeProblem], path: String) {
        self.status = status
        if let kind = LanguageServerKind.find(forPath: path) {
            openFile = OpenFile(path: path, text: "", kind: kind, rootFolder: "")
        }
        problemsByFile = [Self.realPath(path): problems]
    }
}

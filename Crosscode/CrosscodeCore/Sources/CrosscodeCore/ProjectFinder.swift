import Foundation

/// A project that another coding agent on this Mac already knows.
public struct FoundProject: Identifiable, Equatable, Sendable {
    public enum Source: String, CaseIterable, Sendable {
        case claudeCode = "Claude Code"
        case claudeDesktop = "Claude desktop"
        case codex = "Codex"
        case cursor = "Cursor"
        case antigravity = "Antigravity"
    }

    /// Ready to add, with the environments that were found.
    public var project: Project
    public var sources: [Source]
    /// Nil when none of the agents says.
    public var lastUsed: Date?

    public init(project: Project, sources: [Source], lastUsed: Date?) {
        self.project = project
        self.sources = sources
        self.lastUsed = lastUsed
    }

    public var id: String { return project.folder }

    public var variableCount: Int {
        var count = 0
        for environment in project.environments {
            count += environment.variables.count
        }
        return count
    }
}

/// Looks through the files of other coding agents for projects. It only reads them.
public struct ProjectFinder: Sendable {
    private let home: URL

    public init(home: URL = FileManager.default.homeDirectoryForCurrentUser) {
        self.home = home
    }

    private var supportFolder: URL { return home.appendingPathComponent("Library/Application Support") }

    /// A folder that one agent mentions.
    private struct Mention {
        var folder: String
        var source: FoundProject.Source
        var lastUsed: Date?
    }

    /// Finds all projects, the last used ones first.
    public func find() async -> [FoundProject] {
        var mentions = claudeCodeMentions()
        mentions += claudeDesktopMentions()
        mentions += codexMentions()
        mentions += editorMentions(appName: "Cursor", source: .cursor)
        mentions += editorMentions(appName: "Antigravity", source: .antigravity)

        var mentionsByFolder: [String: [Mention]] = [:]
        for mention in mentions {
            let folder = projectFolder(of: mention.folder)
            if isProject(folder) {
                mentionsByFolder[folder, default: []].append(mention)
            }
        }

        var found: [String: FoundProject] = [:]
        // Each folder starts git twice. Doing them all at once would slow the Mac down.
        let foldersAtOnce = 8
        let folders = mentionsByFolder.keys.sorted()
        for start in stride(from: 0, to: folders.count, by: foldersAtOnce) {
            let batch = folders[start..<min(start + foldersAtOnce, folders.count)]
            let projects = await withTaskGroup(of: (String, Project?).self) { group in
                for folder in batch {
                    group.addTask { return (folder, await self.makeProject(folder: folder)) }
                }
                var results: [(String, Project?)] = []
                for await result in group {
                    results.append(result)
                }
                return results
            }
            for (folder, project) in projects {
                guard let project else {
                    continue
                }
                // Two folders can belong to the same git project.
                var entry = found[project.folder] ?? FoundProject(project: project, sources: [], lastUsed: nil)
                for mention in mentionsByFolder[folder] ?? [] {
                    if !entry.sources.contains(mention.source) {
                        entry.sources.append(mention.source)
                    }
                    if let date = mention.lastUsed {
                        entry.lastUsed = max(date, entry.lastUsed ?? date)
                    }
                }
                found[project.folder] = entry
            }
        }
        return found.values.sorted { first, second in
            let firstDate = first.lastUsed ?? .distantPast
            let secondDate = second.lastUsed ?? .distantPast
            if firstDate != secondDate {
                return firstDate > secondDate
            }
            return first.project.name.localizedStandardCompare(second.project.name) == .orderedAscending
        }
    }

    // MARK: Which folders count

    /// Claude makes copies of a project inside it. Those belong to the project itself.
    /// Example: "/code/shop/.claude/worktrees/calm-owl" becomes "/code/shop".
    private func projectFolder(of folder: String) -> String {
        if let copyFolder = folder.range(of: "/.claude/worktrees/") {
            return String(folder[..<copyFolder.lowerBound])
        }
        return folder
    }

    private func isProject(_ folder: String) -> Bool {
        let homePath = home.path
        let otherFolders = [
            "/tmp/", "/private/tmp/", "/private/var/", "/var/",
            homePath + "/.claude/", homePath + "/.codex/", homePath + "/Library/",
            // Codex makes a folder here for each chat without a project.
            homePath + "/Documents/Codex/"
        ]
        if otherFolders.contains(where: { (folder + "/").hasPrefix($0) }) {
            return false
        }
        if (homePath + "/").hasPrefix(folder + "/") {
            // The home folder itself, or one that holds it.
            return false
        }
        var isFolder: ObjCBool = false
        return FileManager.default.fileExists(atPath: folder, isDirectory: &isFolder) && isFolder.boolValue
    }

    /// Nil when the folder can't be a project, for example the Documents folder.
    private func makeProject(folder: String) async -> Project? {
        guard let status = try? await ProjectMaker.status(of: folder) else {
            return nil
        }
        var project: Project
        switch status {
        case .usesGit(let topFolder): project = ProjectMaker.makeProject(folder: topFolder, usesGit: true)
        // Importing must not change the folder, so it does not start git either.
        case .hasNoCommits, .doesNotUseGit: project = ProjectMaker.makeProject(folder: folder, usesGit: false)
        }
        addEnvironments(to: &project)
        return project
    }

    // MARK: Projects of each agent

    private func claudeCodeMentions() -> [Mention] {
        let settings = readJSON(home.appendingPathComponent(".claude.json"))
        let projects = settings?["projects"] as? [String: Any] ?? [:]
        return projects.keys.map { folder in
            // Claude keeps the chats of "/code/my shop" in a folder called "-code-my-shop".
            let chatFolderName = String(folder.map { character -> Character in
                let isPlain = character.isASCII && (character.isLetter || character.isNumber)
                return isPlain ? character : "-"
            })
            let chatFolder = home.appendingPathComponent(".claude/projects").appendingPathComponent(chatFolderName)
            return Mention(folder: folder, source: .claudeCode, lastUsed: changeDate(of: chatFolder))
        }
    }

    private func claudeDesktopMentions() -> [Mention] {
        let sessionsFolder = supportFolder.appendingPathComponent("Claude/claude-code-sessions")
        guard let files = FileManager.default.enumerator(at: sessionsFolder, includingPropertiesForKeys: nil) else {
            return []
        }
        var mentions: [Mention] = []
        for case let file as URL in files where file.pathExtension == "json" {
            guard let session = readJSON(file) else {
                continue
            }
            // The first is the project, the second can be a copy of it.
            guard let folder = session["originCwd"] as? String ?? session["cwd"] as? String else {
                continue
            }
            var lastUsed: Date?
            if let milliseconds = session["lastActivityAt"] as? Double {
                lastUsed = Date(timeIntervalSince1970: milliseconds / 1000)
            }
            mentions.append(Mention(folder: folder, source: .claudeDesktop, lastUsed: lastUsed))
        }
        return mentions
    }

    /// Codex has a line for each project in its settings, such as:
    /// [projects."/code/my shop"]
    private func codexMentions() -> [Mention] {
        let file = home.appendingPathComponent(".codex/config.toml")
        guard let text = try? String(contentsOf: file, encoding: .utf8) else {
            return []
        }
        let start = "[projects."
        var mentions: [Mention] = []
        for line in text.components(separatedBy: "\n") {
            let trimmedLine = line.trimmingCharacters(in: .whitespaces)
            guard trimmedLine.hasPrefix(start), trimmedLine.hasSuffix("]") else {
                continue
            }
            let quotedFolder = String(trimmedLine.dropFirst(start.count).dropLast())
            if let folder = SimpleTOML.readText(quotedFolder) {
                mentions.append(Mention(folder: folder, source: .codex))
            }
        }
        return mentions
    }

    /// Cursor and Antigravity are made from Visual Studio Code, which keeps one
    /// small file for each folder that was opened.
    private func editorMentions(appName: String, source: FoundProject.Source) -> [Mention] {
        let storageFolder = supportFolder.appendingPathComponent("\(appName)/User/workspaceStorage")
        let folders = try? FileManager.default.contentsOfDirectory(at: storageFolder, includingPropertiesForKeys: nil)
        var mentions: [Mention] = []
        for folder in folders ?? [] {
            let workspace = readJSON(folder.appendingPathComponent("workspace.json"))
            guard let address = workspace?["folder"] as? String, let url = URL(string: address), url.isFileURL else {
                continue
            }
            mentions.append(Mention(folder: url.path, source: source, lastUsed: changeDate(of: folder)))
        }
        return mentions
    }

    // MARK: Environments

    private func addEnvironments(to project: inout Project) {
        let folder = URL(fileURLWithPath: project.folder)
        project.environments[0].variables = claudeVariables(in: folder)
        project.environments += codexEnvironments(in: folder)
    }

    private func claudeVariables(in folder: URL) -> [WorkEnvironment.Variable] {
        var values: [String: String] = [:]
        // The local file comes last, because it replaces values from the shared one.
        for fileName in ["settings.json", "settings.local.json"] {
            let settings = readJSON(folder.appendingPathComponent(".claude").appendingPathComponent(fileName))
            for (name, value) in settings?["env"] as? [String: String] ?? [:] {
                values[name] = value
            }
        }
        return values.keys.sorted().map { WorkEnvironment.Variable(name: $0, value: values[$0] ?? "") }
    }

    private func codexEnvironments(in folder: URL) -> [WorkEnvironment] {
        let environmentsFolder = folder.appendingPathComponent(".codex/environments")
        let files = try? FileManager.default.contentsOfDirectory(at: environmentsFolder, includingPropertiesForKeys: nil)
        var environments: [WorkEnvironment] = []
        for file in (files ?? []).sorted(by: { $0.path < $1.path }) where file.pathExtension == "toml" {
            guard let text = try? String(contentsOf: file, encoding: .utf8) else {
                continue
            }
            let sections = SimpleTOML.readSections(text)
            let name = sections.first { $0.name.isEmpty }?.values["name"] ?? "Codex"
            let testAction = sections.first { $0.name == "actions" && $0.values["icon"] == "test" }
            // The test command is all that is used from this file, so without one there is nothing to import.
            if let checkCommand = testAction?.values["command"] {
                environments.append(WorkEnvironment(name: name, checkCommand: checkCommand))
            }
        }
        return environments
    }

    // MARK: Reading files

    /// Nil when the file does not exist or has something else in it. Then there is nothing to import from it.
    private func readJSON(_ file: URL) -> [String: Any]? {
        guard let data = try? Data(contentsOf: file) else {
            return nil
        }
        return try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    }

    private func changeDate(of file: URL) -> Date? {
        let values = try? file.resourceValues(forKeys: [.contentModificationDateKey])
        return values?.contentModificationDate
    }
}

/// Reads the texts in a TOML file, the format of Codex's settings. Skips numbers and lists.
enum SimpleTOML {
    struct Section {
        /// Empty for the lines above the first section.
        var name: String
        var values: [String: String] = [:]
    }

    static func readSections(_ text: String) -> [Section] {
        var sections = [Section(name: "")]
        var lines = text.components(separatedBy: "\n")[...]
        while let line = lines.popFirst()?.trimmingCharacters(in: .whitespaces) {
            if line.hasPrefix("[") {
                // Both "[setup]" and "[[actions]]" start a section.
                sections.append(Section(name: line.trimmingCharacters(in: CharacterSet(charactersIn: "[] "))))
                continue
            }
            guard let equalsSign = line.firstIndex(of: "="), !line.hasPrefix("#") else {
                continue
            }
            let name = line[..<equalsSign].trimmingCharacters(in: .whitespaces)
            var value = line[line.index(after: equalsSign)...].trimmingCharacters(in: .whitespaces)
            // A text of more than one line stands between three quotes.
            for quotes in ["\"\"\"", "'''"] where value.hasPrefix(quotes) {
                while !value.dropFirst(quotes.count).contains(quotes), let nextLine = lines.popFirst() {
                    value += "\n" + nextLine
                }
            }
            sections[sections.count - 1].values[name] = readText(value)
        }
        return sections
    }

    /// Takes the quotes off a text. Nil when it is not a text.
    static func readText(_ quoted: String) -> String? {
        for quotes in ["\"\"\"", "'''", "\"", "'"] where quoted.hasPrefix(quotes) {
            let hasEscapes = quotes.hasPrefix("\"")
            var text = ""
            var rest = quoted.dropFirst(quotes.count)
            while !rest.isEmpty {
                if rest.hasPrefix(quotes) {
                    // A line break right after the opening quotes does not count.
                    let startsWithLineBreak = quotes.count == 3 && text.hasPrefix("\n")
                    return startsWithLineBreak ? String(text.dropFirst()) : text
                }
                let character = rest.removeFirst()
                if character == "\\" && hasEscapes && !rest.isEmpty {
                    let escaped = rest.removeFirst()
                    switch escaped {
                    case "n": text.append("\n")
                    case "t": text.append("\t")
                    default: text.append(escaped)
                    }
                } else {
                    text.append(character)
                }
            }
        }
        return nil
    }
}

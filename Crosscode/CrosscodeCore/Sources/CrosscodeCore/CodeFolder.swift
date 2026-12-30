import Foundation

/// Finds, searches, opens and saves the source files of one project.
public struct CodeFolder: Equatable, Sendable {
    public var folder: String
    public var usesGit: Bool

    /// Bigger files are almost always data, and would make the window slow.
    private static let maxFileBytes = 1_500_000
    private static let maxMatchesPerFile = 20
    /// Nobody reads more results than this, and a longer list makes the window slow.
    public static let maxMatches = 2_000

    public init(folder: String, usesGit: Bool) {
        self.folder = folder
        self.usesGit = usesGit
    }

    /// The paths of all files, inside the project folder. Leaves out files that git ignores.
    public func files() async throws -> [String] {
        let output: String
        if usesGit {
            output = try await Git(folder: folder).run(["ls-files", "-z", "--cached", "--others", "--exclude-standard"])
        } else {
            // An empty search text matches every file that has text in it.
            output = try await grep(["--files-with-matches", "-e", ""])
        }
        // A file with a merge conflict is listed more than once.
        let paths = Set(output.split(separator: "\0").map { String($0) })
        return paths.sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }

    /// The files that differ from the last commit. Always empty for a project without git.
    public func changes() async throws -> FileChanges {
        if !usesGit {
            return FileChanges()
        }
        let git = Git(folder: folder)
        let projectPath = try await git.pathInRepository()
        // Without "--no-optional-locks", this could get in the way of a git command
        // that the user runs at the same moment.
        let output = try await git.run([
            "--no-optional-locks", "status", "--porcelain", "-z", "--no-renames", "--untracked-files=all", "--", "."
        ])
        return FileChanges.parse(output, projectPath: projectPath)
    }

    /// Finds lines that contain the text exactly as typed.
    public func search(_ text: String, matchesCase: Bool) async throws -> [FileMatches] {
        var options = ["--line-number", "--no-column", "--fixed-strings", "--max-count", "\(Self.maxMatchesPerFile)"]
        if !matchesCase {
            options.append("--ignore-case")
        }
        let output = try await grep(options + ["-e", text])

        var results: [FileMatches] = []
        var matchCount = 0
        // Swift reads the two characters that end a line on Windows as one, which would join two rows.
        let rows = output.replacingOccurrences(of: "\r\n", with: "\n").split(separator: "\n")
        for row in rows {
            // Example of a row: src/app.ts, line number 12 and the text, with a zero byte in between.
            let parts = row.split(separator: "\0", maxSplits: 2, omittingEmptySubsequences: false)
            guard parts.count == 3, let lineNumber = Int(parts[1]) else {
                continue
            }
            if matchCount == Self.maxMatches {
                break
            }
            matchCount += 1
            let path = String(parts[0])
            let match = FileMatches.Match(
                lineNumber: lineNumber,
                text: Self.shorten(String(parts[2]), around: text, matchesCase: matchesCase))
            if results.last?.path == path {
                results[results.count - 1].matches.append(match)
            } else {
                results.append(FileMatches(path: path, matches: [match]))
            }
        }
        return results
    }

    private func grep(_ options: [String]) async throws -> String {
        // "-I" leaves out files that are not text.
        var arguments = ["grep", "--no-color", "-I", "--null"]
        if usesGit {
            return try await Git(folder: folder).run(arguments + ["--untracked"] + options, exitCodeForNothingFound: 1)
        }
        let ignoreFile = FileManager.default.temporaryDirectory
            .appendingPathComponent("crosscode-ignored-\(UUID().uuidString)")
        try IgnoredFiles.list.write(to: ignoreFile, atomically: true, encoding: .utf8)
        defer { try? FileManager.default.removeItem(at: ignoreFile) }
        arguments = ["-c", "core.excludesFile=\(ignoreFile.path)"] + arguments + ["--no-index", "--exclude-standard"]
        return try await Git(folder: folder).run(arguments + options, exitCodeForNothingFound: 1)
    }

    /// Cuts a long line to the part around the match, so the match can be seen in a narrow list.
    static func shorten(_ line: String, around text: String, matchesCase: Bool) -> String {
        let maxCharacters = 200
        let charactersBeforeMatch = 24
        let trimmed = line.trimmingCharacters(in: .whitespaces)
        let options: String.CompareOptions = matchesCase ? [] : [.caseInsensitive]
        guard let match = trimmed.range(of: text, options: options) else {
            return String(trimmed.prefix(maxCharacters))
        }
        let distance = trimmed.distance(from: trimmed.startIndex, to: match.lowerBound)
        if distance <= charactersBeforeMatch {
            return String(trimmed.prefix(maxCharacters))
        }
        let start = trimmed.index(match.lowerBound, offsetBy: -charactersBeforeMatch)
        return "..." + String(trimmed[start...].prefix(maxCharacters))
    }

    /// Opens a file of the project. A path that starts with a slash is a file outside the project,
    /// such as a library that the project uses. Those can only be read.
    public func open(_ path: String) throws -> CodeFile {
        let isOutside = path.hasPrefix("/")
        let file = isOutside ? URL(fileURLWithPath: path) : try locationInProject(of: path)
        let attributes: [FileAttributeKey: Any]
        do {
            attributes = try FileManager.default.attributesOfItem(atPath: file.path)
        } catch {
            throw CrosscodeError("\(path) is not there any more.")
        }
        if attributes[.type] as? FileAttributeType != .typeRegular {
            throw CrosscodeError("\(path) is a folder.")
        }
        if let size = attributes[.size] as? Int, size > Self.maxFileBytes {
            throw CrosscodeError("\(path) is too big to show here.")
        }
        let data = try Data(contentsOf: file)
        if data.contains(0) {
            throw CrosscodeError("\(path) is not a text file.")
        }
        var codeFile = CodeFile(path: path, text: String(decoding: data, as: UTF8.self))
        if isOutside {
            codeFile.readOnlyReason = "This file is not part of the project."
        } else if Data(codeFile.textOnDisk.utf8) != data {
            // Saving would also change parts of the file that the user did not touch.
            codeFile.readOnlyReason = "This file has unusual characters or line endings that Crosscode can't save."
        } else if !FileManager.default.isWritableFile(atPath: file.path) {
            codeFile.readOnlyReason = "You are not allowed to change this file."
        }
        return codeFile
    }

    /// Replaces the file on disk with this version.
    public func save(_ file: CodeFile) throws {
        if let reason = file.readOnlyReason {
            throw CrosscodeError(reason)
        }
        let location = try locationInProject(of: file.path)
        // Writes a new file first and then swaps them, so a crash can't leave half a file.
        try Data(file.textOnDisk.utf8).write(to: location, options: .atomic)
    }

    private func locationInProject(of path: String) throws -> URL {
        let projectFolder = URL(fileURLWithPath: folder).resolvingSymlinksInPath().path
        let file = URL(fileURLWithPath: folder).appendingPathComponent(path).resolvingSymlinksInPath()
        guard file.path.hasPrefix(projectFolder + "/") else {
            throw CrosscodeError("\(path) is a link to a file outside the project.")
        }
        return file
    }

    /// When each of these files was last changed. Used to find out what other apps have changed.
    public func changeDates(of paths: [String]) -> [String: Date] {
        var dates: [String: Date] = [:]
        let folderURL = URL(fileURLWithPath: folder)
        for path in paths {
            let file = folderURL.appendingPathComponent(path)
            // A file that was removed in the meantime has no date.
            let values = try? file.resourceValues(forKeys: [.contentModificationDateKey])
            dates[path] = values?.contentModificationDate
        }
        return dates
    }

    /// True when the project folder has a newer version of the file than the last commit.
    /// An agent that works in a separate copy of the commit does not see those edits.
    /// When the agent starts from another branch, a file that is different there counts too.
    public func hasUncommittedEdits(_ path: String, startBranch: String? = nil) async -> Bool {
        if !usesGit {
            return false
        }
        if let startBranch {
            let branch = Git.fullName(ofBranch: startBranch)
            let difference = try? await Git(folder: folder).run(["diff", "--name-only", branch, "--", ":(literal)\(path)"])
            if difference?.isEmpty == false {
                return true
            }
        }
        // ":(literal)" stops git from reading signs such as "*" in the name as a pattern.
        let output = try? await Git(folder: folder).run(["status", "--porcelain", "--", ":(literal)\(path)"])
        return output?.isEmpty == false
    }
}

/// The places in one file where a text was found.
public struct FileMatches: Identifiable, Equatable, Sendable {
    public struct Match: Equatable, Sendable {
        public var lineNumber: Int
        /// The line, cut when it is long.
        public var text: String

        public init(lineNumber: Int, text: String) {
            self.lineNumber = lineNumber
            self.text = text
        }
    }

    public var path: String
    public var matches: [Match]
    public var id: String { return path }

    public init(path: String, matches: [Match]) {
        self.path = path
        self.matches = matches
    }
}

public struct CodeFile: Equatable, Sendable {
    public var path: String
    /// Every line ends with one line break character here, also when the file on disk uses two.
    public private(set) var text: String
    public private(set) var lines: [String]
    /// Files made on Windows end their lines with two characters.
    private var usesWindowsLineEnds: Bool
    /// Why the user can't edit this file. Nil when editing is fine.
    public var readOnlyReason: String?

    public init(path: String, text: String) {
        self.path = path
        let plainText = text.replacingOccurrences(of: "\r\n", with: "\n")
        self.text = plainText
        self.lines = Self.split(plainText)
        self.usesWindowsLineEnds = plainText.utf8.count != text.utf8.count
    }

    public mutating func replaceText(_ newText: String) {
        // Pasted text can come from Windows too.
        text = newText.replacingOccurrences(of: "\r\n", with: "\n")
        lines = Self.split(text)
    }

    /// The text as it goes into the file.
    var textOnDisk: String {
        return usesWindowsLineEnds ? text.replacingOccurrences(of: "\n", with: "\r\n") : text
    }

    private static func split(_ text: String) -> [String] {
        var lines = text.components(separatedBy: "\n")
        if lines.count > 1 && lines.last == "" {
            // The file ends with a line break. That is not one more line.
            lines.removeLast()
        }
        return lines
    }

    public func selection(_ lineNumbers: ClosedRange<Int>) -> CodeSelection {
        let allowed = lineNumbers.clamped(to: 1...lines.count)
        let first = allowed.lowerBound
        let last = allowed.upperBound
        let text = lines[(first - 1)..<last].joined(separator: "\n")
        return CodeSelection(path: path, firstLine: first, lastLine: last, text: text)
    }
}

/// Lines of a file that a conversation is about.
public struct CodeSelection: Codable, Equatable, Sendable {
    public var path: String
    public var firstLine: Int
    public var lastLine: Int
    public var text: String
    /// True when the file had edits that the agent's own copy does not have.
    public var hasUncommittedEdits = false

    fileprivate static let maxCharacters = 40_000

    public init(path: String, firstLine: Int, lastLine: Int, text: String) {
        self.path = path
        self.firstLine = firstLine
        self.lastLine = lastLine
        self.text = text
    }

    /// Example: "line 12" or "lines 12 to 40"
    public var place: String {
        return firstLine == lastLine ? "line \(firstLine)" : "lines \(firstLine) to \(lastLine)"
    }

    /// What the agent gets in front of the user's message.
    public var explanationForAgent: String {
        var explanation = "The user selected \(place) of \(path)."
        if text.count > Self.maxCharacters {
            return explanation + " That is too much to repeat here, so read it in the file."
        }
        if hasUncommittedEdits {
            explanation += " The user's version of this file has edits that are not in your copy, "
                + "so line numbers can differ. This is the user's version:"
        }
        return explanation + "\n\n" + Self.putInFence(text)
    }

    /// Puts marks around the code. They have to be longer than any such marks in the code itself.
    fileprivate static func putInFence(_ code: String) -> String {
        var fence = "```"
        while code.contains(fence) {
            fence += "`"
        }
        return "\(fence)\n\(code)\n\(fence)"
    }
}

/// The file on screen in the code view. A message without selected text is sent with it.
public struct OpenFile: Equatable, Sendable {
    public var path: String
    public var text: String

    public init(path: String, text: String) {
        self.path = path
        self.text = text
    }

    /// What the agent gets in front of the user's message.
    /// The agent can read the file itself, so the text is only repeated when its own copy is older.
    /// `wasSentBefore` is true when the agent already got this same version of the file.
    public func explanationForAgent(hasUncommittedEdits: Bool, wasSentBefore: Bool) -> String {
        let explanation = "The user has \(path) open, and selected nothing in it."
        if !hasUncommittedEdits {
            return explanation
        }
        let warning = explanation + " The user's version of this file has edits that are not in your copy."
        if text.count > CodeSelection.maxCharacters {
            return warning + " It is too long to repeat here."
        }
        if wasSentBefore {
            return warning + " It is still the version that you got earlier."
        }
        return warning + " This is the user's version:\n\n" + CodeSelection.putInFence(text)
    }
}

/// The files of a project, arranged in folders.
public struct FileTree: Sendable {
    public struct Row: Identifiable, Equatable, Sendable {
        /// The path inside the project folder.
        public var path: String
        public var name: String
        /// How many folders this row is in.
        public var depth: Int
        public var isFolder: Bool
        public var id: String { return path }
    }

    private struct Folder {
        var folderPaths: [String] = []
        var filePaths: [String] = []
    }

    /// The project folder itself has an empty path.
    private var folders: [String: Folder] = ["": Folder()]

    /// The paths have to be sorted already.
    public init(files: [String]) {
        for path in files {
            let folderPath = Self.folderPath(of: path)
            addFolder(folderPath)
            folders[folderPath]?.filePaths.append(path)
        }
    }

    private mutating func addFolder(_ path: String) {
        if folders[path] != nil {
            return
        }
        folders[path] = Folder()
        let parentPath = Self.folderPath(of: path)
        addFolder(parentPath)
        folders[parentPath]?.folderPaths.append(path)
    }

    /// The rows to show, given the folders that the user opened. Folders come before files.
    public func rows(openFolders: Set<String>) -> [Row] {
        return rows(inside: "", depth: 0, openFolders: openFolders)
    }

    private func rows(inside folderPath: String, depth: Int, openFolders: Set<String>) -> [Row] {
        guard let folder = folders[folderPath] else {
            return []
        }
        var result: [Row] = []
        for path in folder.folderPaths {
            result.append(Row(path: path, name: Self.name(of: path), depth: depth, isFolder: true))
            if openFolders.contains(path) {
                result += rows(inside: path, depth: depth + 1, openFolders: openFolders)
            }
        }
        for path in folder.filePaths {
            result.append(Row(path: path, name: Self.name(of: path), depth: depth, isFolder: false))
        }
        return result
    }

    /// Example: "src/views/List.tsx" is in "src/views". A file at the top is in "".
    public static func folderPath(of path: String) -> String {
        guard let slash = path.lastIndex(of: "/") else {
            return ""
        }
        return String(path[..<slash])
    }

    public static func name(of path: String) -> String {
        guard let slash = path.lastIndex(of: "/") else {
            return path
        }
        return String(path[path.index(after: slash)...])
    }

    /// The folders to open so that this file can be seen.
    public static func folders(above path: String) -> [String] {
        var result: [String] = []
        var folder = folderPath(of: path)
        while !folder.isEmpty {
            result.append(folder)
            folder = folderPath(of: folder)
        }
        return result
    }
}

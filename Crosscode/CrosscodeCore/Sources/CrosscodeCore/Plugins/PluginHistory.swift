import Foundation

/// One version of a plugin that was installed at some time.
public struct PluginVersion: Identifiable, Equatable, Sendable {
    /// The commit that has the files of this version.
    public var id: String
    /// The version number from plugin.json, such as "1.2.0". Nil when the plugin has none.
    public var number: String?
    /// What changed, in the words of the user or of Crosscode.
    public var note: String
    public var date: Date

    public init(id: String, number: String?, note: String, date: Date) {
        self.id = id
        self.number = number
        self.note = note
        self.date = date
    }

    /// Example: "version 1.2.0"
    public var nameInSentence: String {
        guard let number else {
            return "an earlier version"
        }
        return "version \(number)"
    }
}

/// Keeps every version of a plugin that was installed.
///
/// Each plugin has a git repository of its own in Crosscode's folder, with one commit for each version.
/// It is apart from the folder that the plugin runs from, so a problem in here can't break the plugin.
public struct PluginHistory: Sendable {
    private static let numberLabel = "Version: "

    private let folder: URL
    private let git: Git

    public init(pluginID: String, storage: Storage) throws {
        guard PluginManifest.isUsable(id: pluginID) else {
            throw CrosscodeError("\"\(pluginID)\" can't be the id of a plugin.")
        }
        folder = storage.pluginVersionsFolder.appendingPathComponent(pluginID)
        // With a record folder, git does not use settings of the user such as signing.
        git = Git(folder: folder.path, recordFolder: folder.appendingPathComponent(".git").path)
    }

    private var hasVersions: Bool {
        get async {
            guard FileManager.default.fileExists(atPath: folder.path) else {
                return false
            }
            return (try? await git.headCommit()) != nil
        }
    }

    /// The newest version comes first.
    public func versions() async throws -> [PluginVersion] {
        guard await hasVersions else {
            return []
        }
        // The parts of a version end with a zero byte, and each version ends with the byte 1E.
        let output = try await git.run(["log", "--format=%H%x00%at%x00%s%x00%b%x1e"])
        var versions: [PluginVersion] = []
        for entry in output.components(separatedBy: "\u{1E}") {
            let parts = entry.components(separatedBy: "\0")
            guard parts.count == 4, let seconds = TimeInterval(parts[1]) else {
                continue
            }
            var number: String?
            if parts[3].hasPrefix(PluginHistory.numberLabel) {
                number = parts[3].dropFirst(PluginHistory.numberLabel.count)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
            }
            versions.append(PluginVersion(
                id: parts[0].trimmingCharacters(in: .whitespacesAndNewlines), number: number, note: parts[2],
                date: Date(timeIntervalSince1970: seconds)))
        }
        return versions
    }

    /// Adds a version. Does nothing when the newest version has the same files.
    func add(_ package: PluginPackage, note: String, date: Date = Date()) async throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        if await !hasVersions {
            try await git.run(["init", "--quiet"])
        }
        for name in PluginPackage.allFiles {
            let file = folder.appendingPathComponent(name)
            if FileManager.default.fileExists(atPath: file.path) {
                try FileManager.default.removeItem(at: file)
            }
        }
        try package.write(to: folder)
        // The user may have told git to leave out some kinds of files in all of their projects.
        try await git.run(["add", "--all", "--force"])
        let changedFiles = try await git.run(["status", "--porcelain"])
        if changedFiles.isEmpty {
            return
        }
        // The first line is the title of a commit, so a note with more lines would lose the rest.
        var message = note.components(separatedBy: .newlines).joined(separator: " ")
        if let number = package.manifest.pluginVersion {
            message += "\n\n" + PluginHistory.numberLabel + number
        }
        try await git.run(["commit", "--quiet", "--date", "\(Int(date.timeIntervalSince1970)) +0000", "--message", message])
    }

    /// What this version changed. For the first version, that is all of its files.
    public func changes(in version: PluginVersion) async throws -> [FileDiff] {
        let output = try await git.run([
            "-c", "core.quotepath=off", "-c", "log.showRoot=true", "show", "--format=",
            "--no-color", "--no-ext-diff", "--no-renames", "--unified=3", version.id
        ])
        return DiffParser.parse(output)
    }

    /// The files of an earlier version, ready to be installed again.
    public func package(of version: PluginVersion) async throws -> PluginPackage {
        let names = try await git.run(["ls-tree", "--name-only", version.id])
        var files: [String: String] = [:]
        for name in names.components(separatedBy: "\n") where PluginPackage.allFiles.contains(name) {
            files[name] = try await git.run(["show", "\(version.id):\(name)"])
        }
        return try PluginPackage.read(files)
    }

    func remove() throws {
        if FileManager.default.fileExists(atPath: folder.path) {
            try FileManager.default.removeItem(at: folder)
        }
    }
}

extension Storage {
    var pluginVersionsFolder: URL { return folder.appendingPathComponent("plugin-versions") }

    /// Installs a plugin and keeps it as a new version.
    /// Gives the reason when the plugin was installed, but the version could not be kept.
    public func installVersion(_ package: PluginPackage, note: String = "") async throws -> String? {
        let id = package.manifest.id
        var problem: String?
        do {
            // The plugin may be from before Crosscode kept versions, or someone may have changed its files.
            try await keepInstalledVersion(of: id)
        } catch {
            // Without git there are no versions, but the user can still install plugins.
            problem = error.localizedDescription
        }
        try install(package)
        do {
            let history = try PluginHistory(pluginID: id, storage: self)
            var usedNote = note.trimmingCharacters(in: .whitespacesAndNewlines)
            if usedNote.isEmpty {
                usedNote = try await history.versions().isEmpty ? "First version" : "Updated"
            }
            try await history.add(package, note: usedNote)
        } catch {
            problem = error.localizedDescription
        }
        return problem
    }

    /// Adds the plugin as it is now to its versions. Does nothing when that version is already there.
    public func keepInstalledVersion(of id: String) async throws {
        guard let package = installedPlugins().first(where: { $0.id == id })?.package else {
            return
        }
        let history = try PluginHistory(pluginID: id, storage: self)
        let isFirst = try await history.versions().isEmpty
        try await history.add(
            package, note: isFirst ? "Was already installed" : "Changed outside Crosscode",
            date: lastChange(of: id))
    }

    /// When a file of the installed plugin last changed.
    private func lastChange(of id: String) -> Date {
        let pluginFolder = pluginsFolder.appendingPathComponent(id)
        var dates: [Date] = []
        for name in PluginPackage.allFiles {
            let path = pluginFolder.appendingPathComponent(name).path
            let attributes = try? FileManager.default.attributesOfItem(atPath: path)
            if let date = attributes?[.modificationDate] as? Date {
                dates.append(date)
            }
        }
        return dates.max() ?? Date()
    }
}

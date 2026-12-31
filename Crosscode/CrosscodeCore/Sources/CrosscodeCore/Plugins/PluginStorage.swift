import Foundation

/// The files of one plugin, read into memory.
///
/// The user agrees to exactly what is in here. An agent can change the files of a draft
/// at any moment, so installing never reads them a second time.
public struct PluginPackage: Equatable, Sendable {
    static let manifestFile = "plugin.json"
    static let scriptFile = "main.js"
    static let instructionsFile = "instructions.md"
    static let readmeFile = "README.md"
    /// A plugin never has all of these. It has a script or instructions, but not both.
    public static let allFiles = [manifestFile, readmeFile, scriptFile, instructionsFile]
    private static let maxFileBytes = 1_000_000

    public var manifest: PluginManifest
    /// The script of a UI plugin. Empty for a chat plugin.
    public var script: String
    /// What the agent of a chat plugin is told. Empty for a UI plugin.
    public var instructions: String
    /// Tells the user about the plugin. Empty when there is no README.md.
    public var readme: String
    private var manifestText: String

    public static func hasManifest(in folder: URL) -> Bool {
        return FileManager.default.fileExists(atPath: folder.appendingPathComponent(manifestFile).path)
    }

    public static func read(_ folder: URL) throws -> PluginPackage {
        return try read { name in try readText(name, in: folder) }
    }

    /// Reads a plugin from the texts of its files, by their names.
    static func read(_ files: [String: String]) throws -> PluginPackage {
        return try read { name in files[name] }
    }

    /// `readText` gives the text of the file with that name, or nil when there is no such file.
    private static func read(_ readText: (String) throws -> String?) throws -> PluginPackage {
        func readNeededText(_ name: String) throws -> String {
            guard let text = try readText(name) else {
                throw CrosscodeError("The file \(name) is missing.")
            }
            return text
        }

        let manifestText = try readNeededText(manifestFile)
        let manifest = try PluginManifest.read(Data(manifestText.utf8))
        var package = PluginPackage(
            manifest: manifest, script: "", instructions: "", readme: "", manifestText: manifestText)
        switch manifest.kind {
        case .ui: package.script = try readNeededText(scriptFile)
        case .chat: package.instructions = try readNeededText(instructionsFile)
        }
        package.readme = try readText(readmeFile) ?? ""
        return package
    }

    private static func readText(_ name: String, in folder: URL) throws -> String? {
        let file = folder.appendingPathComponent(name)
        guard let attributes = try? FileManager.default.attributesOfItem(atPath: file.path) else {
            return nil
        }
        // A link could point at any other file on this Mac.
        if attributes[.type] as? FileAttributeType != .typeRegular {
            throw CrosscodeError("\(name) is not a normal file.")
        }
        if let size = attributes[.size] as? Int, size > maxFileBytes {
            throw CrosscodeError("\(name) is too big.")
        }
        return try String(contentsOf: file, encoding: .utf8)
    }

    func write(to folder: URL) throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try write(manifestText, to: PluginPackage.manifestFile, in: folder)
        switch manifest.kind {
        case .ui: try write(script, to: PluginPackage.scriptFile, in: folder)
        case .chat: try write(instructions, to: PluginPackage.instructionsFile, in: folder)
        }
        if !readme.isEmpty {
            try write(readme, to: PluginPackage.readmeFile, in: folder)
        }
    }

    private func write(_ text: String, to name: String, in folder: URL) throws {
        try text.write(to: folder.appendingPathComponent(name), atomically: true, encoding: .utf8)
    }
}

/// A plugin that the user installed.
public struct InstalledPlugin: Identifiable, Equatable, Sendable {
    /// Also the name of its folder.
    public var id: String
    public var package: PluginPackage?
    /// Why it can't be used. Nil when it can.
    public var problem: String?

    public var name: String { return package?.manifest.name ?? id }
}

/// A plugin that the user is making. The agent works in the folder of `project`.
public struct PluginDraft: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    /// Never shown with the user's own projects.
    public var project: Project
    /// The conversation in which it is made.
    public var sessionID: UUID
    /// The project that the preview works with.
    public var previewProjectID: UUID?
    /// The id of the installed plugin that was made from this draft. Nil when it was never installed.
    public var installedID: String?

    public init(id: UUID, project: Project, sessionID: UUID, previewProjectID: UUID?) {
        self.id = id
        self.project = project
        self.sessionID = sessionID
        self.previewProjectID = previewProjectID
    }

    public var folder: URL { return URL(fileURLWithPath: project.folder) }
    /// The preview keeps its data apart from the installed plugin.
    public var dataID: String { return "draft-" + id.uuidString.lowercased() }
}

/// Where Crosscode keeps plugins.
extension Storage {
    private static let guideFile = "PLUGIN_GUIDE.md"

    public var pluginsFolder: URL { return folder.appendingPathComponent("plugins") }
    public var pluginDraftsFolder: URL { return folder.appendingPathComponent("plugin-drafts") }
    var pluginDataFolder: URL { return folder.appendingPathComponent("plugin-data") }
    /// What the user agreed to for each plugin.
    private var pluginApprovalsFile: URL { return folder.appendingPathComponent("plugin-approvals.json") }

    public func installedPlugins() -> [InstalledPlugin] {
        // Without this folder, nothing has been installed yet.
        let names = (try? FileManager.default.contentsOfDirectory(atPath: pluginsFolder.path)) ?? []
        let approvals = readApprovals()
        var plugins: [InstalledPlugin] = []
        for name in names where PluginManifest.isUsable(id: name) {
            plugins.append(readPlugin(name, approved: approvals[name]))
        }
        return plugins.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    private func readPlugin(_ id: String, approved: PluginPermissions?) -> InstalledPlugin {
        do {
            let package = try PluginPackage.read(pluginsFolder.appendingPathComponent(id))
            if package.manifest.id != id {
                throw CrosscodeError("Its folder has another name than its \"id\".")
            }
            // Someone may have changed the file after the user agreed to it.
            if package.manifest.allowed != approved {
                throw CrosscodeError("Its permissions changed after you installed it. Install it again to use it.")
            }
            return InstalledPlugin(id: id, package: package)
        } catch {
            return InstalledPlugin(id: id, problem: error.localizedDescription)
        }
    }

    /// Takes the place of an earlier version with the same id. The data of the plugin stays.
    /// The app uses `installVersion`, which also keeps the version.
    public func install(_ package: PluginPackage) throws {
        let id = package.manifest.id
        var approvals = try readApprovalsForChange()
        let pluginFolder = pluginsFolder.appendingPathComponent(id)
        if FileManager.default.fileExists(atPath: pluginFolder.path) {
            try FileManager.default.removeItem(at: pluginFolder)
        }
        try package.write(to: pluginFolder)
        approvals[id] = package.manifest.allowed
        try saveApprovals(approvals)
    }

    public func removePlugin(_ id: String) throws {
        guard PluginManifest.isUsable(id: id) else {
            return
        }
        var approvals = try readApprovalsForChange()
        try FileManager.default.removeItem(at: pluginsFolder.appendingPathComponent(id))
        approvals[id] = nil
        try saveApprovals(approvals)
        try PluginData(id: id, storage: self).remove()
        try PluginHistory(pluginID: id, storage: self).remove()
    }

    private func readApprovals() -> [String: PluginPermissions] {
        // Without a readable list, every plugin asks to be installed again. Nothing runs by accident.
        return (try? readApprovalsForChange()) ?? [:]
    }

    private func readApprovalsForChange() throws -> [String: PluginPermissions] {
        guard FileManager.default.fileExists(atPath: pluginApprovalsFile.path) else {
            return [:]
        }
        let data = try Data(contentsOf: pluginApprovalsFile)
        return try JSONDecoder().decode([String: PluginPermissions].self, from: data)
    }

    private func saveApprovals(_ approvals: [String: PluginPermissions]) throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(approvals).write(to: pluginApprovalsFile, options: .atomic)
    }

    // MARK: Drafts

    /// Makes the folder for a new plugin, with the guide for the agent in it.
    /// With a package, the draft starts as a copy of that plugin.
    public func makePluginDraft(
        sessionID: UUID, previewProjectID: UUID?, copyOf package: PluginPackage? = nil
    ) throws -> PluginDraft {
        let id = UUID()
        let draftFolder = pluginDraftsFolder.appendingPathComponent(id.uuidString.lowercased())
        try FileManager.default.createDirectory(at: draftFolder, withIntermediateDirectories: true)
        try writeGuide(to: draftFolder)
        try package?.write(to: draftFolder)
        let project = Project(
            name: "Plugin", folder: draftFolder.path, usesGit: false, environments: [])
        return PluginDraft(id: id, project: project, sessionID: sessionID, previewProjectID: previewProjectID)
    }

    /// Gives the draft the guide of this version of Crosscode. An older one misses what plugins can do now.
    public func updateGuide(of draft: PluginDraft) throws {
        let guide = draft.folder.appendingPathComponent(Storage.guideFile)
        if try String(contentsOf: guide, encoding: .utf8) != PluginGuide.text {
            try writeGuide(to: draft.folder)
        }
    }

    private func writeGuide(to folder: URL) throws {
        try PluginGuide.text.write(
            to: folder.appendingPathComponent(Storage.guideFile), atomically: true, encoding: .utf8)
    }

    public func removePluginDraft(_ draft: PluginDraft) throws {
        let data = PluginData(id: draft.dataID, storage: self)
        try data.remove()
        let recordFolder = changeRecordsFolder.appendingPathComponent(draft.project.id.uuidString.lowercased())
        for unusedFolder in [draft.folder, recordFolder] where FileManager.default.fileExists(atPath: unusedFolder.path) {
            try FileManager.default.removeItem(at: unusedFolder)
        }
    }
}

/// The values that a plugin keeps between launches.
struct PluginData: Sendable {
    private static let maxBytes = 1_000_000
    private let file: URL

    init(id: String, storage: Storage) {
        file = storage.pluginDataFolder.appendingPathComponent(id + ".json")
    }

    private func readAll() throws -> [String: PluginValue] {
        guard FileManager.default.fileExists(atPath: file.path) else {
            return [:]
        }
        return try JSONDecoder().decode([String: PluginValue].self, from: Data(contentsOf: file))
    }

    func value(for name: String) throws -> PluginValue {
        return try readAll()[name] ?? .nothing
    }

    func set(_ value: PluginValue, for name: String) throws {
        var values = try readAll()
        values[name] = value
        let data = try JSONEncoder().encode(values)
        if data.count > PluginData.maxBytes {
            throw CrosscodeError("This plugin keeps too much data. The limit is 1 MB.")
        }
        try FileManager.default.createDirectory(
            at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: file, options: .atomic)
    }

    func remove() throws {
        if FileManager.default.fileExists(atPath: file.path) {
            try FileManager.default.removeItem(at: file)
        }
    }
}

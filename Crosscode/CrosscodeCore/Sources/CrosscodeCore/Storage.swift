import Foundation

/// Saves sessions and projects to disk, and knows where Crosscode keeps its files.
public struct Storage: Sendable {
    public let folder: URL

    public init(folder: URL) {
        self.folder = folder
    }

    /// Set CROSSCODE_HOME to keep test data away from real sessions.
    public static func standard() -> Storage {
        if let customFolder = ProcessInfo.processInfo.environment["CROSSCODE_HOME"] {
            return Storage(folder: URL(fileURLWithPath: customFolder))
        }
        let supportFolder = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return Storage(folder: supportFolder.appendingPathComponent("Crosscode"))
    }

    public var worktreesFolder: URL {
        return folder.appendingPathComponent("worktrees")
    }

    /// Records of changes, for projects that do not use git.
    public var changeRecordsFolder: URL {
        return folder.appendingPathComponent("change-records")
    }

    private var libraryFile: URL {
        return folder.appendingPathComponent("library.json")
    }

    public func save(_ library: Library) throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        let data = try encoder.encode(library)
        try data.write(to: libraryFile, options: .atomic)
    }

    public func load() throws -> Library {
        guard FileManager.default.fileExists(atPath: libraryFile.path) else {
            return Library()
        }
        let data = try Data(contentsOf: libraryFile)
        return try JSONDecoder().decode(Library.self, from: data)
    }
}

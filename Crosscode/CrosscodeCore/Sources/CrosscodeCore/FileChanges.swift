import Foundation

/// How a file differs from the last commit.
public enum FileChange: Equatable, Sendable {
    /// Also a file that git does not keep track of yet.
    case added
    case edited
    case deleted
    /// A merge left two versions of the file, and the user still has to choose.
    case conflicted
}

/// The files of a project that differ from the last commit.
public struct FileChanges: Equatable, Sendable {
    private var changesByFile: [String: FileChange]
    private var changesByFolder: [String: FileChange] = [:]

    public init(_ changesByFile: [String: FileChange] = [:]) {
        self.changesByFile = changesByFile
        for (path, change) in changesByFile {
            for folder in FileTree.folders(above: path) {
                if let otherChange = changesByFolder[folder] {
                    changesByFolder[folder] = Self.combine(change, otherChange)
                } else {
                    changesByFolder[folder] = change
                }
            }
        }
    }

    public func ofFile(_ path: String) -> FileChange? {
        return changesByFile[path]
    }

    /// One change that stands for all changes inside the folder, at any depth.
    public func insideFolder(_ path: String) -> FileChange? {
        return changesByFolder[path]
    }

    private static func combine(_ first: FileChange, _ second: FileChange) -> FileChange {
        if first == second {
            return first
        }
        // A conflict needs the user's attention, so it must not get lost among other changes.
        if first == .conflicted || second == .conflicted {
            return .conflicted
        }
        return .edited
    }

    /// Reads the output of "git status --porcelain -z --no-renames".
    ///
    /// Git gives paths from the top of the repository. `projectPath` is where the project is
    /// in there, such as "apps/web/". It is empty when the project is the whole repository.
    static func parse(_ output: String, projectPath: String) -> FileChanges {
        var changesByFile: [String: FileChange] = [:]
        for entry in output.split(separator: "\0") {
            // Example of an entry: " M src/app.ts". Two letters, a space and the path.
            let letters = String(entry.prefix(2))
            let path = String(entry.dropFirst(3))
            guard path.hasPrefix(projectPath) else {
                continue
            }
            let pathInProject = String(path.dropFirst(projectPath.count))
            changesByFile[pathInProject] = change(from: letters)
        }
        return FileChanges(changesByFile)
    }

    /// The first letter is about what is ready to be committed. The second is about edits after that.
    private static func change(from letters: String) -> FileChange {
        let conflicts = ["DD", "AU", "UD", "UA", "DU", "AA", "UU"]
        if conflicts.contains(letters) {
            return .conflicted
        }
        if letters.contains("D") {
            return .deleted
        }
        if letters == "??" || letters.contains("A") {
            return .added
        }
        return .edited
    }
}

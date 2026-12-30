import Foundation

/// A file that a message mentions, such as "src/app.ts:12".
public struct FileLink: Equatable, Sendable {
    /// Usually one path. There are more when several files have the mentioned name.
    /// A path is inside the project folder, or starts with a slash for a file somewhere else.
    public var paths: [String]
    /// The lines that the message points to, if any.
    public var lines: ClosedRange<Int>?

    public init(paths: [String], lines: ClosedRange<Int>? = nil) {
        self.paths = paths
        self.lines = lines
    }
}

/// Finds the names of files in a message. Only files that exist count.
public struct FileNames: Equatable, Sendable {
    /// A link, and the part of the text that it belongs to.
    public struct Match: Equatable, Sendable {
        public var range: Range<String.Index>
        public var link: FileLink
    }

    /// The folder that the agent works in.
    public let folder: String
    private let files: Set<String>
    /// The paths of all files with the same name, for messages that leave out the folder.
    private let pathsByName: [String: [String]]

    /// Longer text is never the name of a file.
    private static let maxCharacters = 500
    /// Signs that can stand around a name in a sentence.
    private static let separators: Set<Character> = [
        "\"", "'", "`", "(", ")", "[", "]", "{", "}", "<", ">", ",", ";", "|", "=", "*",
        "\u{2018}", "\u{2019}", "\u{201C}", "\u{201D}", "\u{2013}", "\u{2014}", "\u{2026}"
    ]
    /// Signs that can come after a name at the end of a sentence.
    private static let sentenceEnds: Set<Character> = [".", ":", "!", "?"]

    /// The files are paths inside the folder.
    public init(folder: String, files: [String]) {
        self.folder = folder
        self.files = Set(files)
        self.pathsByName = Dictionary(grouping: files) { FileTree.name(of: $0) }
    }

    /// The names follow from the files, so there is no need to compare those too.
    public static func == (first: FileNames, second: FileNames) -> Bool {
        return first.folder == second.folder && first.files == second.files
    }

    // MARK: Finding links

    /// Finds the names of files between the other words of a sentence.
    public func links(in text: String) -> [Match] {
        var matches: [Match] = []
        let words = text.split { $0.isWhitespace || Self.separators.contains($0) }
        for var word in words {
            while let last = word.last, Self.sentenceEnds.contains(last) {
                word.removeLast()
            }
            // A word such as "build" can be the name of a file, but in a sentence it rarely means one.
            let looksLikeFile = word.contains(".") || word.contains("/")
            if looksLikeFile, let link = link(for: String(word)) {
                matches.append(Match(range: word.startIndex..<word.endIndex, link: link))
            }
        }
        return matches
    }

    /// The file that this text is the name of. Nil when there is no such file.
    public func link(for text: String) -> FileLink? {
        if text.isEmpty || text.count > Self.maxCharacters {
            return nil
        }
        // The name itself can look like it ends with a line number, so the whole text goes first.
        if let paths = findPaths(text) {
            return FileLink(paths: paths)
        }
        guard let (name, lines) = Self.splitLines(from: text), let paths = findPaths(name) else {
            return nil
        }
        return FileLink(paths: paths, lines: lines)
    }

    /// The file that a link in a message goes to. Nil for links to websites.
    public func link(for address: URL) -> FileLink? {
        var text = address.absoluteString
        if text.hasPrefix("file://") {
            text.removeFirst("file://".count)
        }
        return link(for: text.removingPercentEncoding ?? text)
    }

    // MARK: Finding files

    private func findPaths(_ name: String) -> [String]? {
        let path = pathInFolder(name)
        if path.isEmpty || path.hasSuffix("/") || path.components(separatedBy: "/").contains("..") {
            return nil
        }
        // Files that git ignores are not in the list, but they can still be opened.
        if files.contains(path) || isFileOnDisk(path) {
            return [path]
        }
        // Agents often write only the last part of a path.
        let sameName = pathsByName[FileTree.name(of: path)] ?? []
        let matches = sameName.filter { $0.hasSuffix("/" + path) }
        return matches.isEmpty ? nil : matches
    }

    /// Example: "./src/app.ts" becomes "src/app.ts". A path outside the folder stays a full path.
    private func pathInFolder(_ name: String) -> String {
        var path = name
        if path.hasPrefix("~/") {
            path = NSHomeDirectory() + path.dropFirst(1)
        }
        if path.hasPrefix("./") {
            path.removeFirst("./".count)
        }
        if path.hasPrefix(folder + "/") {
            path.removeFirst(folder.count + 1)
        }
        return path
    }

    private func isFileOnDisk(_ path: String) -> Bool {
        let fullPath = path.hasPrefix("/") ? path : folder + "/" + path
        var isFolder: ObjCBool = false
        let exists = FileManager.default.fileExists(atPath: fullPath, isDirectory: &isFolder)
        return exists && !isFolder.boolValue
    }

    // MARK: Line numbers

    /// Splits "app.ts:12", "app.ts:12-20", "app.ts:12:5" and "app.ts#L12-L20" into the name and the lines.
    private static func splitLines(from text: String) -> (name: String, lines: ClosedRange<Int>)? {
        let withColon = #/(.+?):(\d+)(?:-(\d+)|:\d+)?/#
        let withHash = #/(.+?)#L(\d+)(?:-L?(\d+))?/#
        guard let match = text.wholeMatch(of: withColon) ?? text.wholeMatch(of: withHash) else {
            return nil
        }
        guard let first = Int(match.output.2), first > 0 else {
            return nil
        }
        var last = first
        if let lastText = match.output.3, let number = Int(lastText) {
            last = max(first, number)
        }
        return (String(match.output.1), first...last)
    }
}

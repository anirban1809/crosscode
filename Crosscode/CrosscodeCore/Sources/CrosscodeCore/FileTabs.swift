import Foundation

/// The files that are open next to each other. One of them is on screen.
public struct FileTabs: Equatable, Sendable {
    /// In the order that the user opened them.
    public private(set) var paths: [String] = []
    /// Nil only when no file is open.
    public private(set) var selectedPath: String?

    public init() {}

    /// Goes to the tab of this file. Adds a tab when the file does not have one yet.
    public mutating func open(_ path: String) {
        if !paths.contains(path) {
            paths.append(path)
        }
        selectedPath = path
    }

    /// After closing the tab on screen, the tab to its right is next, or else the one to its left.
    public mutating func close(_ path: String) {
        guard let index = paths.firstIndex(of: path) else {
            return
        }
        paths.remove(at: index)
        if path != selectedPath {
            return
        }
        if paths.isEmpty {
            selectedPath = nil
        } else {
            let lastIndex = paths.count - 1
            selectedPath = paths[min(index, lastIndex)]
        }
    }

    public mutating func closeOthers(_ path: String) {
        if paths.contains(path) {
            paths = [path]
            selectedPath = path
        }
    }

    /// After the last tab comes the first one again.
    public var nextPath: String? {
        return path(atDistance: 1)
    }

    /// Before the first tab comes the last one.
    public var previousPath: String? {
        return path(atDistance: -1)
    }

    private func path(atDistance distance: Int) -> String? {
        guard let selectedPath, let index = paths.firstIndex(of: selectedPath) else {
            return nil
        }
        // Adding the count keeps the number above zero when going left from the first tab.
        let newIndex = (index + distance + paths.count) % paths.count
        return paths[newIndex]
    }

    /// True when another tab has a file with the same name, such as "index.ts" in two folders.
    public func sharesItsName(_ path: String) -> Bool {
        let name = FileTree.name(of: path)
        return paths.contains { $0 != path && FileTree.name(of: $0) == name }
    }
}

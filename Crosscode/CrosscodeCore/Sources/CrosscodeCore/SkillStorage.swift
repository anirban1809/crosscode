import Foundation

/// Creates, saves and deletes skills.
///
/// A new skill is for all agents. It is stored once, in the folder ".agents/skills" that several agents
/// already share. The agents that do not read that folder get a link to it in their own folder:
///
///     ~/.agents/skills/release-notes
///     ~/.claude/skills/release-notes -> ~/.agents/skills/release-notes
public struct SkillStorage: Sendable {
    /// What deleting a skill does, so the app can tell the user before.
    public struct Deletion: Equatable, Sendable {
        /// The folder of the skill, or its file when it has no folder of its own.
        public var item: String
        /// The skill itself is somewhere else, and stays there.
        public var isLink: Bool
        /// The files in the folder besides the one with the instructions.
        public var otherFileCount: Int
    }

    private static let fileName = "SKILL.md"
    private static let sharedPath = ".agents/skills"
    private let projectFolders: [URL]
    private let homeFolder: URL

    public init(projectFolder: String, homeFolder: String = NSHomeDirectory()) {
        projectFolders = SkillFinder.foldersUpToProjectRoot(from: URL(fileURLWithPath: projectFolder))
        self.homeFolder = URL(fileURLWithPath: homeFolder)
    }

    // MARK: Folders

    /// Where new skills go. `origin` is either personal or project.
    public func sharedFolder(for origin: Skill.Origin) -> String {
        return topFolder(for: origin).appendingPathComponent(SkillStorage.sharedPath).path
    }

    private func topFolder(for origin: Skill.Origin) -> URL {
        return origin == .project ? projectFolders[projectFolders.count - 1] : homeFolder
    }

    /// True when the skill is in the folder for all agents.
    public func isShared(_ skill: Skill) -> Bool {
        return sharedItem(of: skill) != nil
    }

    private func sharedItem(of skill: Skill) -> URL? {
        guard let file = SkillStorage.realFile(of: skill) else {
            return nil
        }
        for topFolder in [homeFolder] + projectFolders {
            let sharedFolder = topFolder.appendingPathComponent(SkillStorage.sharedPath)
            for item in SkillFinder.subfolders(of: sharedFolder) where !isLink(item) {
                if realPath(item.appendingPathComponent(SkillStorage.fileName)) == file {
                    return item
                }
            }
        }
        return nil
    }

    /// The links to a shared skill in the folders of the agents.
    private func links(to sharedItem: URL) -> [URL] {
        var links: [URL] = []
        for harness in HarnessKind.allCases {
            for folder in folders(of: harness, origin: .personal) + folders(of: harness, origin: .project) {
                for item in SkillFinder.subfolders(of: folder) where isLink(item) && !links.contains(item) {
                    if realPath(item) == realPath(sharedItem) {
                        links.append(item)
                    }
                }
            }
        }
        return links
    }

    private func isLink(_ item: URL) -> Bool {
        return (try? FileManager.default.destinationOfSymbolicLink(atPath: item.path)) != nil
    }

    /// Where the agent reads skills from, inside the home folder and inside a project.
    /// The first folder is for links to shared skills.
    static func skillPaths(of harness: HarnessKind) -> (personal: [String], project: [String]) {
        let personalPaths: [String]
        let projectPaths: [String]
        switch harness {
        case .claudeCode, .openRouter:
            personalPaths = [".claude/skills", ".claude/commands"]
            projectPaths = personalPaths
        case .codex:
            personalPaths = [".codex/skills", ".agents/skills"]
            projectPaths = [".agents/skills", ".codex/skills"]
        case .antigravity:
            personalPaths = [".gemini/config/skills"]
            projectPaths = SkillFinder.antigravityFolderNames.map { $0 + "/skills" }
        case .openCode:
            personalPaths = [".config/opencode/skills", ".agents/skills", ".claude/skills"]
            projectPaths = [".opencode/skills", ".agents/skills", ".claude/skills"]
        case .grokBuild:
            personalPaths = [".grok/skills", ".agents/skills", ".claude/skills"]
            projectPaths = [".grok/skills", ".agents/skills", ".claude/skills"]
        case .museCode:
            personalPaths = [".config/muse/skills", ".agents/skills", ".claude/skills", ".codex/skills"]
            projectPaths = [".agents/skills", ".claude/skills", ".codex/skills"]
        case .kiro:
            personalPaths = [".kiro/skills", ".agents/skills"]
            projectPaths = personalPaths
        }
        return (personalPaths, projectPaths)
    }

    private func folders(of harness: HarnessKind, origin: Skill.Origin) -> [URL] {
        let (personalPaths, projectPaths) = SkillStorage.skillPaths(of: harness)
        switch origin {
        case .personal:
            return personalPaths.map { homeFolder.appendingPathComponent($0) }
        case .project:
            var folders: [URL] = []
            // The top folder of the project comes first, because new skills belong there.
            for projectFolder in projectFolders.reversed() {
                folders += projectPaths.map { projectFolder.appendingPathComponent($0) }
            }
            return folders
        case .plugin, .account, .other:
            return []
        }
    }

    /// The folder or file to delete or rename. Nil when the skill is not the user's own.
    ///
    /// The path of the file is not enough to know this. Codex tells where a link leads to, and
    /// deleting that would delete the original.
    private func item(of skill: Skill) -> URL? {
        guard let file = SkillStorage.realFile(of: skill) else {
            return nil
        }
        if let sharedItem = sharedItem(of: skill) {
            return sharedItem
        }
        let skillFolders = folders(of: skill.harness, origin: skill.origin)
        for folder in skillFolders {
            for item in SkillFinder.subfolders(of: folder) {
                let fileInItem = item.appendingPathComponent(SkillStorage.fileName)
                if realPath(item) == file || realPath(fileInItem) == file {
                    return item
                }
            }
        }

        // Codex also finds skills that are deeper, such as "skills/office/pdf".
        let isInSkillFolder = skillFolders.contains { file.hasPrefix(realPath($0) + "/") }
        if isInSkillFolder && URL(fileURLWithPath: file).lastPathComponent == SkillStorage.fileName {
            return URL(fileURLWithPath: file).deletingLastPathComponent()
        }
        return nil
    }

    private func realPath(_ url: URL) -> String {
        return url.resolvingSymlinksInPath().path
    }

    /// Where the file of the skill really is. Agents can write the path of the same file in different ways,
    /// so compare this one. Nil when the file is not known.
    public static func realFile(of skill: Skill) -> String? {
        guard let file = skill.file else {
            return nil
        }
        return URL(fileURLWithPath: file).resolvingSymlinksInPath().path
    }

    // MARK: Creating

    /// Makes a skill for all of these agents. Returns how each of them has it.
    /// `source` is the skill that the new one is a copy of. Its other files are copied too.
    public func create(
        _ text: SkillText, for harnesses: [HarnessKind], origin: Skill.Origin, copying source: Skill? = nil
    ) throws -> [Skill] {
        var newText = text
        newText.tidy(before: nil)
        if let problem = newText.problem(before: nil) {
            throw CrosscodeError(problem)
        }
        let parent = URL(fileURLWithPath: sharedFolder(for: origin))
        let folder = parent.appendingPathComponent(newText.name)
        try checkIsFree(folder)
        // Another skill with this name in the folder of an agent would hide the new one there.
        for harness in harnesses {
            for agentFolder in folders(of: harness, origin: origin) {
                try checkIsFree(agentFolder.appendingPathComponent(newText.name))
            }
        }

        let files = FileManager.default
        try files.createDirectory(at: parent, withIntermediateDirectories: true)
        let file = folder.appendingPathComponent(SkillStorage.fileName)
        do {
            if let sourceFolder = folderToCopy(of: source) {
                try files.copyItem(at: sourceFolder, to: folder)
            } else {
                try files.createDirectory(at: folder, withIntermediateDirectories: false)
            }
            try Data(newText.wholeFile.utf8).write(to: file, options: .atomic)
            for harness in harnesses {
                try addLink(to: folder, for: harness, origin: origin)
            }
        } catch {
            // Half a skill would be in the way when the user tries again.
            for link in links(to: folder) {
                try? files.removeItem(at: link)
            }
            try? files.removeItem(at: folder)
            throw error
        }
        return harnesses.map { harness in
            Skill(name: newText.name, details: newText.details, origin: origin, harness: harness, file: file.path)
        }
    }

    private func addLink(to sharedItem: URL, for harness: HarnessKind, origin: Skill.Origin) throws {
        let agentFolders = folders(of: harness, origin: origin)
        // Some people link the whole folder of an agent to the shared one.
        let sharedFolder = realPath(sharedItem.deletingLastPathComponent())
        let readsSharedFolder = agentFolders.contains { realPath($0) == sharedFolder }
        if readsSharedFolder {
            return
        }
        try FileManager.default.createDirectory(at: agentFolders[0], withIntermediateDirectories: true)
        let link = agentFolders[0].appendingPathComponent(sharedItem.lastPathComponent)
        try makeLink(link, to: sharedItem, origin: origin)
    }

    private func makeLink(_ link: URL, to sharedItem: URL, origin: Skill.Origin) throws {
        var destination = sharedItem.path
        if origin == .project {
            // Other people have the project in another place, so the link starts from its own folder.
            // An agent's folder in a project, such as ".claude/skills", is always two levels deep.
            let shortDestination = "../../\(SkillStorage.sharedPath)/\(sharedItem.lastPathComponent)"
            let result = link.deletingLastPathComponent().resolvingSymlinksInPath().appendingPathComponent(shortDestination)
            if realPath(result.standardizedFileURL) == realPath(sharedItem) {
                destination = shortDestination
            }
        }
        try FileManager.default.createSymbolicLink(atPath: link.path, withDestinationPath: destination)
    }

    /// Nil when the skill is only one file.
    private func folderToCopy(of source: Skill?) -> URL? {
        guard let path = source?.file else {
            return nil
        }
        // Copying a link would give a second link to the same skill.
        let file = URL(fileURLWithPath: path).resolvingSymlinksInPath()
        let folder = file.deletingLastPathComponent()
        if file.lastPathComponent != SkillStorage.fileName || folder.lastPathComponent == "skills" {
            return nil
        }
        return folder
    }

    private func checkIsFree(_ item: URL) throws {
        if FileManager.default.fileExists(atPath: item.path) {
            throw CrosscodeError("There is already a skill called \"\(item.lastPathComponent)\" here. Choose another name.")
        }
    }

    // MARK: Saving

    /// Gives the folder the new name too, when the user changed the name of the skill.
    public func save(_ document: inout SkillDocument, replacesOtherVersion: Bool = false) throws {
        let textBefore = document.savedText
        document.text.tidy(before: textBefore)
        if let problem = document.text.problem(before: textBefore) {
            throw CrosscodeError(problem)
        }

        let newName = document.text.name
        let oldItem = item(of: document.skill)
        let sharedItem = sharedItem(of: document.skill)
        var newItem: URL?
        var oldLinks: [URL] = []
        // A folder with another name than its skill was named like that for a reason.
        if let oldItem, newName != textBefore.name, oldItem.lastPathComponent == textBefore.name {
            let renamedItem = oldItem.deletingLastPathComponent().appendingPathComponent(newName)
            // Most Macs see "Notes" and "notes" as the same folder.
            if newName.lowercased() != textBefore.name.lowercased() {
                try checkIsFree(renamedItem)
            }
            newItem = renamedItem
            if let sharedItem {
                oldLinks = links(to: sharedItem).filter { $0.lastPathComponent == textBefore.name }
            }
        }

        try document.write(replacesOtherVersion: replacesOtherVersion)
        if oldItem != nil && newName != textBefore.name {
            document.skill.name = newName
        }
        document.skill.details = document.text.details
        if let oldItem, let newItem {
            try FileManager.default.moveItem(at: oldItem, to: newItem)
            for oldLink in oldLinks {
                try FileManager.default.removeItem(at: oldLink)
                let newLink = oldLink.deletingLastPathComponent().appendingPathComponent(newName)
                // Another skill can have this name there. That one stays.
                if !FileManager.default.fileExists(atPath: newLink.path) {
                    try makeLink(newLink, to: newItem, origin: document.skill.origin)
                }
            }
            document.file = newItem.appendingPathComponent(SkillStorage.fileName).path
            document.skill.file = document.file
        }
    }

    // MARK: Deleting

    /// Nil when the skill is not the user's own, so only its plugin or account can remove it.
    public func deletion(of skill: Skill) -> Deletion? {
        guard let item = item(of: skill) else {
            return nil
        }
        let isLink = isLink(item)
        var otherFileCount = 0
        if !isLink, let files = FileManager.default.enumerator(at: item, includingPropertiesForKeys: [.isRegularFileKey]) {
            for case let file as URL in files {
                let isFile = try? file.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile
                if isFile == true && realPath(file) != realPath(URL(fileURLWithPath: skill.file ?? "")) {
                    otherFileCount += 1
                }
            }
        }
        return Deletion(item: item.path, isLink: isLink, otherFileCount: otherFileCount)
    }

    /// Moves the skill to the Trash, so the user can still get it back. Returns its place there.
    @discardableResult
    public func delete(_ skill: Skill) throws -> URL? {
        guard let item = item(of: skill) else {
            throw CrosscodeError("Crosscode can only delete your own skills.")
        }
        // Without the skill, its links lead nowhere. They can't be found any more once it is gone.
        let oldLinks = isShared(skill) ? links(to: item) : []
        var placeInTrash: NSURL?
        try FileManager.default.trashItem(at: item, resultingItemURL: &placeInTrash)
        for link in oldLinks {
            try FileManager.default.removeItem(at: link)
        }
        return placeInTrash as URL?
    }
}

import Foundation

/// Finds the files of Claude Code's skills. Claude Code only tells their names.
struct ClaudeSkillFiles {
    private let projectFolders: [URL]
    private let claudeFolder: URL

    init(projectFolder: String, homeFolder: String) {
        projectFolders = SkillFinder.foldersUpToProjectRoot(from: URL(fileURLWithPath: projectFolder))
        claudeFolder = URL(fileURLWithPath: homeFolder).appendingPathComponent(".claude")
    }

    /// Nil when the file is in a place that Crosscode does not know.
    func find(name: String, origin: Skill.Origin) -> String? {
        // "tools:pdf" is the skill "pdf" of the plugin "tools".
        let nameParts = name.components(separatedBy: ":")
        let skillName = nameParts[nameParts.count - 1]
        let pluginName = nameParts.count > 1 ? nameParts[0] : nil

        var candidates: [URL] = []
        switch origin {
        case .personal:
            candidates = files(of: skillName, in: claudeFolder)
        case .project:
            for folder in projectFolders {
                candidates += files(of: skillName, in: folder.appendingPathComponent(".claude"))
            }
        case .plugin:
            for plugin in pluginFolders(named: pluginName) {
                candidates += files(of: skillName, in: plugin)
            }
        case .account:
            for account in SkillFinder.subfolders(of: claudeFolder.appendingPathComponent("plugins/synced")) {
                if let pluginName {
                    candidates += files(of: skillName, in: account.appendingPathComponent(pluginName))
                }
            }
            for account in SkillFinder.subfolders(of: claudeFolder.appendingPathComponent("skills/synced")) {
                candidates.append(account.appendingPathComponent(skillName).appendingPathComponent("SKILL.md"))
            }
        case .other:
            break
        }
        return candidates.first { FileManager.default.fileExists(atPath: $0.path) }?.path
    }

    /// The second place is for commands, an older kind of skill with only one file.
    private func files(of skillName: String, in folder: URL) -> [URL] {
        let usualFiles = [
            folder.appendingPathComponent("skills/\(skillName)/SKILL.md"),
            folder.appendingPathComponent("commands/\(skillName).md")
        ]
        // The folder "notes" can have a skill that is called "release-notes" in its file.
        // Reading all files takes longer, so this only happens when it is needed.
        if usualFiles.contains(where: { FileManager.default.fileExists(atPath: $0.path) }) {
            return usualFiles
        }
        let allFiles = SkillFinder.subfolders(of: folder.appendingPathComponent("skills")).map {
            return $0.appendingPathComponent("SKILL.md")
        }
        return allFiles.filter { file in
            // Not every folder in there is a skill.
            let text = (try? String(contentsOf: file, encoding: .utf8)) ?? ""
            return SkillText(text).name == skillName
        }
    }

    /// Reads where the installed plugins are. Their names look like "tools@marketplace".
    private func pluginFolders(named pluginName: String?) -> [URL] {
        let file = claudeFolder.appendingPathComponent("plugins/installed_plugins.json")
        // Without plugins, there is no such file.
        let text = (try? String(contentsOf: file, encoding: .utf8)) ?? ""
        let plugins = readJSONObject(text)?["plugins"] as? [String: Any] ?? [:]

        var folders: [URL] = []
        for (fullName, value) in plugins {
            let name = fullName.components(separatedBy: "@")[0]
            if let pluginName, name != pluginName {
                continue
            }
            for installation in value as? [[String: Any]] ?? [] {
                if let path = installation["installPath"] as? String {
                    folders.append(URL(fileURLWithPath: path))
                }
            }
        }
        return folders.sorted { $0.path < $1.path }
    }
}

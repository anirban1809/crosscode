import Foundation

/// Instructions for a certain kind of work, which an agent reads when it needs them.
public struct Skill: Identifiable, Equatable, Sendable {
    public enum Origin: String, Sendable {
        case personal = "Personal"
        case project = "Project"
        case plugin = "Agent plugin"
        /// Comes from the user's account on claude.ai.
        case account = "claude.ai"
        case other = "Other"
    }

    /// The skill of a plugin has the plugin's name in front, such as "tools:pdf".
    public var name: String
    public var details: String
    public var origin: Origin
    /// The agent that has this skill.
    public var harness: HarnessKind
    /// The path of the file with the instructions. Nil when Crosscode could not find it.
    public var file: String?

    public var id: String { return [harness.rawValue, origin.rawValue, name].joined(separator: "/") }

    /// The name without the plugin.
    public var shortName: String {
        let parts = name.components(separatedBy: ":")
        return parts[parts.count - 1]
    }

    /// Example: "/grill-me"
    public var typedText: String { return "/" + shortName }

    public init(name: String, details: String, origin: Origin, harness: HarnessKind, file: String? = nil) {
        self.name = name
        self.details = details
        self.origin = origin
        self.harness = harness
        self.file = file
    }
}

/// Finds the skills that the user added to an agent. Skills that come with the agent itself are left out.
/// None of this uses up the user's plan.
public enum SkillFinder {
    private static let secondsToWait = 20.0

    /// `folder` is where the agent would work. A project can have skills of its own.
    public static func find(for kind: HarnessKind, folder: String) async throws -> [Skill] {
        guard let program = ToolFinder.shared.path(of: kind.commandName) else {
            throw CrosscodeError("\(kind.name) is not installed.")
        }
        var skills: [Skill]
        switch kind {
        case .claudeCode, .openRouter:
            skills = try await askClaudeCode(program: program, folder: folder)
        case .codex:
            skills = try await askCodex(program: program, folder: folder)
        case .antigravity:
            // Asking the program would add an empty conversation to the user's history.
            skills = readAntigravitySkills(projectFolder: folder, homeFolder: NSHomeDirectory())
        case .openCode, .grokBuild, .museCode, .kiro:
            skills = readSkillFolders(of: kind, projectFolder: folder, homeFolder: NSHomeDirectory())
        }
        skills.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        return skills
    }

    /// Starts the program, sends the messages, and returns the first line that is an answer.
    private static func ask(
        _ kind: HarnessKind, _ request: CommandRequest, messages: [String],
        isAnswer: @escaping @Sendable ([String: Any]) -> Bool
    ) async throws -> String {
        let answer = ReplyBuilder()
        try await CommandRunner.converse(request, messages: messages, timeoutSeconds: secondsToWait) { line in
            guard let message = readJSONObject(line), isAnswer(message) else {
                return false
            }
            answer.answer = Data(line.utf8)
            return true
        }
        guard let data = answer.answer else {
            throw CrosscodeError("Did not list its skills. Run \"\(kind.commandName)\" in Terminal to check it.")
        }
        return String(decoding: data, as: UTF8.self)
    }

    // MARK: Claude Code

    private static func askClaudeCode(program: String, folder: String) async throws -> [Skill] {
        // The last option keeps it from starting the tool servers of the project, which can be slow.
        let arguments = HarnessChecker.claudeArguments + ["--strict-mcp-config"]
        let request = CommandRequest(program: program, arguments: arguments, folder: folder)
        let line = try await ask(.claudeCode, request, messages: [HarnessChecker.claudeGreeting]) { message in
            return message["type"] as? String == "control_response"
        }
        let files = ClaudeSkillFiles(projectFolder: folder, homeFolder: NSHomeDirectory())
        return readClaudeSkills(line, files: files)
    }

    /// Claude Code lists skills and its built-in commands together.
    static func readClaudeSkills(_ line: String, files: ClaudeSkillFiles) -> [Skill] {
        let outer = readJSONObject(line)?["response"] as? [String: Any]
        let inner = outer?["response"] as? [String: Any]
        let entries = inner?["commands"] as? [[String: Any]] ?? []

        var skills: [Skill] = []
        for entry in entries {
            let isBuiltIn = entry["builtin"] as? Bool ?? false
            guard !isBuiltIn, let name = entry["name"] as? String, let source = entry["source"] as? String else {
                continue
            }
            var details = entry["description"] as? String ?? ""
            // Such as " (user)". The list shows the origin in its own place.
            if let ending = entry["descriptionEnding"] as? String, details.hasSuffix(ending) {
                details = String(details.dropLast(ending.count))
            }
            let origin = claudeOrigin(source)
            let file = files.find(name: name, origin: origin)
            skills.append(Skill(name: name, details: details, origin: origin, harness: .claudeCode, file: file))
        }
        return skills
    }

    private static func claudeOrigin(_ source: String) -> Skill.Origin {
        switch source {
        case "user": return .personal
        case "project", "local": return .project
        case "plugin": return .plugin
        case "synced": return .account
        default: return .other
        }
    }

    // MARK: Codex

    private static func askCodex(program: String, folder: String) async throws -> [Skill] {
        let request = CommandRequest(program: program, arguments: ["app-server"], folder: folder)
        let skillListID = 2
        let question: [String: Any] = ["id": skillListID, "method": "skills/list", "params": ["cwds": [folder]]]
        let questionLine = String(decoding: try JSONSerialization.data(withJSONObject: question), as: UTF8.self)
        let messages = HarnessChecker.codexGreeting + [questionLine]
        let line = try await ask(.codex, request, messages: messages) { message in
            return message["id"] as? Int == skillListID
        }
        if let error = readJSONObject(line)?["error"] as? [String: Any] {
            throw CrosscodeError(error["message"] as? String ?? "Codex did not list its skills.")
        }
        return readCodexSkills(line)
    }

    static func readCodexSkills(_ line: String) -> [Skill] {
        let result = readJSONObject(line)?["result"] as? [String: Any]
        let folders = result?["data"] as? [[String: Any]] ?? []

        var skills: [Skill] = []
        for folder in folders {
            for entry in folder["skills"] as? [[String: Any]] ?? [] {
                let isEnabled = entry["enabled"] as? Bool ?? true
                let scope = entry["scope"] as? String ?? ""
                let comesWithCodex = scope == "system"
                guard isEnabled, !comesWithCodex, let name = entry["name"] as? String else {
                    continue
                }
                let path = entry["path"] as? String
                let details = entry["description"] as? String ?? ""
                let origin = codexOrigin(scope: scope, path: path ?? "")
                skills.append(Skill(name: name, details: details, origin: origin, harness: .codex, file: path))
            }
        }
        return skills
    }

    /// Codex counts the skills of plugins as the user's own. Only their place tells them apart.
    private static func codexOrigin(scope: String, path: String) -> Skill.Origin {
        if path.contains("/.codex/plugins/") {
            return .plugin
        }
        switch scope {
        case "user": return .personal
        case "repo": return .project
        default: return .other
        }
    }

    // MARK: Antigravity

    /// Antigravity accepts all of these names for its folder in a project.
    static let antigravityFolderNames = [".agents", ".agent", "_agents", "_agent"]

    /// Reads the folders that Antigravity's own guide names. When two skills have the same name,
    /// Antigravity uses the one that is closest to where it works, so that one comes first here.
    static func readAntigravitySkills(projectFolder: String, homeFolder: String) -> [Skill] {
        var found: [Skill] = []
        for folder in foldersUpToProjectRoot(from: URL(fileURLWithPath: projectFolder)) {
            for name in antigravityFolderNames {
                found += readSkills(inSettingsFolder: folder.appendingPathComponent(name), origin: .project)
            }
        }
        let personalFolder = URL(fileURLWithPath: homeFolder).appendingPathComponent(".gemini/config")
        found += readSkills(inSettingsFolder: personalFolder, origin: .personal)
        return keepFirstOfEachName(found)
    }

    private static func keepFirstOfEachName(_ found: [Skill]) -> [Skill] {
        var skills: [Skill] = []
        for skill in found where !skills.contains(where: { $0.name == skill.name }) {
            skills.append(skill)
        }
        return skills
    }

    // MARK: Other agents

    /// Reads the folders that the agent's own guide names. Leaves out the skills of plugins.
    /// The folder that is closest to where the agent works comes first, because the agent prefers it too.
    static func readSkillFolders(of kind: HarnessKind, projectFolder: String, homeFolder: String) -> [Skill] {
        let paths = SkillStorage.skillPaths(of: kind)
        var found: [Skill] = []
        for folder in foldersUpToProjectRoot(from: URL(fileURLWithPath: projectFolder)) {
            for path in paths.project {
                found += readSkills(in: folder.appendingPathComponent(path), origin: .project, harness: kind)
            }
        }
        for path in paths.personal {
            let folder = URL(fileURLWithPath: homeFolder).appendingPathComponent(path)
            found += readSkills(in: folder, origin: .personal, harness: kind)
        }
        return keepFirstOfEachName(found)
    }

    /// The folder itself and the ones above it, up to the one with the git data.
    /// Without git, only the folder itself.
    static func foldersUpToProjectRoot(from start: URL) -> [URL] {
        var folders: [URL] = []
        var folder = start.standardizedFileURL
        while folder.path != "/" {
            folders.append(folder)
            if FileManager.default.fileExists(atPath: folder.appendingPathComponent(".git").path) {
                return folders
            }
            folder = folder.deletingLastPathComponent()
        }
        return [start]
    }

    private static func readSkills(inSettingsFolder folder: URL, origin: Skill.Origin) -> [Skill] {
        var skills = readSkills(in: folder.appendingPathComponent("skills"), origin: origin)
        let turnedOffPlugins = readTurnedOffPlugins(folder.appendingPathComponent("config.json"))
        for plugin in subfolders(of: folder.appendingPathComponent("plugins"))
        where !turnedOffPlugins.contains(plugin.lastPathComponent) {
            skills += readSkills(in: plugin.appendingPathComponent("skills"), origin: .plugin)
        }
        return skills
    }

    /// Reads lines such as {"plugins": {"swarm": {"enabled": false}}}
    private static func readTurnedOffPlugins(_ file: URL) -> [String] {
        // Most folders have no such file. All plugins are then on.
        let text = (try? String(contentsOf: file, encoding: .utf8)) ?? ""
        let plugins = readJSONObject(text)?["plugins"] as? [String: Any] ?? [:]
        var names: [String] = []
        for (name, value) in plugins {
            let settings = value as? [String: Any]
            if settings?["enabled"] as? Bool == false {
                names.append(name)
            }
        }
        return names
    }

    private static func readSkills(
        in folder: URL, origin: Skill.Origin, harness: HarnessKind = .antigravity
    ) -> [Skill] {
        var skills: [Skill] = []
        for skillFolder in subfolders(of: folder) {
            let file = skillFolder.appendingPathComponent("SKILL.md")
            guard let text = try? String(contentsOf: file, encoding: .utf8) else {
                // A folder without this file is not a skill.
                continue
            }
            let fields = SkillFile.fields(in: text)
            let name = fields["name"] ?? skillFolder.lastPathComponent
            skills.append(Skill(
                name: name, details: fields["description"] ?? "", origin: origin, harness: harness,
                file: file.path))
        }
        return skills
    }

    static func subfolders(of folder: URL) -> [URL] {
        // Most of the folders that an agent looks in do not exist.
        let entries = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        let visibleEntries = entries.filter { !$0.lastPathComponent.hasPrefix(".") }
        return visibleEntries.sorted { $0.path < $1.path }
    }
}

import Foundation

/// Tells the user's shell about the tools that Crosscode installed, so that they also work
/// in Terminal and in the scripts of agents.
///
/// Crosscode keeps the details in a file of its own. The user's settings only get one line
/// that reads it, and that line never has to change.
public struct TerminalSettings: Sendable {
    public static let standard = TerminalSettings(
        home: NSHomeDirectory(), ownFolder: DeveloperTool.ownFolder,
        shell: ProcessInfo.processInfo.environment["SHELL"] ?? "/bin/zsh")

    let home: String
    let ownFolder: String
    let shell: String

    private var ownFile: String { return ownFolder + "/terminal-settings.sh" }
    private var shellName: String { return (shell as NSString).lastPathComponent }

    /// The file of the user that gets changed. Nil for a shell that Crosscode does not know.
    public var changedFile: String? {
        switch shellName {
        case "zsh":
            return home + "/.zprofile"
        case "bash":
            // Bash only reads the first one that exists. A new one would hide the others.
            let names = [".bash_profile", ".bash_login", ".profile"]
            let existingName = names.first { FileManager.default.fileExists(atPath: home + "/" + $0) }
            return home + "/" + (existingName ?? names[0])
        case "fish":
            // Fish reads every file in this folder, so this one belongs to Crosscode alone.
            return home + "/.config/fish/conf.d/crosscode.fish"
        default:
            return nil
        }
    }

    /// Writes the settings of all these tools. The ones from before go away.
    func save(_ setups: [DeveloperTool.Setup]) throws {
        guard let changedFile else {
            // Crosscode and its agents still find the tools.
            return
        }
        try makeFolder(for: changedFile)
        if shellName == "fish" {
            try makeFishText(setups).write(toFile: changedFile, atomically: true, encoding: .utf8)
            return
        }
        try makeFolder(for: ownFile)
        try makeText(setups).write(toFile: ownFile, atomically: true, encoding: .utf8)
        try addLine(to: changedFile)
    }

    private func makeFolder(for file: String) throws {
        let folder = (file as NSString).deletingLastPathComponent
        try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
    }

    private func addLine(to file: String) throws {
        let quotedFile = ShellText.quote(ownFile)
        let line = "if [ -f \(quotedFile) ]; then . \(quotedFile); fi"
        if !FileManager.default.fileExists(atPath: file) {
            try Data().write(to: URL(fileURLWithPath: file))
        }
        // This adds to the file instead of replacing it, because it can be a link to another place.
        let settings = try FileHandle(forUpdating: URL(fileURLWithPath: file))
        defer { try? settings.close() }
        let text = String(decoding: try settings.readToEnd() ?? Data(), as: UTF8.self)
        if text.components(separatedBy: "\n").contains(line) {
            return
        }
        let start = text.isEmpty || text.hasSuffix("\n") ? "" : "\n"
        let comment = "# Added by Crosscode, for the languages that it installed."
        try settings.write(contentsOf: Data("\(start)\n\(comment)\n\(line)\n".utf8))
    }

    private static let ownFileComment = "# Crosscode writes this file, for the languages that it installed."

    private func makeText(_ setups: [DeveloperTool.Setup]) -> String {
        var lines = [Self.ownFileComment]
        for setup in setups {
            for (name, value) in setup.variables.sorted(by: { $0.key < $1.key }) {
                lines.append("export \(name)=\(ShellText.quote(value))")
            }
            if !setup.searchFolders.isEmpty {
                let folders = setup.searchFolders.map { ShellText.quote($0) }.joined(separator: ":")
                lines.append("export PATH=\(folders):\"$PATH\"")
            }
        }
        return lines.joined(separator: "\n") + "\n"
    }

    private func makeFishText(_ setups: [DeveloperTool.Setup]) -> String {
        var lines = [Self.ownFileComment]
        for setup in setups {
            for (name, value) in setup.variables.sorted(by: { $0.key < $1.key }) {
                lines.append("set -gx \(name) \(ShellText.quote(value))")
            }
            if !setup.searchFolders.isEmpty {
                let folders = setup.searchFolders.map { ShellText.quote($0) }.joined(separator: " ")
                lines.append("set -gx PATH \(folders) $PATH")
            }
        }
        return lines.joined(separator: "\n") + "\n"
    }
}

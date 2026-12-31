import Foundation

/// Finds command line programs.
///
/// An app opened from the Finder does not get the search path from the user's
/// terminal settings, so tools like `claude` and `go` would seem to be missing.
/// This asks the user's shell for its path and remembers it, until something new was installed.
public final class ToolFinder: @unchecked Sendable {
    public static let shared = ToolFinder()

    private struct Findings {
        var folders: [String]
        var environment: [String: String]
    }

    private let lock = NSLock()
    private var findings: Findings

    private static let pathMarker = "CROSSCODE_PATH="

    private init() {
        findings = ToolFinder.look()
    }

    /// The variables that every program gets.
    public var environment: [String: String] { return lock.withLock { findings.environment } }

    /// Reads the search path again. Call this after something was installed. It can take some seconds.
    public func refresh() async {
        await withCheckedContinuation { continuation in
            DispatchQueue.global().async {
                let newFindings = ToolFinder.look()
                self.lock.withLock { self.findings = newFindings }
                continuation.resume()
            }
        }
    }

    private static func look() -> Findings {
        var foldersToSearch = askShellForFolders()
        // Crosscode's own tools also have to work when the shell does not know about them.
        let setups = DeveloperTool.currentSetups()
        let currentPath = ProcessInfo.processInfo.environment["PATH"] ?? ""
        let home = NSHomeDirectory()
        let commonFolders = [
            home + "/.local/bin", home + "/.opencode/bin", home + "/.cargo/bin", home + "/.dotnet",
            "/opt/homebrew/bin", "/usr/local/bin", "/usr/local/go/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"
        ]
        for folder in setups.flatMap(\.searchFolders) + currentPath.components(separatedBy: ":") + commonFolders {
            if !folder.isEmpty && !foldersToSearch.contains(folder) {
                foldersToSearch.append(folder)
            }
        }

        var newEnvironment = ProcessInfo.processInfo.environment
        for (name, value) in setups.flatMap(\.variables) where newEnvironment[name] == nil {
            newEnvironment[name] = value
        }
        newEnvironment["PATH"] = foldersToSearch.joined(separator: ":")
        // Never let git wait for a password that nobody can type.
        newEnvironment["GIT_TERMINAL_PROMPT"] = "0"
        // These tell Claude Code it is running inside another Claude Code session.
        newEnvironment.removeValue(forKey: "CLAUDECODE")
        newEnvironment.removeValue(forKey: "CLAUDE_CODE_ENTRYPOINT")
        return Findings(folders: foldersToSearch, environment: newEnvironment)
    }

    public func path(of program: String) -> String? {
        let folders = lock.withLock { findings.folders }
        for folder in folders {
            let candidate = folder + "/" + program
            if FileManager.default.isExecutableFile(atPath: candidate) {
                return candidate
            }
        }
        return nil
    }

    private static func askShellForFolders() -> [String] {
        let shell = ProcessInfo.processInfo.environment["SHELL"] ?? "/bin/zsh"
        let process = Process()
        process.executableURL = URL(fileURLWithPath: shell)
        process.arguments = ["-l", "-i", "-c", "echo \(pathMarker)$PATH"]
        process.standardInput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        let outputPipe = Pipe()
        process.standardOutput = outputPipe

        do {
            try process.run()
        } catch {
            // The common folders are searched anyway, so this is not fatal.
            return []
        }

        // A slow or broken shell setup must not stop the app from opening.
        let secondsBeforeGivingUp = 5.0
        DispatchQueue.global().asyncAfter(deadline: .now() + secondsBeforeGivingUp) {
            if process.isRunning {
                process.terminate()
            }
        }

        let data = outputPipe.fileHandleForReading.readDataToEndOfFile()
        let lines = String(decoding: data, as: UTF8.self).components(separatedBy: "\n")
        for line in lines where line.hasPrefix(pathMarker) {
            let path = String(line.dropFirst(pathMarker.count))
            return path.components(separatedBy: ":").filter { !$0.isEmpty }
        }
        return []
    }
}

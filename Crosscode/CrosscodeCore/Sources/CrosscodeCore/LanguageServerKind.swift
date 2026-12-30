import Foundation

/// A program that understands one or more programming languages. It finds mistakes,
/// suggests names and knows where things are defined. Editors talk to all of them in
/// the same way, called the Language Server Protocol.
public struct LanguageServerKind: Equatable, Sendable {
    /// One way to start the server.
    public struct Command: Equatable, Sendable {
        public var program: String
        public var arguments: [String] = []
    }

    /// How to get the server.
    public struct Installation: Equatable, Sendable {
        public var command: String
        public var instructionsPage: URL
        public var neededProgram: NeededProgram
        /// Apple's command ends right away, and macOS then installs the tools in a window of its own.
        public var finishesInAnotherWindow = false
        /// A Rust project can ask for its own version of Rust, and the server has to be added to that
        /// version. Other commands stay out of the project, because npm would follow the settings it
        /// finds there, and those can make it download from somewhere else.
        public var runsInProject = false
    }

    /// A program that has to be on this Mac before the install command can work.
    public struct NeededProgram: Equatable, Sendable {
        public var program: String
        public var name: String
        public var page: URL

        public var isMissing: Bool { return ToolFinder.shared.path(of: program) == nil }
    }

    public var languageName: String
    /// The first one that is on this Mac gets used.
    public var commands: [Command]
    /// The endings of file names, each with the name that the protocol uses for the language.
    public var languageIDs: [String: String]
    /// The server starts in the closest folder with one of these files.
    /// When empty, it starts in the project folder and finds its way from there.
    public var rootFiles: [String] = []
    public var installation: Installation

    /// Servers that Crosscode installs go here. The user can have other versions of the same
    /// programs, such as TypeScript, and those must stay the way they are.
    static let ownFolder = Storage.standard().folder.appendingPathComponent("language-servers").path
    private static let ownFolderInCommand = "'" + ownFolder.replacingOccurrences(of: "'", with: "'\\''") + "'"

    public static let all: [LanguageServerKind] = [
        LanguageServerKind(
            languageName: "Go",
            commands: [Command(program: "gopls")],
            languageIDs: ["go": "go"],
            installation: Installation(
                command: "GOBIN=\(ownFolderInCommand)/bin go install golang.org/x/tools/gopls@latest",
                instructionsPage: URL(string: "https://go.dev/gopls/")!,
                neededProgram: NeededProgram(
                    program: "go", name: "Go", page: URL(string: "https://go.dev/dl/")!))),
        LanguageServerKind(
            languageName: "Rust",
            commands: [Command(program: "rust-analyzer")],
            languageIDs: ["rs": "rust"],
            rootFiles: ["Cargo.toml"],
            installation: Installation(
                command: "rustup component add rust-analyzer",
                instructionsPage: URL(string: "https://rust-analyzer.github.io")!,
                neededProgram: NeededProgram(
                    program: "rustup", name: "rustup", page: URL(string: "https://rustup.rs")!),
                runsInProject: true)),
        LanguageServerKind(
            languageName: "Swift",
            commands: [Command(program: "sourcekit-lsp")],
            languageIDs: ["swift": "swift"],
            rootFiles: ["Package.swift"],
            installation: Installation(
                command: "xcode-select --install",
                instructionsPage: URL(string: "https://developer.apple.com/xcode/resources/")!,
                neededProgram: NeededProgram(
                    program: "xcode-select", name: "Xcode", page: URL(string: "https://developer.apple.com/xcode/")!),
                finishesInAnotherWindow: true)),
        LanguageServerKind(
            languageName: "C",
            commands: [Command(program: "clangd")],
            languageIDs: [
                "c": "c", "h": "cpp", "cc": "cpp", "cpp": "cpp", "cxx": "cpp", "hpp": "cpp",
                "m": "objective-c", "mm": "objective-cpp"
            ],
            installation: Installation(
                command: "xcode-select --install",
                instructionsPage: URL(string: "https://developer.apple.com/xcode/resources/")!,
                neededProgram: NeededProgram(
                    program: "xcode-select", name: "Xcode", page: URL(string: "https://developer.apple.com/xcode/")!),
                finishesInAnotherWindow: true)),
        LanguageServerKind(
            languageName: "TypeScript",
            commands: [Command(program: "typescript-language-server", arguments: ["--stdio"])],
            languageIDs: [
                "ts": "typescript", "mts": "typescript", "cts": "typescript", "tsx": "typescriptreact",
                "js": "javascript", "mjs": "javascript", "cjs": "javascript", "jsx": "javascriptreact"
            ],
            // TypeScript 7 no longer has the part that this server needs.
            installation: Installation(
                command: "npm install --engine-strict --prefix \(ownFolderInCommand) typescript-language-server typescript@6",
                instructionsPage: URL(string: "https://github.com/typescript-language-server/typescript-language-server")!,
                neededProgram: NeededProgram(
                    program: "npm", name: "Node.js", page: URL(string: "https://nodejs.org")!))),
        LanguageServerKind(
            languageName: "Python",
            commands: [
                Command(program: "pyright-langserver", arguments: ["--stdio"]),
                Command(program: "basedpyright-langserver", arguments: ["--stdio"]),
                Command(program: "pylsp")
            ],
            languageIDs: ["py": "python", "pyi": "python"],
            installation: Installation(
                command: "npm install --engine-strict --prefix \(ownFolderInCommand) pyright",
                instructionsPage: URL(string: "https://microsoft.github.io/pyright/")!,
                neededProgram: NeededProgram(
                    program: "npm", name: "Node.js", page: URL(string: "https://nodejs.org")!))),
        LanguageServerKind(
            languageName: "Ruby",
            commands: [Command(program: "ruby-lsp")],
            languageIDs: ["rb": "ruby"],
            // The Ruby that comes with macOS is too old for this server. Homebrew brings a newer one.
            installation: Installation(
                command: "brew install ruby-lsp",
                instructionsPage: URL(string: "https://shopify.github.io/ruby-lsp/")!,
                neededProgram: NeededProgram(
                    program: "brew", name: "Homebrew", page: URL(string: "https://brew.sh")!)))
    ]

    /// Nil when Crosscode knows no server for this kind of file.
    public static func find(forPath path: String) -> LanguageServerKind? {
        let ending = fileEnding(of: path)
        return all.first { $0.languageIDs[ending] != nil }
    }

    public func languageID(forPath path: String) -> String {
        return languageIDs[Self.fileEnding(of: path)] ?? ""
    }

    private static func fileEnding(of path: String) -> String {
        return (path as NSString).pathExtension.lowercased()
    }

    /// The first of the commands that works on this Mac, with the full path of its program.
    /// This can take a moment, because it may have to ask other programs.
    public func findOnThisMac(rootFolder: String) async -> (command: Command, program: String)? {
        let ownFolders = [Self.ownFolder + "/bin", Self.ownFolder + "/node_modules/.bin"]
        for command in commands {
            var programs = ownFolders.map { $0 + "/" + command.program }
            // A server that the user chose and installed comes before the one from Crosscode.
            if let usersProgram = ToolFinder.shared.path(of: command.program) {
                programs.insert(usersProgram, at: 0)
            }
            for program in programs where FileManager.default.isExecutableFile(atPath: program) {
                if await Self.isReallyInstalled(program, rootFolder: rootFolder) {
                    return (command, program)
                }
            }
        }
        return nil
    }

    /// The servers that are on this Mac, in the same order as `kinds`.
    /// Outside a project, the home folder decides which version of Rust counts.
    public static func findInstalled(from kinds: [LanguageServerKind] = all) async -> [InstalledLanguageServer] {
        var installedServers: [InstalledLanguageServer] = []
        for kind in kinds {
            if let found = await kind.findOnThisMac(rootFolder: NSHomeDirectory()) {
                installedServers.append(InstalledLanguageServer(
                    name: found.command.program, languageName: kind.languageName, path: found.program))
            }
        }
        return installedServers
    }

    /// Rust and Apple put small stand-ins on the Mac for programs that may not be there yet.
    /// A stand-in looks like the real program, but only shows an error when it runs.
    static func isReallyInstalled(_ program: String, rootFolder: String) async -> Bool {
        let folder = (program as NSString).deletingLastPathComponent
        let name = (program as NSString).lastPathComponent
        if folder == "/usr/bin" {
            return await succeeds("/usr/bin/xcode-select", ["-p"], in: rootFolder)
        }
        let rustup = folder + "/rustup"
        let isRustStandIn = FileManager.default.contentsEqual(atPath: realPath(program), andPath: realPath(rustup))
        if isRustStandIn {
            return await succeeds(rustup, ["which", name], in: rootFolder)
        }
        return true
    }

    private static func succeeds(_ program: String, _ arguments: [String], in folder: String) async -> Bool {
        let request = CommandRequest(program: program, arguments: arguments, folder: folder)
        // A program that cannot even start did not succeed either.
        let result = try? await CommandRunner.run(request)
        return result?.exitCode == 0
    }

    private static func realPath(_ path: String) -> String {
        return URL(fileURLWithPath: path).resolvingSymlinksInPath().path
    }

    /// The folder to start the server in, for a file at this path inside the project.
    public func rootFolder(forPath path: String, projectFolder: String) -> String {
        for folder in FileTree.folders(above: path) {
            let fullFolder = projectFolder + "/" + folder
            let hasRootFile = rootFiles.contains { FileManager.default.fileExists(atPath: fullFolder + "/" + $0) }
            if hasRootFile {
                return fullFolder
            }
        }
        return projectFolder
    }
}

/// A language server that was found on this Mac.
public struct InstalledLanguageServer: Identifiable, Equatable, Sendable {
    /// Example: "gopls"
    public var name: String
    public var languageName: String
    /// The full path of the program.
    public var path: String

    public var id: String { return languageName }
}

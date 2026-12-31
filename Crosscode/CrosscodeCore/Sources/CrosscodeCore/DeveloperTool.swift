import Foundation

/// Git, or everything that is needed to use one programming language.
/// Crosscode can find it, install it and set it up.
public struct DeveloperTool: Equatable, Identifiable, Sendable {
    /// How to get the tool.
    public struct Installation: Equatable, Sendable {
        public var command: String
        public var instructionsPage: URL
        /// Nil when the command only needs what every Mac has.
        public var neededProgram: NeededProgram?
        /// Apple's command ends right away, and macOS then installs the tools in a window of its own.
        public var finishesInAnotherWindow = false
    }

    /// What Terminal and agents have to know before they can use a tool from a folder of Crosscode.
    public struct Setup: Equatable, Sendable {
        /// The full path of the program that the install command puts there.
        public var program: String
        /// Folders with programs, which are added to the search path.
        public var searchFolders: [String] = []
        public var variables: [String: String] = [:]

        public var isInstalled: Bool { return FileManager.default.isExecutableFile(atPath: program) }
    }

    /// Example: "Node.js"
    public var name: String
    /// What it is for, when the name does not say that. Example: "For JavaScript and TypeScript"
    public var purpose = ""
    /// The programs that it brings. The first one tells its version.
    public var programs: [String]
    public var versionArguments = ["--version"]
    /// macOS has an old version of this language, which many projects can't use.
    public var isOldOnMac = false
    /// A project with one of these files uses the tool. "*.sln" means every file with that ending.
    public var projectFiles: [String] = []
    /// The language server for it, by the name of its language. Nil when Crosscode knows none.
    public var serverLanguage: String?
    public var installation: Installation
    /// Nil when the installer takes care of the search path by itself.
    public var setup: Setup?

    public var id: String { return name }

    public var languageServer: LanguageServerKind? {
        return LanguageServerKind.all.first { $0.languageName == serverLanguage }
    }
}

/// A program that has to be on this Mac before an install command can work.
public struct NeededProgram: Equatable, Sendable {
    public var program: String
    public var name: String
    public var page: URL

    public var isMissing: Bool {
        guard let path = ToolFinder.shared.path(of: program) else {
            return true
        }
        return AppleTools.isStandIn(path)
    }

    /// What Crosscode can install to get the program. Nil when the user has to do that.
    public var tool: DeveloperTool? {
        return DeveloperTool.all.first { $0.programs.contains(program) }
    }
}

/// A tool that was found on this Mac.
public struct InstalledTool: Equatable, Sendable {
    public var version: String
    /// The full path of the program.
    public var path: String
    /// True for the old version that comes with macOS.
    public var isOld: Bool

    public init(version: String, path: String, isOld: Bool = false) {
        self.version = version
        self.path = path
        self.isOld = isOld
    }
}

// MARK: The known tools

extension DeveloperTool {
    /// Tools go here when their makers only offer a download. The path has no space in it,
    /// because some build tools can't handle one. "Application Support" would have one.
    public static let ownFolder: String = {
        if ProcessInfo.processInfo.environment["CROSSCODE_HOME"] != nil {
            return Storage.standard().folder.appendingPathComponent("languages").path
        }
        return home + "/.local/share/crosscode"
    }()

    private static let home = NSHomeDirectory()

    /// The newest Java with long-term support. The next one comes in September 2027.
    private static let javaVersion = 25
    /// macOS looks for Java in this folder too.
    private static let javaFolder = home + "/Library/Java/JavaVirtualMachines/crosscode-temurin.jdk"

    #if arch(arm64)
    private static let goProcessor = "arm64"
    private static let nodeProcessor = "arm64"
    private static let javaProcessor = "aarch64"
    #else
    private static let goProcessor = "amd64"
    private static let nodeProcessor = "x64"
    private static let javaProcessor = "x64"
    #endif

    private static let homebrew = NeededProgram(
        program: "brew", name: "Homebrew", page: URL(string: "https://brew.sh")!)

    /// Git, C and Swift all come with these.
    private static func appleTools(page: String) -> Installation {
        return Installation(
            command: "xcode-select --install", instructionsPage: URL(string: page)!, finishesInAnotherWindow: true)
    }

    /// Unpacks a download next to its folder first, so that a download that stops halfway leaves nothing behind.
    static func download(_ address: String, into folder: String) -> String {
        return """
            folder=\(ShellText.quote(folder)) &&
            rm -rf "$folder.new" && mkdir -p "$folder.new" &&
            curl -fsSL "\(address)" | tar -xz --strip-components 1 -C "$folder.new" &&
            rm -rf "$folder" && mv "$folder.new" "$folder"
            """
    }

    public static let git = DeveloperTool(
        name: "Git",
        purpose: "Keeps track of every change",
        programs: ["git"],
        installation: appleTools(page: "https://git-scm.com/install/mac"))

    public static let all: [DeveloperTool] = [
        git,
        DeveloperTool(
            name: "C and C++",
            programs: ["cc", "make"],
            projectFiles: ["CMakeLists.txt"],
            serverLanguage: "C",
            installation: appleTools(page: "https://developer.apple.com/xcode/resources/")),
        DeveloperTool(
            name: "Go",
            programs: ["go", "gofmt"],
            versionArguments: ["version"],
            projectFiles: ["go.mod", "go.work"],
            serverLanguage: "Go",
            installation: Installation(
                command: "version=$(curl -fsSL 'https://go.dev/VERSION?m=text' | sed -n 1p) &&\n"
                    + download("https://go.dev/dl/$version.darwin-\(goProcessor).tar.gz", into: ownFolder + "/go"),
                instructionsPage: URL(string: "https://go.dev/doc/install")!),
            // Go puts the programs that the user adds with "go install" in the second folder.
            setup: Setup(program: ownFolder + "/go/bin/go", searchFolders: [ownFolder + "/go/bin", home + "/go/bin"])),
        DeveloperTool(
            name: "Java",
            programs: ["java", "javac"],
            versionArguments: ["-version"],
            projectFiles: ["pom.xml", "build.gradle", "build.gradle.kts"],
            installation: Installation(
                command: download(
                        "https://api.adoptium.net/v3/binary/latest/\(javaVersion)/ga/mac/\(javaProcessor)/jdk/hotspot/normal/eclipse",
                        into: javaFolder),
                instructionsPage: URL(string: "https://adoptium.net/installation/macOS")!),
            setup: Setup(
                program: javaFolder + "/Contents/Home/bin/java",
                searchFolders: [javaFolder + "/Contents/Home/bin"],
                variables: ["JAVA_HOME": javaFolder + "/Contents/Home"])),
        DeveloperTool(
            name: ".NET",
            purpose: "For C#",
            programs: ["dotnet"],
            projectFiles: ["*.csproj", "*.fsproj", "*.sln", "*.slnx"],
            installation: Installation(
                command: "curl -fsSL https://dot.net/v1/dotnet-install.sh | "
                    + "bash -s -- --channel LTS --install-dir \(ShellText.quote(ownFolder + "/dotnet"))",
                instructionsPage: URL(string: "https://learn.microsoft.com/dotnet/core/install/macos")!),
            setup: Setup(
                program: ownFolder + "/dotnet/dotnet",
                searchFolders: [ownFolder + "/dotnet", home + "/.dotnet/tools"],
                variables: ["DOTNET_ROOT": ownFolder + "/dotnet"])),
        DeveloperTool(
            name: "Node.js",
            purpose: "For JavaScript and TypeScript",
            programs: ["node", "npm", "npx"],
            projectFiles: ["package.json"],
            serverLanguage: "TypeScript",
            installation: Installation(
                // The list has the newest version first. Only versions with long-term support have a name in column 10.
                command: "version=$(curl -fsSL https://nodejs.org/dist/index.tab |\n"
                    + "    awk -F '\\t' 'NR > 1 && $10 != \"-\" && !found { print $1; found = 1 }') &&\n"
                    + download(
                        "https://nodejs.org/dist/$version/node-$version-darwin-\(nodeProcessor).tar.gz",
                        into: ownFolder + "/node"),
                instructionsPage: URL(string: "https://nodejs.org/en/download")!),
            setup: Setup(program: ownFolder + "/node/bin/node", searchFolders: [ownFolder + "/node/bin"])),
        DeveloperTool(
            name: "PHP",
            purpose: "With Composer, which gets packages",
            programs: ["php", "composer"],
            projectFiles: ["composer.json"],
            installation: Installation(
                command: "brew install php composer",
                instructionsPage: URL(string: "https://www.php.net/manual/en/install.macosx.php")!,
                neededProgram: homebrew)),
        DeveloperTool(
            name: "Python",
            programs: ["python3"],
            isOldOnMac: true,
            projectFiles: ["pyproject.toml", "requirements.txt", "setup.py", "Pipfile"],
            serverLanguage: "Python",
            // Python's own installer asks for the Mac password. The one from uv does not.
            installation: Installation(
                command: "curl -fsSL https://astral.sh/uv/install.sh | sh &&\n"
                    + "~/.local/bin/uv python install --default",
                instructionsPage: URL(string: "https://docs.astral.sh/uv/guides/install-python/")!)),
        DeveloperTool(
            name: "Ruby",
            programs: ["ruby", "gem"],
            isOldOnMac: true,
            projectFiles: ["Gemfile"],
            serverLanguage: "Ruby",
            // Homebrew leaves its Ruby out of the search path, because macOS has one too. This link leads to it.
            installation: Installation(
                command: "brew install ruby && mkdir -p \(ShellText.quote(ownFolder + "/ruby")) &&\n"
                    + "ln -sfn \"$(brew --prefix ruby)/bin\" \(ShellText.quote(ownFolder + "/ruby/bin"))",
                instructionsPage: URL(string: "https://www.ruby-lang.org/en/documentation/installation/")!,
                neededProgram: homebrew),
            // Without a folder of their own, the programs of gems would not be in the search path.
            setup: Setup(
                program: ownFolder + "/ruby/bin/ruby",
                searchFolders: [ownFolder + "/ruby/bin", ownFolder + "/ruby/gems/bin"],
                variables: ["GEM_HOME": ownFolder + "/ruby/gems"])),
        DeveloperTool(
            name: "Rust",
            programs: ["rustc", "cargo", "rustup"],
            projectFiles: ["Cargo.toml"],
            serverLanguage: "Rust",
            installation: Installation(
                command: "curl -fsSL https://sh.rustup.rs | sh -s -- -y",
                instructionsPage: URL(string: "https://rust-lang.org/tools/install/")!,
                // Rust uses the linker of Apple to finish a program.
                neededProgram: NeededProgram(
                    program: "cc", name: "Apple's developer tools",
                    page: URL(string: "https://developer.apple.com/xcode/resources/")!))),
        DeveloperTool(
            name: "Swift",
            programs: ["swift"],
            projectFiles: ["Package.swift"],
            serverLanguage: "Swift",
            installation: appleTools(page: "https://www.swift.org/install/macos/"))
    ]
}

// MARK: Finding tools

extension DeveloperTool {
    /// Nil when it is not on this Mac, or does not work.
    public func findOnThisMac() async -> InstalledTool? {
        guard let path = ToolFinder.shared.path(of: programs[0]) else {
            return nil
        }
        guard await LanguageServerKind.isReallyInstalled(path, rootFolder: Self.home) else {
            return nil
        }
        let request = CommandRequest(program: path, arguments: versionArguments, folder: Self.home)
        // A program that can't even tell its version is of no use.
        guard let result = try? await CommandRunner.run(request), result.exitCode == 0 else {
            return nil
        }
        // Java writes its version where other programs write their errors.
        let version = Self.readVersion(result.output + "\n" + result.errorOutput)
        return InstalledTool(version: version, path: path, isOld: isOldOnMac && AppleTools.isInTheirFolder(path))
    }

    /// The tools that are on this Mac, by their names.
    public static func findInstalled(from tools: [DeveloperTool] = all) async -> [String: InstalledTool] {
        return await withTaskGroup(of: (String, InstalledTool?).self) { group in
            for tool in tools {
                group.addTask { return (tool.name, await tool.findOnThisMac()) }
            }
            var found: [String: InstalledTool] = [:]
            for await (name, installedTool) in group {
                found[name] = installedTool
            }
            return found
        }
    }

    /// The first number in a text. Example: "1.27.5" for "go version go1.27.5 darwin/arm64".
    static func readVersion(_ text: String) -> String {
        guard let place = text.range(of: #"[0-9]+(\.[0-9]+)*"#, options: .regularExpression) else {
            return ""
        }
        return String(text[place])
    }

    /// The languages that a project uses, from the files at the top of its folder.
    public static func languages(ofProjectAt folder: String) -> [DeveloperTool] {
        // A folder that was moved or deleted uses nothing.
        let files = (try? FileManager.default.contentsOfDirectory(atPath: folder)) ?? []
        return all.filter { tool in
            return tool.projectFiles.contains { projectFile in
                if projectFile.hasPrefix("*") {
                    return files.contains { $0.hasSuffix(projectFile.dropFirst()) }
                }
                return files.contains(projectFile)
            }
        }
    }

    /// The setup of every tool that Crosscode put in a folder of its own.
    static func currentSetups() -> [Setup] {
        return all.compactMap { $0.setup }.filter { $0.isInstalled }
    }
}

/// Git, C and Swift come with Xcode, or with the smaller command line tools.
enum AppleTools {
    private static let folder = "/usr/bin"
    /// Says which of the two counts, when the user or an installer has chosen one.
    private static let choice = "/var/db/xcode_select_link"
    private static let usualPlaces = [
        "/Applications/Xcode.app/Contents/Developer", "/Library/Developer/CommandLineTools"
    ]

    static var areInstalled: Bool {
        let hasChoice = (try? FileManager.default.destinationOfSymbolicLink(atPath: choice)) != nil
        let places = hasChoice ? [choice] : usualPlaces
        return places.contains { FileManager.default.isExecutableFile(atPath: $0 + "/usr/bin/git") }
    }

    static func isInTheirFolder(_ program: String) -> Bool {
        return (program as NSString).deletingLastPathComponent == folder
    }

    /// Every Mac has a file such as /usr/bin/git, also without the tools. It then only opens
    /// a window that offers to install them.
    static func isStandIn(_ program: String) -> Bool {
        return isInTheirFolder(program) && !areInstalled
    }
}

enum ShellText {
    /// A shell reads everything between these quotes as plain text.
    static func quote(_ text: String) -> String {
        return "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }
}

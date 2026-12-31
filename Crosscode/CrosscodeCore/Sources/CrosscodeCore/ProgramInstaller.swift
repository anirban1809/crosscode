import Foundation

/// What Crosscode can install for the user.
public enum InstallTarget: Sendable, Equatable {
    case harness(HarnessKind)
    case languageServer(LanguageServerKind)
    case tool(DeveloperTool)

    public var name: String {
        switch self {
        case .harness(let harness): return harness.name
        case .languageServer(let server): return "\(server.languageName) language server"
        case .tool(let tool): return tool.name
        }
    }

    /// The name as it reads in the middle of a sentence.
    public var nameInSentence: String {
        if case .languageServer = self {
            return "the " + name
        }
        return name
    }
}

/// How to install one program, using the command its maker publishes.
public struct InstallRecipe: Sendable, Equatable {
    public var target: InstallTarget
    /// Shown to the user before anything runs.
    public var command: String
    public var instructionsPage: URL
    public var extraEnvironment: [String: String]
    /// The command runs in this folder.
    public var folder: String

    public init(
        target: InstallTarget,
        command: String,
        instructionsPage: URL,
        extraEnvironment: [String: String] = [:],
        folder: String = NSHomeDirectory()
    ) {
        self.target = target
        self.command = command
        self.instructionsPage = instructionsPage
        self.extraEnvironment = extraEnvironment
        self.folder = folder
    }

    /// `rootFolder` is the folder that the server will work in.
    public static func official(for server: LanguageServerKind, rootFolder: String) -> InstallRecipe {
        return InstallRecipe(
            target: .languageServer(server),
            command: server.installation.command,
            instructionsPage: server.installation.instructionsPage,
            // Homebrew can ask questions, and nobody could answer them here.
            extraEnvironment: ["NONINTERACTIVE": "1"],
            folder: server.installation.runsInProject ? rootFolder : NSHomeDirectory()
        )
    }

    public static func official(for tool: DeveloperTool) -> InstallRecipe {
        return InstallRecipe(
            target: .tool(tool),
            command: tool.installation.command,
            instructionsPage: tool.installation.instructionsPage,
            // Homebrew can ask questions, and nobody could answer them here.
            extraEnvironment: ["NONINTERACTIVE": "1"]
        )
    }

    public static func official(for harness: HarnessKind) -> InstallRecipe {
        switch harness {
        case .claudeCode:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://claude.ai/install.sh | bash",
                instructionsPage: URL(string: "https://code.claude.com/docs/en/setup")!
            )
        case .codex:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://chatgpt.com/codex/install.sh | sh",
                instructionsPage: URL(string: "https://github.com/openai/codex")!,
                // The Codex installer can ask questions, and nobody could answer them here.
                extraEnvironment: ["CODEX_NON_INTERACTIVE": "1"]
            )
        case .antigravity:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://antigravity.google/cli/install.sh | bash",
                instructionsPage: URL(string: "https://antigravity.google/docs/cli")!
            )
        case .openCode:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://opencode.ai/v2/install | bash",
                instructionsPage: URL(string: "https://opencode.ai/docs")!
            )
        case .grokBuild:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://x.ai/cli/unified/install.sh | bash",
                instructionsPage: URL(string: "https://docs.x.ai/build/overview")!
            )
        case .museCode:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://dev.meta.ai/install.sh | bash",
                instructionsPage: URL(string: "https://dev.meta.ai/docs/muse-code")!
            )
        case .kiro:
            return InstallRecipe(
                target: .harness(harness),
                command: "curl -fsSL https://cli.kiro.dev/install | bash",
                instructionsPage: URL(string: "https://kiro.dev/docs/getting-started/installation/")!
            )
        case .openRouter:
            // It works through Claude Code, so that is what has to be installed.
            return official(for: .claudeCode)
        }
    }
}

public enum ProgramInstaller {
    private static let maxErrorCharacters = 600

    /// Runs the install command. Call this only after the user has agreed to it.
    public static func install(
        _ recipe: InstallRecipe,
        onOutput: @escaping @Sendable (String) -> Void
    ) async throws {
        // Without "pipefail", a failed download would look like a success.
        // "2>&1" puts errors and normal output together, so both can be shown.
        let script = "set -o pipefail\n{ \(recipe.command)\n} 2>&1"
        let request = CommandRequest(
            program: "/bin/bash",
            arguments: ["-c", script],
            folder: recipe.folder,
            extraEnvironment: recipe.extraEnvironment
        )
        let result = try await CommandRunner.run(request) { line in
            let readableLine = removeColorCodes(line).trimmingCharacters(in: .whitespaces)
            if !readableLine.isEmpty {
                onOutput(readableLine)
            }
        }

        if result.exitCode != 0 {
            let details = removeColorCodes(result.output).trimmingCharacters(in: .whitespacesAndNewlines)
            throw CrosscodeError("The installer stopped with an error. \(details.suffix(maxErrorCharacters))")
        }
        var settingsProblem: String?
        if case .tool(let tool) = recipe.target, tool.setup != nil {
            do {
                try TerminalSettings.standard.save(DeveloperTool.currentSetups())
            } catch {
                settingsProblem = "\(tool.name) is installed, but Crosscode could not add it to your Terminal settings: "
                    + error.localizedDescription
            }
        }
        // The installer may have added its folder to the search path, but this app still has the old one.
        await ToolFinder.shared.refresh()
        if let settingsProblem {
            throw CrosscodeError(settingsProblem)
        }
    }

    /// Installers color their text for the terminal with codes such as "ESC[32m".
    static func removeColorCodes(_ text: String) -> String {
        let escapeCharacter: Character = "\u{1B}"
        var cleanText = ""
        var isInsideCode = false
        for character in text {
            if character == escapeCharacter {
                isInsideCode = true
            } else if isInsideCode {
                // A color code ends at its first letter.
                if character.isLetter {
                    isInsideCode = false
                }
            } else {
                cleanText.append(character)
            }
        }
        return cleanText
    }
}

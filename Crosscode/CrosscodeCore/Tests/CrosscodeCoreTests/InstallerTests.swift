import Foundation
import Testing
@testable import CrosscodeCore

/// These use harmless commands. They never run a real installer.
@Suite struct InstallerTests {
    private func makeRecipe(_ command: String, extraEnvironment: [String: String] = [:]) -> InstallRecipe {
        return InstallRecipe(
            target: .harness(.codex), command: command,
            instructionsPage: URL(string: "https://example.com")!, extraEnvironment: extraEnvironment)
    }

    @Test func runsTheCommandAndPassesSettings() async throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-install-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: file) }
        let recipe = makeRecipe("echo \"echo $QUIET > '\(file.path)'\" | bash", extraEnvironment: ["QUIET": "yes"])
        try await ProgramInstaller.install(recipe, onOutput: { _ in })
        #expect(try String(contentsOf: file, encoding: .utf8) == "yes\n")
    }

    @Test func reportsAFailedDownload() async {
        let recipe = makeRecipe("{ echo 'no network' >&2; false; } | bash")
        await #expect(throws: CrosscodeError("The installer stopped with an error. no network")) {
            try await ProgramInstaller.install(recipe, onOutput: { _ in })
        }
    }

    @Test func removesColorCodes() {
        #expect(ProgramInstaller.removeColorCodes("\u{1B}[1;32mDone\u{1B}[0m now") == "Done now")
    }

    @Test func namesTheDefaultModel() {
        let line = #"{"response":{"response":{"models":[{"value":"default","resolvedModel":"m1","displayName":"Default (recommended)"},{"value":"opus","resolvedModel":"m1","displayName":"Opus 5.6"}]}}}"#
        #expect(HarnessChecker.readClaudeModels(line).map(\.shortName) == ["Opus 5.6", "Opus 5.6"])
    }

    /// Stopping must also stop programs that the check command started.
    @Test func stoppingAlsoStopsChildPrograms() async throws {
        let marker = "3\(Int.random(in: 1000...9999))"
        let work = Task {
            try await CommandRunner.run(
                CommandRequest(program: "/bin/zsh", arguments: ["-c", "{ sleep \(marker); echo a\n} 2>&1"], folder: "/tmp"))
        }
        try await Task.sleep(for: .milliseconds(400))
        work.cancel()
        _ = try? await work.value
        let search = try await CommandRunner.run(
            CommandRequest(program: "/usr/bin/pgrep", arguments: ["-f", "^sleep \(marker)"], folder: "/tmp"))
        #expect(search.output.isEmpty)
    }
}

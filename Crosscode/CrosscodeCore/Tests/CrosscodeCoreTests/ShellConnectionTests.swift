import Foundation
import Testing
@testable import CrosscodeCore

/// Collects what a shell prints, and waits for it.
final class ShellRecorder: @unchecked Sendable {
    private let lock = NSLock()
    private var output = Data()
    private var endCode: Int32?

    func add(_ data: Data) {
        lock.lock()
        output.append(data)
        lock.unlock()
    }

    func end(_ code: Int32) {
        lock.lock()
        endCode = code
        lock.unlock()
    }

    var text: String {
        lock.lock()
        defer { lock.unlock() }
        return String(decoding: output, as: UTF8.self)
    }

    var exitCode: Int32? {
        lock.lock()
        defer { lock.unlock() }
        return endCode
    }
}

/// Checks again and again until something is true, or gives up after ten seconds.
func waitUntil(_ isDone: () -> Bool) async throws -> Bool {
    let checksPerSecond = 50
    for _ in 0..<(10 * checksPerSecond) {
        if isDone() {
            return true
        }
        try await Task.sleep(for: .milliseconds(1000 / checksPerSecond))
    }
    return isDone()
}

/// These run a real shell. They use `sh` with no settings of the user's own, so the
/// results are the same on every Mac.
@Suite struct ShellConnectionTests {
    private func startShell(_ recorder: ShellRecorder, folder: String = "/private/tmp") throws -> ShellConnection {
        return try ShellConnection(
            shell: "/bin/sh", folder: folder,
            environment: ["PATH": "/usr/bin:/bin", "TERM": "xterm-256color", "HOME": "/var/empty"],
            size: ShellConnection.Size(columns: 91, rows: 23),
            onOutput: { recorder.add($0) },
            onEnd: { recorder.end($0) }
        )
    }

    @Test func runsCommandsInTheFolder() async throws {
        let recorder = ShellRecorder()
        let shell = try startShell(recorder)
        shell.send(Data("echo folder=$(pwd); echo size=$(stty size); exit 7\n".utf8))

        #expect(try await waitUntil { recorder.exitCode != nil })
        #expect(recorder.exitCode == 7)
        #expect(recorder.text.contains("folder=/private/tmp"))
        #expect(recorder.text.contains("size=23 91"))
    }

    @Test func tellsTheShellAboutANewSize() async throws {
        let recorder = ShellRecorder()
        let shell = try startShell(recorder)
        shell.resize(to: ShellConnection.Size(columns: 40, rows: 10))
        shell.send(Data("echo size=$(stty size); exit\n".utf8))

        #expect(try await waitUntil { recorder.exitCode != nil })
        #expect(recorder.text.contains("size=10 40"))
    }

    /// Starting a shell while the app was busy with other things used to hang now and then.
    @Test func manyShellsCanStartAtOnce() async throws {
        let numberOfShells = 60
        try await withThrowingTaskGroup(of: String.self) { group in
            for _ in 0..<numberOfShells {
                group.addTask {
                    let recorder = ShellRecorder()
                    let shell = try startShell(recorder)
                    shell.send(Data("echo works=$((40 + 2)); exit\n".utf8))
                    _ = try await waitUntil { recorder.exitCode != nil }
                    return recorder.text
                }
            }
            for try await text in group {
                #expect(text.contains("works=42"))
            }
        }
    }

    /// Control-C only works when the shell really owns its terminal.
    @Test func controlCStopsAProgram() async throws {
        let recorder = ShellRecorder()
        let shell = try startShell(recorder)
        shell.send(Data("echo started=$((1 + 1))\n".utf8))
        #expect(try await waitUntil { recorder.text.contains("started=2") })
        #expect(try await waitUntil { !shell.isRunningProgram })

        shell.send(Data("sleep 60\n".utf8))
        #expect(try await waitUntil { shell.isRunningProgram })
        let controlC = Data([3])
        shell.send(controlC)
        #expect(try await waitUntil { !shell.isRunningProgram })
        #expect(recorder.exitCode == nil)

        shell.stop()
        #expect(try await waitUntil { recorder.exitCode != nil })
    }

    /// The shell has to own its terminal before it has run anything.
    @Test func controlCWorksAtTheFirstPrompt() async throws {
        let recorder = ShellRecorder()
        let shell = try ShellConnection(
            shell: "/bin/zsh", folder: "/private/tmp",
            environment: ["PATH": "/usr/bin:/bin", "TERM": "xterm-256color", "HOME": "/var/empty"],
            size: ShellConnection.Size(columns: 91, rows: 23),
            onOutput: { recorder.add($0) },
            onEnd: { recorder.end($0) }
        )
        // zsh turns this on when its prompt is ready.
        let promptIsReady = "\u{1b}[?2004h"
        #expect(try await waitUntil { recorder.text.contains(promptIsReady) })
        shell.send(Data("unfinished".utf8))
        #expect(try await waitUntil { recorder.text.contains("unfinished") })

        let controlC = Data([3])
        shell.send(controlC)
        // A second prompt appears.
        #expect(try await waitUntil { recorder.text.components(separatedBy: promptIsReady).count == 3 })
        shell.stop()
        #expect(try await waitUntil { recorder.exitCode != nil })
    }

    @Test func stoppingEndsTheProgramThatIsRunning() async throws {
        let recorder = ShellRecorder()
        let shell = try startShell(recorder)
        shell.send(Data("sh -c 'echo id=$$.; exec sleep 61'\n".utf8))
        #expect(try await waitUntil { recorder.text.contains("id=") && shell.isRunningProgram })
        #expect(try await waitUntil { recorder.text.range(of: #"id=\d+\."#, options: .regularExpression) != nil })
        let printed = recorder.text
        let range = try #require(printed.range(of: #"id=\d+\."#, options: .regularExpression))
        let programID = try #require(pid_t(printed[range].dropFirst("id=".count).dropLast()))

        shell.stop()
        #expect(try await waitUntil { recorder.exitCode != nil })
        #expect(try await waitUntil { kill(programID, 0) != 0 })
    }

    @Test func keepsAllOutputAndLargeInput() async throws {
        let recorder = ShellRecorder()
        let shell = try startShell(recorder)
        shell.send(Data("seq 1 50000; echo finished; exit\n".utf8))
        #expect(try await waitUntil { recorder.exitCode != nil })
        #expect(recorder.text.contains("\r\n50000\r\nfinished"))
    }

    @Test func explainsAMissingFolder() throws {
        #expect(throws: CrosscodeError.self) {
            _ = try startShell(ShellRecorder(), folder: "/no/such/folder")
        }
    }
}

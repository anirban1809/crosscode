import CrosscodeCore
import Foundation
import Observation

/// One terminal: a shell, and what it has printed. It lives longer than the view that
/// shows it, so programs keep running while the user looks at something else.
@MainActor
@Observable
final class TerminalSession {
    let folder: String
    /// The title that the running program chose. Empty when it chose none.
    private(set) var programTitle = ""
    private(set) var hasEnded = false
    /// Why the shell could not start.
    private(set) var problem: String?
    /// Changes when the shell starts again, so that the view connects to the new screen.
    private(set) var startCount = 0

    @ObservationIgnored private(set) var engine: TerminalEngine?
    @ObservationIgnored private var shell: ShellConnection?
    @ObservationIgnored private var geometry: TerminalGeometry?
    @ObservationIgnored private var colors: TerminalColors?
    @ObservationIgnored private let variables: [String: String]
    /// Text to show instead of a real shell, for screenshots.
    @ObservationIgnored private let sampleOutput: String?
    /// The view on screen, which draws again when this is called.
    @ObservationIgnored var onChange: (() -> Void)?

    init(folder: String, variables: [String: String], sampleOutput: String? = nil) {
        self.folder = folder
        self.variables = variables
        self.sampleOutput = sampleOutput
    }

    // MARK: Starting and stopping

    /// The view calls this whenever its size changes. The shell starts the first time,
    /// because only then is it known how many letters fit on a line.
    func show(at newGeometry: TerminalGeometry, colors newColors: TerminalColors) {
        colors = newColors
        if engine == nil {
            geometry = newGeometry
            start()
            return
        }
        engine?.setColors(newColors)
        if newGeometry != geometry {
            geometry = newGeometry
            engine?.resize(to: newGeometry)
            shell?.resize(to: ShellConnection.Size(columns: newGeometry.columns, rows: newGeometry.rows))
        }
    }

    func restart() {
        stop()
        engine = nil
        start()
    }

    func stop() {
        shell?.stop()
        shell = nil
    }

    private func start() {
        guard let geometry, let colors else {
            return
        }
        problem = nil
        hasEnded = false
        programTitle = ""
        startCount += 1
        do {
            let newEngine = try TerminalEngine(geometry: geometry)
            newEngine.setColors(colors)
            engine = newEngine
            if let sampleOutput {
                newEngine.receive(Data(sampleOutput.utf8))
            } else {
                shell = try startShell(for: newEngine, geometry: geometry)
            }
        } catch {
            problem = error.localizedDescription
            hasEnded = true
        }
    }

    private func startShell(for engine: TerminalEngine, geometry: TerminalGeometry) throws -> ShellConnection {
        let number = startCount
        let newShell = try ShellConnection(
            folder: folder,
            environment: TerminalSession.environment(adding: variables),
            size: ShellConnection.Size(columns: geometry.columns, rows: geometry.rows),
            onOutput: { [weak engine] output in engine?.receive(output) },
            onEnd: { [weak self] _ in
                Task { @MainActor in self?.shellDidEnd(number: number) }
            }
        )
        engine.onReply = { [weak newShell] reply in newShell?.send(reply) }
        engine.onTitleChange = { [weak self] title in
            Task { @MainActor in self?.setTitle(title, number: number) }
        }
        // A busy program can print thousands of times per second. One request to draw is
        // enough until the main queue gets to it.
        let drawRequest = DrawRequest { [weak self] in self?.onChange?() }
        engine.onChange = { drawRequest.make() }
        return newShell
    }

    /// The numbers tell apart a shell that ended late from the one that replaced it.
    private func shellDidEnd(number: Int) {
        if number == startCount {
            shell = nil
            hasEnded = true
            onChange?()
        }
    }

    private func setTitle(_ title: String, number: Int) {
        if number == startCount {
            programTitle = title
        }
    }

    private static func environment(adding variables: [String: String]) -> [String: String] {
        var environment = ProcessInfo.processInfo.environment
        // Programs look at these to find out which colors and keys they can use.
        environment["TERM"] = "xterm-256color"
        environment["COLORTERM"] = "truecolor"
        environment["TERM_PROGRAM"] = "Crosscode"
        if environment["LANG"] == nil {
            // Apps opened from the Finder have no language set, and without one many
            // programs print question marks instead of accented letters.
            environment["LANG"] = "en_US.UTF-8"
        }
        for (name, value) in variables {
            environment[name] = value
        }
        return environment
    }

    // MARK: Input

    var isRunningProgram: Bool { return shell?.isRunningProgram == true }

    /// Sends what the user typed. The terminal goes back to the newest line, like all terminals do.
    func type(_ data: Data) {
        if data.isEmpty {
            return
        }
        engine?.clearSelection()
        engine?.scrollToBottom()
        shell?.send(data)
    }

    /// Sends something the user did not type, such as a mouse movement.
    func send(_ data: Data) {
        shell?.send(data)
    }

    func paste(_ text: String, isAllowedToRunCommands: Bool) -> TerminalEngine.PasteResult {
        guard let engine, !hasEnded else {
            return .failed
        }
        let result = engine.paste(text, isAllowedToRunCommands: isAllowedToRunCommands)
        if result == .pasted {
            engine.scrollToBottom()
        }
        return result
    }
}

/// Asks for one drawing at a time, however often it is told that something changed.
private final class DrawRequest: @unchecked Sendable {
    private let lock = NSLock()
    private var isWaiting = false
    private let draw: @MainActor () -> Void

    init(draw: @escaping @MainActor () -> Void) {
        self.draw = draw
    }

    func make() {
        lock.lock()
        let wasWaiting = isWaiting
        isWaiting = true
        lock.unlock()
        if wasWaiting {
            return
        }
        DispatchQueue.main.async {
            self.lock.lock()
            self.isWaiting = false
            self.lock.unlock()
            self.draw()
        }
    }
}

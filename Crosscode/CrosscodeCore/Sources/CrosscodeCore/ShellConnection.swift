import Foundation
import ShellStart

/// A running shell and the connection to it.
///
/// Programs in a terminal expect to talk to a real terminal device. macOS can make
/// a pretend one, called a pseudo-terminal. It has two ends: the shell reads and
/// writes one end, and Crosscode reads and writes the other.
public final class ShellConnection: @unchecked Sendable {
    public struct Size: Equatable, Sendable {
        public var columns: Int
        public var rows: Int

        public init(columns: Int, rows: Int) {
            self.columns = columns
            self.rows = rows
        }
    }

    /// Both are called on a background queue. `onEnd` gets the shell's exit code
    /// and comes after all of the output.
    public typealias OutputHandler = @Sendable (Data) -> Void
    public typealias EndHandler = @Sendable (Int32) -> Void

    private let terminal: Int32
    private let shellID: pid_t
    private let onOutput: OutputHandler
    private let onEnd: EndHandler

    private let readQueue = DispatchQueue(label: "crosscode.terminal.read")
    /// Writing has its own queue. A program that is busy printing may not read what
    /// we send, and waiting for it on the read queue would block both sides forever.
    private let writeQueue = DispatchQueue(label: "crosscode.terminal.write")
    private let outputSource: DispatchSourceRead
    private let endSource: DispatchSourceProcess

    private let lock = NSLock()
    private var isClosed = false
    private var hasEnded = false

    private static let readSize = 65_536
    private static let secondsBeforeForcedStop = 2.0
    private static let writeWaitMilliseconds: Int32 = 100

    public init(
        shell: String = ShellConnection.userShell(),
        folder: String,
        environment: [String: String],
        size: Size,
        onOutput: @escaping OutputHandler,
        onEnd: @escaping EndHandler
    ) throws {
        let started = try ShellConnection.start(shell: shell, folder: folder, environment: environment, size: size)
        let terminalEnd = started.terminal
        shellID = started.shellID

        // Reads must return right away when there is nothing left, so that all the
        // output can be collected after the shell has ended.
        _ = fcntl(terminalEnd, F_SETFL, O_NONBLOCK)
        _ = fcntl(terminalEnd, F_SETFD, FD_CLOEXEC)

        terminal = terminalEnd
        self.onOutput = onOutput
        self.onEnd = onEnd
        outputSource = DispatchSource.makeReadSource(fileDescriptor: terminalEnd, queue: readQueue)
        endSource = DispatchSource.makeProcessSource(identifier: shellID, eventMask: .exit, queue: readQueue)

        // The sources keep this object alive until the shell has ended.
        outputSource.setEventHandler { self.readOutput() }
        outputSource.setCancelHandler {
            // Any writing still in progress has to finish before the end is closed.
            self.writeQueue.async { close(terminalEnd) }
        }
        endSource.setEventHandler { self.finish() }
        outputSource.resume()
        endSource.resume()
    }

    // MARK: Using the shell

    public func send(_ data: Data) {
        if data.isEmpty {
            return
        }
        writeQueue.async { self.write(data) }
    }

    public func resize(to size: Size) {
        lock.lock()
        defer { lock.unlock() }
        if isClosed {
            return
        }
        var windowSize = ShellConnection.windowSize(size)
        _ = ioctl(terminal, TIOCSWINSZ, &windowSize)
    }

    /// Whether the shell is running a program right now, rather than waiting at its prompt.
    public var isRunningProgram: Bool {
        lock.lock()
        defer { lock.unlock() }
        if isClosed {
            return false
        }
        let groupInFront = tcgetpgrp(terminal)
        return groupInFront > 0 && groupInFront != shellID
    }

    /// Ends the shell and whatever it is running.
    public func stop() {
        lock.lock()
        if isClosed || hasEnded {
            lock.unlock()
            return
        }
        // The same signal a program gets when its terminal window is closed.
        let groupInFront = tcgetpgrp(terminal)
        if groupInFront > 0 {
            killpg(groupInFront, SIGHUP)
        }
        killpg(shellID, SIGHUP)
        lock.unlock()

        readQueue.asyncAfter(deadline: .now() + ShellConnection.secondsBeforeForcedStop) {
            if !self.hasEnded {
                killpg(self.shellID, SIGKILL)
            }
        }
    }

    // MARK: Reading and writing

    private func readOutput() {
        var buffer = [UInt8](repeating: 0, count: ShellConnection.readSize)
        let count = read(terminal, &buffer, buffer.count)
        if count > 0 {
            onOutput(Data(buffer[0..<count]))
            return
        }
        let isOnlyEmpty = count < 0 && (errno == EAGAIN || errno == EINTR)
        if !isOnlyEmpty {
            // Nothing has the shell's end open any more.
            closeTerminal()
        }
    }

    private func write(_ data: Data) {
        var remaining = data
        while !remaining.isEmpty {
            lock.lock()
            let isTerminalClosed = isClosed
            lock.unlock()
            if isTerminalClosed {
                return
            }

            let count = remaining.withUnsafeBytes { Darwin.write(terminal, $0.baseAddress, $0.count) }
            if count > 0 {
                remaining = Data(remaining.dropFirst(count))
            } else if errno == EAGAIN {
                // The program has not read what was sent before. Wait for room.
                var waiting = pollfd(fd: terminal, events: Int16(POLLOUT), revents: 0)
                _ = poll(&waiting, 1, ShellConnection.writeWaitMilliseconds)
            } else if errno != EINTR {
                // The shell is gone. `onEnd` tells the rest of the app about that.
                return
            }
        }
    }

    /// Runs once the shell has ended.
    private func finish() {
        var status: Int32 = 0
        waitpid(shellID, &status, 0)
        lock.lock()
        hasEnded = true
        lock.unlock()
        endSource.cancel()

        readRemainingOutput()
        closeTerminal()
        onEnd(ShellConnection.exitCode(from: status))
    }

    /// A background program may keep printing after the shell has ended, so this
    /// stops after a fixed number of reads.
    private func readRemainingOutput() {
        let largestNumberOfReads = 100
        for _ in 0..<largestNumberOfReads {
            if isClosed {
                return
            }
            var buffer = [UInt8](repeating: 0, count: ShellConnection.readSize)
            let count = read(terminal, &buffer, buffer.count)
            if count <= 0 {
                return
            }
            onOutput(Data(buffer[0..<count]))
        }
    }

    private func closeTerminal() {
        lock.lock()
        defer { lock.unlock() }
        if isClosed {
            return
        }
        isClosed = true
        outputSource.cancel()
    }

    // MARK: Starting the shell

    /// The shell chosen in the user's account settings.
    public static func userShell() -> String {
        if let account = getpwuid(getuid()), let shell = account.pointee.pw_shell {
            let path = String(cString: shell)
            if FileManager.default.isExecutableFile(atPath: path) {
                return path
            }
        }
        return "/bin/zsh"
    }

    private static func start(
        shell: String, folder: String, environment: [String: String], size: Size
    ) throws -> (terminal: Int32, shellID: pid_t) {
        var isFolder: ObjCBool = false
        if !FileManager.default.fileExists(atPath: folder, isDirectory: &isFolder) || !isFolder.boolValue {
            throw CrosscodeError("Could not start a shell, because the folder \(folder) does not exist.")
        }

        // A dash before the name tells a shell to read the user's login settings,
        // the same way Terminal starts it.
        let shellName = URL(fileURLWithPath: shell).lastPathComponent
        let arguments = makeList(["-" + shellName])
        let variables = makeList(environment.map { name, value in name + "=" + value })
        defer {
            freeList(arguments)
            freeList(variables)
        }

        var windowSize = windowSize(size)
        var terminal: Int32 = -1
        var shellID: pid_t = -1
        let problem = startInNewTerminal(shell, folder, arguments, variables, &windowSize, &terminal, &shellID)
        if problem != 0 {
            throw CrosscodeError("Could not start \(shell): \(String(cString: strerror(problem)))")
        }
        return (terminal, shellID)
    }

    /// The form that C programs expect: pointers to texts, with an empty one at the end.
    private static func makeList(_ texts: [String]) -> UnsafeMutablePointer<UnsafeMutablePointer<CChar>?> {
        let list = UnsafeMutablePointer<UnsafeMutablePointer<CChar>?>.allocate(capacity: texts.count + 1)
        for (index, text) in texts.enumerated() {
            list[index] = strdup(text)
        }
        list[texts.count] = nil
        return list
    }

    private static func freeList(_ list: UnsafeMutablePointer<UnsafeMutablePointer<CChar>?>) {
        var index = 0
        while let text = list[index] {
            free(text)
            index += 1
        }
        list.deallocate()
    }

    private static func windowSize(_ size: Size) -> winsize {
        return winsize(ws_row: UInt16(size.rows), ws_col: UInt16(size.columns), ws_xpixel: 0, ws_ypixel: 0)
    }

    /// The low seven bits hold the signal that ended the program, if any. The next
    /// eight bits hold its exit code. Shells report a signal as 128 plus its number.
    private static func exitCode(from status: Int32) -> Int32 {
        let signalBits: Int32 = 0x7f
        let codeBits: Int32 = 0xff
        let bitsBeforeCode: Int32 = 8
        let codeForSignals: Int32 = 128

        let signalNumber = status & signalBits
        if signalNumber != 0 {
            return codeForSignals + signalNumber
        }
        return (status >> bitsBeforeCode) & codeBits
    }
}

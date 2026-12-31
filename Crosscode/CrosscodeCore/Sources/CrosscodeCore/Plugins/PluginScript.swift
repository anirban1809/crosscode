import Foundation
import JavaScriptCore

/// Runs the script of one plugin. The script can't reach files, the internet or other programs.
/// All it can do is describe what to show, and ask the app for something.
///
/// In the app this runs in a separate process, see `PluginHelper`.
final class PluginScript {
    private static let scriptName = "main.js"

    private let context: JSContext
    private let send: (PluginReply) -> Void
    /// The functions from the end of PluginScriptLibrary. Nil until the script has loaded.
    private var controls: JSValue?
    private var hasFailed = false

    init(send: @escaping (PluginReply) -> Void) {
        self.send = send
        context = JSContext()
        context.exceptionHandler = { [weak self] _, error in
            self?.report(error)
        }
    }

    func handle(_ request: PluginRequest) {
        switch request.content {
        case .start(let script, let userRequest):
            load(script, userRequest: userRequest)
        case .act(let name, let argument):
            use("act", [name, json(argument)])
        case .change(let name, let value, let action):
            use("change", [name, json(value), action ?? NSNull()])
        case .answer(let call, let value, let problem):
            use("answer", [call, json(value), problem ?? NSNull()])
        }
        // A separate step, because JavaScript first finishes the work that waited for this request.
        show()
        send(.handled(id: request.id))
    }

    private func load(_ script: String, userRequest: String) {
        let sendCall: @convention(block) (Int, String, String) -> Void = { [weak self] id, name, arguments in
            self?.sendCall(id: id, name: name, arguments: arguments)
        }
        let reportProblem: @convention(block) (String, String) -> Void = { [weak self] message, stack in
            self?.send(.problem(PluginProblem(message: message, line: PluginScript.line(in: stack))))
        }
        let library = context.evaluateScript(PluginScriptLibrary.source)
        let libraryFunctions: [Any] = [
            unsafeBitCast(sendCall, to: AnyObject.self), unsafeBitCast(reportProblem, to: AnyObject.self)
        ]
        let loadedControls = library?.call(withArguments: libraryFunctions)
        context.evaluateScript(script, withSourceURL: URL(string: PluginScript.scriptName))
        if hasFailed {
            return
        }
        controls = loadedControls
        use("open", [userRequest])
        if hasFailed {
            // Without a definition there is nothing to show.
            controls = nil
        }
    }

    private func use(_ name: String, _ arguments: [Any]) {
        controls?.invokeMethod(name, withArguments: arguments)
    }

    private func show() {
        guard let controls else {
            return
        }
        hasFailed = false
        guard let view = controls.invokeMethod("view", withArguments: [])?.toString(), !hasFailed else {
            return
        }
        do {
            // Finds wrong values here, so that the app only gets what it can draw.
            _ = try JSONDecoder().decode(PluginBlock.self, from: Data(view.utf8))
        } catch {
            send(.problem(PluginProblem(message: PluginScript.explain(error))))
            return
        }
        let busyActions = controls.invokeMethod("busyActions", withArguments: [])?.toArray() as? [String]
        send(.show(view: view, busyActions: busyActions ?? []))
    }

    private func sendCall(id: Int, name: String, arguments: String) {
        let values = (try? JSONDecoder().decode([PluginValue].self, from: Data(arguments.utf8))) ?? []
        send(.call(id: id, name: name, arguments: values))
    }

    // MARK: Problems

    private func report(_ error: JSValue?) {
        hasFailed = true
        var message = error?.toString() ?? "The script failed."
        // JavaScript puts this before every message, and it does not tell the user anything.
        let usualStart = "Error: "
        if message.hasPrefix(usualStart) {
            message = String(message.dropFirst(usualStart.count))
        }
        send(.problem(PluginProblem(message: message, line: line(of: error))))
    }

    private func line(of error: JSValue?) -> Int? {
        guard let error, error.isObject else {
            return nil
        }
        if let line = PluginScript.line(in: error.objectForKeyedSubscript("stack")?.toString() ?? "") {
            return line
        }
        // A typing mistake in the script has no stack, because nothing has run yet.
        let file = error.objectForKeyedSubscript("sourceURL")?.toString()
        guard file == PluginScript.scriptName, let line = error.objectForKeyedSubscript("line") else {
            return nil
        }
        return Int(line.toInt32())
    }

    /// Finds the first line of main.js in the list of functions that were running.
    /// Example: "view@main.js:4:17" gives 4.
    static func line(in stack: String) -> Int? {
        guard let start = stack.range(of: scriptName + ":") else {
            return nil
        }
        return Int(stack[start.upperBound...].prefix { $0.isNumber })
    }

    private static func explain(_ error: Error) -> String {
        guard case DecodingError.dataCorrupted(let context) = error, let wrongPart = context.codingPath.last else {
            return "The view has a value that Crosscode can't show. \(error.localizedDescription)"
        }
        return "The view has a \"\(wrongPart.stringValue)\" that Crosscode does not know."
    }

    private func json(_ value: PluginValue) -> String {
        return (try? value.json()) ?? "null"
    }
}

/// The part of the app that runs in the separate process.
public enum PluginHelper {
    /// Starts the app as a helper instead of opening its window.
    public static let argument = "--run-plugin"

    /// Reads messages from the app, one per line, until the app closes the connection.
    public static func run() {
        let script = PluginScript { reply in
            if let line = try? PluginLine.write(reply) {
                try? FileHandle.standardOutput.write(contentsOf: Data(line.utf8))
            }
        }
        endWithApp()
        while let line = readLine() {
            if let request = try? PluginLine.read(line, as: PluginRequest.self) {
                script.handle(request)
            }
        }
    }

    /// A script that is stuck does not notice that the app has closed. After a crash of the app,
    /// nobody else would stop it.
    private static func endWithApp() {
        let appID = getppid()
        let secondsBetweenChecks: UInt32 = 2
        Thread.detachNewThread {
            // macOS gives a process another parent when its own parent ends.
            while getppid() == appID {
                sleep(secondsBetweenChecks)
            }
            exit(0)
        }
    }
}

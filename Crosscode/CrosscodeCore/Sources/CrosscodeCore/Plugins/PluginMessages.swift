import Foundation

/// The app and the helper process that runs a plugin's script send each other these messages.
/// Each message is one line of JSON.

/// From the app to the helper. The helper reports each one as handled.
struct PluginRequest: Codable, Sendable {
    enum Content: Codable, Sendable {
        /// Loads the script and shows it for the first time.
        /// `request` is what the user typed after the name of the plugin.
        case start(script: String, request: String = "")
        /// The user clicked something.
        case act(name: String, argument: PluginValue)
        /// The user changed a value, for example by typing in a field.
        case change(name: String, value: PluginValue, action: String?)
        /// The result of a call that the script made. With a problem, the call failed.
        case answer(call: Int, value: PluginValue, problem: String?)
    }

    var id: Int
    var content: Content
}

/// From the helper to the app.
enum PluginReply: Codable, Sendable {
    /// What to show, as the JSON of a PluginBlock, and the names of the actions that are still busy.
    case show(view: String, busyActions: [String])
    /// The script wants something that only the app can do.
    case call(id: Int, name: String, arguments: [PluginValue])
    case problem(PluginProblem)
    case handled(id: Int)
}

/// Why a script failed.
public struct PluginProblem: Codable, Equatable, Sendable {
    public var message: String
    /// The line in main.js. Nil when it is not known.
    public var line: Int?

    public init(message: String, line: Int? = nil) {
        self.message = message
        self.line = line
    }
}

enum PluginLine {
    static func write<Message: Encodable>(_ message: Message) throws -> String {
        // JSON writes a line break inside a text as two characters, so this is always one line.
        return String(decoding: try JSONEncoder().encode(message), as: UTF8.self) + "\n"
    }

    static func read<Message: Decodable>(_ line: String, as type: Message.Type) throws -> Message {
        return try JSONDecoder().decode(type, from: Data(line.utf8))
    }
}

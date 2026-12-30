import Foundation

/// Something the user can do by typing "/" and a name in the message box.
/// Crosscode does these itself. All other messages go to the agent, also when they start with "/":
/// that can be a skill (see SkillUse) or a command of the agent.
public enum SlashCommand: String, CaseIterable, Sendable {
    case skills
    case plugins

    private static let firstCharacter = "/"

    /// Example: "/skills"
    public var typedText: String { return SlashCommand.firstCharacter + rawValue }

    public var explanation: String {
        switch self {
        case .skills: return "Show the installed skills of your agents"
        case .plugins: return "Show your plugins, or make a new one"
        }
    }

    /// The command that this message is, or nil for a message to the agent.
    public static func find(in message: String) -> SlashCommand? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return allCases.first { $0.typedText == text }
    }

    /// The commands that the user may be typing. Empty when the message does not start with "/".
    public static func suggestions(for message: String) -> [SlashCommand] {
        guard message.hasPrefix(firstCharacter) else {
            return []
        }
        return allCases.filter { $0.typedText.hasPrefix(message.lowercased()) }
    }
}

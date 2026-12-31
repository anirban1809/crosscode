import Foundation

/// A message that uses a plugin in the chat. The user types "@" and the id of the plugin,
/// and can add what it is about:
///
///     @release-notes only the fixes
///
/// This only counts at the start of a message. Further on, "@" is ordinary text for the agent.
public struct PluginMention: Equatable, Sendable {
    private static let firstCharacter = "@"

    public var manifest: PluginManifest
    /// What the user typed after the name. Empty when there is nothing else.
    public var request: String

    public init(manifest: PluginManifest, request: String = "") {
        self.manifest = manifest
        self.request = request
    }

    /// True when the plugin first shows something in the chat: its controls, or its form.
    /// False when the message is ready for the agent.
    public var opensInChat: Bool {
        return manifest.kind == .ui || request.isEmpty
    }

    /// The message as the user would type it.
    public var message: String {
        return request.isEmpty ? manifest.mentionText : manifest.mentionText + " " + request
    }

    /// The plugin that this message uses, or nil for an ordinary message.
    public static func find(in message: String, from manifests: [PluginManifest]) -> PluginMention? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines)
        let name = text.prefix { !$0.isWhitespace }
        guard let manifest = manifests.first(where: { $0.mentionText == name.lowercased() }) else {
            return nil
        }
        let request = text.dropFirst(name.count).trimmingCharacters(in: .whitespacesAndNewlines)
        return PluginMention(manifest: manifest, request: request)
    }

    /// The plugins that the user may be typing the name of. The ones whose id starts like that come first,
    /// followed by the ones with that text further on in their name.
    public static func suggestions(for message: String, from manifests: [PluginManifest]) -> [PluginManifest] {
        let hasSpace = message.contains { $0.isWhitespace }
        guard message.hasPrefix(firstCharacter), !hasSpace else {
            return []
        }
        let typedText = message.lowercased()
        let typedName = typedText.dropFirst()
        let bestMatches = manifests.filter { $0.mentionText.hasPrefix(typedText) }
        let otherMatches = manifests.filter { manifest in
            let isBestMatch = manifest.mentionText.hasPrefix(typedText)
            return !isBestMatch && manifest.name.lowercased().contains(typedName)
        }
        return bestMatches + otherMatches
    }

    /// What to send to the agent for a chat plugin.
    /// The instructions go with the message, because the conversation may have started without them.
    public func messageForAgent(instructions: String) -> String {
        return """
            I want you to use the plugin "\(manifest.name)". Follow its instructions for this request.

            <plugin>
            \(instructions)
            </plugin>

            My request: \(request)
            """
    }
}

/// A plugin that the user opened in a chat, as it is saved with the conversation.
/// What it shows is not saved. After a restart, the user can open it again.
public struct PluginUse: Codable, Equatable, Sendable {
    public var pluginID: String
    /// Still says what this was once the plugin is removed.
    public var name: String
    /// What the user typed after the name. Empty when there was nothing else.
    public var request: String

    public init(_ mention: PluginMention) {
        self.pluginID = mention.manifest.id
        self.name = mention.manifest.name
        self.request = mention.request
    }
}

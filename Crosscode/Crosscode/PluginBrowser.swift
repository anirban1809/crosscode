import CrosscodeCore
import Foundation
import Observation

/// Holds the installed plugins, and the ones that are open.
@MainActor
@Observable
final class PluginBrowser {
    enum BuilderPart: CaseIterable {
        case preview
        case files
        case permissions

        var label: String {
            switch self {
            case .preview: return "Preview"
            case .files: return "Files"
            case .permissions: return "Permissions"
            }
        }
    }

    /// The parts of the page about a plugin.
    enum InfoPart: CaseIterable {
        case readme
        case versions
        case permissions

        var label: String {
            switch self {
            case .readme: return "About"
            case .versions: return "Versions"
            case .permissions: return "Permissions"
            }
        }
    }

    /// The plugin that the user is asked about right now, exactly as it will be installed.
    struct Installation {
        var package: PluginPackage
        /// The version that the user wants to go back to. Nil for a new plugin or an update.
        var earlierVersion: PluginVersion?
    }

    /// Whether the plugin that the user is making can be shown.
    enum Preview {
        /// The agent has not written a plugin.json yet.
        case empty
        case ready(PluginPackage)
        case broken(String)

        var package: PluginPackage? {
            guard case .ready(let package) = self else {
                return nil
            }
            return package
        }
    }

    var installed: [InstalledPlugin] = []
    /// The UI plugin that is open on a page or in a panel. Only one is open at a time.
    private(set) var run: PluginRun?
    /// Whether the open plugin stands next to a chat.
    private(set) var isPanelOpen = false

    /// The UI plugins that are open in chats, by the id of their entry in the chat.
    /// These stay open when the user looks at another page.
    private(set) var runsInChats: [UUID: PluginRun] = [:]

    var preview = Preview.empty
    var builderPart = BuilderPart.preview
    /// Nil when there is no question on screen.
    var installation: Installation?

    var infoPart = InfoPart.readme
    /// The versions of the plugin that the user looks at. Nil until they have been read.
    var versions: [PluginVersion]?
    /// Why the versions can't be shown. Nil when they can.
    var versionsProblem: String?

    /// What the user allowed in the preview of each draft. It is forgotten when the app closes.
    private var acceptedAccess: [UUID: Set<PluginAccess>] = [:]

    func open(_ newRun: PluginRun, with services: PluginServices, asPanel: Bool = false) {
        run?.stop()
        run = newRun
        isPanelOpen = asPanel
        newRun.start(with: services)
    }

    func close() {
        run?.stop()
        run = nil
        isPanelOpen = false
        preview = .empty
        builderPart = .preview
    }

    /// Forgets the versions, because they belong to another plugin or have changed.
    func forgetVersions() {
        versions = nil
        versionsProblem = nil
    }

    func closePanel() {
        if isPanelOpen {
            close()
        }
    }

    // MARK: In chats

    func openInChat(_ newRun: PluginRun, with services: PluginServices, itemID: UUID) {
        runsInChats[itemID]?.stop()
        runsInChats[itemID] = newRun
        newRun.start(with: services)
    }

    /// Stops the plugins that are in these entries. Other entries are ignored.
    func closeInChat(_ items: [ChatItem]) {
        for item in items {
            runsInChats.removeValue(forKey: item.id)?.stop()
        }
    }

    /// Stops this plugin in every chat.
    func closeInChats(pluginID: String) {
        for (itemID, run) in runsInChats where run.package.manifest.id == pluginID {
            run.stop()
            runsInChats[itemID] = nil
        }
    }

    func closeAllInChats() {
        for run in runsInChats.values {
            run.stop()
        }
        runsInChats = [:]
    }

    // MARK: Preview

    /// Stops the preview, and remembers what the user allowed in it.
    func closePreview(of draftID: UUID) {
        if let run {
            acceptedAccess[draftID] = run.acceptedAccess
            run.stop()
        }
        run = nil
    }

    func acceptedAccess(of draftID: UUID) -> Set<PluginAccess> {
        return acceptedAccess[draftID] ?? []
    }
}

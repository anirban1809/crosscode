import CrosscodeCore
import Foundation
import Observation

/// Holds the installed plugins, and the one that is open.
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
    /// The open UI plugin. Only one is open at a time.
    private(set) var run: PluginRun?
    /// Whether the open plugin stands next to a chat.
    private(set) var isPanelOpen = false

    var preview = Preview.empty
    var builderPart = BuilderPart.preview
    /// The plugin that the user is asked about right now, exactly as it will be installed.
    var packageToInstall: PluginPackage?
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

    func closePanel() {
        if isPanelOpen {
            close()
        }
    }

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

import CrosscodeCore
import SwiftUI

/// Shows what a plugin may do, and asks whether to install it.
struct InstallPluginView: View {
    @Environment(AppModel.self) private var model
    var installation: PluginBrowser.Installation
    @State private var note = ""
    private let tallestList: CGFloat = 420

    var body: some View {
        SheetLayout(title: title) {
            if let explanation {
                Text(explanation).foregroundStyle(Theme.soft).fixedSize(horizontal: false, vertical: true)
            }
            if isUpdate && installation.earlierVersion == nil {
                BorderedField(label: "What changed", example: "What changed? You can leave this empty", text: $note)
            }
            // A plugin with many commands must not push the buttons off the screen.
            ViewThatFits(in: .vertical) {
                PluginPermissionList(package: package)
                ScrollView { PluginPermissionList(package: package) }
            }
            .frame(maxHeight: tallestList)
            .fixedSize(horizontal: false, vertical: true)
        } buttons: {
            Spacer()
            Button("Cancel") { model.plugins.installation = nil }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            Button(confirmTitle) { model.install(package, note: usedNote) }
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
        }
        .onAppear { model.reloadPlugins() }
    }

    private var package: PluginPackage { return installation.package }
    private var isUpdate: Bool { return model.installedPlugin(package.manifest.id) != nil }

    private var title: String {
        let name = package.manifest.name
        if let version = installation.earlierVersion {
            return "Go back to \(version.nameInSentence) of \"\(name)\"?"
        }
        return isUpdate ? "Update \"\(name)\"?" : "Install \"\(name)\"?"
    }

    private var confirmTitle: String {
        if installation.earlierVersion != nil {
            return "Go back"
        }
        return isUpdate ? "Update" : "Install"
    }

    /// Goes with the version, so that the user can tell the versions apart later.
    private var usedNote: String {
        if let version = installation.earlierVersion {
            return "Went back to \(version.nameInSentence)"
        }
        return note
    }

    /// Nil when there is nothing to explain.
    private var explanation: String? {
        if installation.earlierVersion != nil {
            return "What the plugin saved stays, and so do its other versions. Its draft does not change."
        }
        guard isUpdate else {
            return nil
        }
        let explanation = "This takes the place of the version that you have. What it saved stays."
        guard let newNumber = package.manifest.pluginVersion,
              let currentNumber = model.installedPlugin(package.manifest.id)?.package?.manifest.pluginVersion else {
            return explanation
        }
        if newNumber == currentNumber {
            return explanation + " Both have the version number \(newNumber)."
        }
        return explanation + " You have version \(currentNumber), and this is version \(newNumber)."
    }
}

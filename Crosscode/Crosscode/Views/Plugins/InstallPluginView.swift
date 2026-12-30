import CrosscodeCore
import SwiftUI

/// Shows what a plugin may do, and asks whether to install it.
struct InstallPluginView: View {
    @Environment(AppModel.self) private var model
    var package: PluginPackage
    private let tallestList: CGFloat = 420

    var body: some View {
        SheetLayout(title: title) {
            if isUpdate {
                Text("This takes the place of the version that you have. What it saved stays.")
                    .foregroundStyle(Theme.soft)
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
            Button("Cancel") { model.plugins.packageToInstall = nil }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            Button(isUpdate ? "Update" : "Install") { model.install(package) }
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
        }
        .onAppear { model.reloadPlugins() }
    }

    private var isUpdate: Bool { return model.installedPlugin(package.manifest.id) != nil }

    private var title: String {
        return isUpdate ? "Update \"\(package.manifest.name)\"?" : "Install \"\(package.manifest.name)\"?"
    }
}

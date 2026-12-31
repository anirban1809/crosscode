import CrosscodeCore
import SwiftUI

/// Everything about one installed plugin: what it is for, who made it, and its versions.
struct PluginInfoView: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var pluginID: String
    private let detailsWidth: CGFloat = 190

    private var plugin: InstalledPlugin? { return model.installedPlugin(pluginID) }

    var body: some View {
        @Bindable var plugins = model.plugins

        PageLayout(title: plugin?.name ?? pluginID, onBack: model.openPlugins) {
            if let plugin {
                buttons(for: plugin)
            }
        } content: {
            VStack(alignment: .leading, spacing: 28) {
                heading
                HorizontalLine()
                HStack(alignment: .top, spacing: 40) {
                    VStack(alignment: .leading, spacing: 24) {
                        ChoiceBar(
                            name: "Part", choices: PluginBrowser.InfoPart.allCases, selection: $plugins.infoPart,
                            height: 32
                        ) { $0.label }
                            .fixedSize()
                        part
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    PluginDetails(manifest: plugin?.package?.manifest, updatedAt: model.plugins.versions?.first?.date)
                        .frame(width: detailsWidth, alignment: .leading)
                }
            }
        }
    }

    @ViewBuilder
    private func buttons(for plugin: InstalledPlugin) -> some View {
        MenuButton(name: "More for \(plugin.name)", alignsRight: true) {
            [
                MenuItem(title: "Edit", isEnabled: plugin.package != nil) { model.editPlugin(plugin.id) },
                MenuItem(title: "Remove...", isDestructive: true) {
                    overlays.question = .removing(plugin, model: model)
                }
            ]
        } label: {
            Image(systemName: "ellipsis").font(.system(size: 14))
        }
        Button("Open") { model.openPlugin(plugin.id) }
            .buttonStyle(MainButtonStyle(isPrimary: true))
            .disabled(plugin.package == nil)
    }

    private var heading: some View {
        HStack(spacing: 14) {
            PluginIcon(manifest: plugin?.package?.manifest, size: 42)
            Text(plugin?.problem ?? plugin?.package?.manifest.description ?? "")
                .foregroundStyle(plugin?.problem == nil ? Theme.soft : Theme.bad)
                .lineSpacing(3)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var part: some View {
        switch model.plugins.infoPart {
        case .readme:
            readme
        case .versions:
            PluginVersionList(pluginID: pluginID, isUsable: plugin?.package != nil)
        case .permissions:
            if let package = plugin?.package {
                PluginPermissionList(package: package)
            } else {
                Text("The permissions can't be shown until the plugin works again.").foregroundStyle(Theme.soft)
            }
        }
    }

    @ViewBuilder
    private var readme: some View {
        if let package = plugin?.package {
            if package.readme.isEmpty {
                VStack(alignment: .leading, spacing: 14) {
                    Text("This plugin has no README.md yet. It tells you what the plugin does and how to use it.")
                        .foregroundStyle(Theme.soft)
                        .fixedSize(horizontal: false, vertical: true)
                    Button("Ask your agent to write it") { model.askForReadme(of: pluginID) }
                        .buttonStyle(MainButtonStyle())
                        .disabled(!model.isAgentReady)
                }
            } else {
                MarkdownText(package.readme)
            }
        } else {
            let hasVersions = model.plugins.versions?.isEmpty == false
            Text(hasVersions
                ? "The plugin can't be read. Under Versions, you can go back to one that worked."
                : "The plugin can't be read. If you still have its files, install it again.")
                .foregroundStyle(Theme.soft)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

/// Facts about a plugin, such as its author.
private struct PluginDetails: View {
    @Environment(\.openURL) private var openURL
    /// Nil when the plugin can't be read.
    var manifest: PluginManifest?
    /// Nil until the versions have been read.
    var updatedAt: Date?

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if let manifest {
                row("Author") { author(manifest.author) }
                row("Version") { Text(manifest.pluginVersion ?? "No number") }
                if let updatedAt {
                    row("Updated") {
                        Text(updatedAt.formatted(.relative(presentation: .named)))
                            .tip(updatedAt.formatted(date: .long, time: .shortened))
                    }
                }
                if let license = manifest.license, !license.isEmpty {
                    row("License") { Text(license) }
                }
                if let homepage = manifest.homepage.flatMap(PluginManifest.webPage) {
                    row("Website") {
                        TextLink(homepage.host() ?? "Open") { openURL(homepage) }.tip(homepage.absoluteString)
                    }
                }
                row("Use it in a chat") { Text(manifest.mentionText).font(Theme.code(12.5)) }
                if manifest.kind == .ui {
                    row("Opens in") { Text(manifest.place == .panel ? "A panel next to a chat" : "Its own page") }
                }
            }
        }
        .lineLimit(2)
        .textSelection(.enabled)
    }

    private func row(_ title: String, @ViewBuilder value: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(title).font(.system(size: 12.5)).foregroundStyle(Theme.soft)
            value()
        }
    }

    @ViewBuilder
    private func author(_ author: PluginManifest.Author?) -> some View {
        if let author {
            if let website = author.website.flatMap(PluginManifest.webPage) {
                TextLink(author.name) { openURL(website) }.tip(website.absoluteString)
            } else {
                Text(author.name)
            }
            if let email = author.email, !email.isEmpty {
                Text(email).foregroundStyle(Theme.soft).tip(email)
            }
        } else {
            Text("Not given")
        }
    }
}

/// Every version that was installed. The user can see what changed, and go back.
private struct PluginVersionList: View {
    @Environment(AppModel.self) private var model
    var pluginID: String
    /// False when the installed files can't be used. Going back to the newest version then helps too.
    var isUsable: Bool

    var body: some View {
        if let problem = model.plugins.versionsProblem {
            Text(problem)
                .foregroundStyle(Theme.bad)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
        } else if let versions = model.plugins.versions {
            if versions.isEmpty {
                Text("There are no versions yet. Crosscode keeps one each time that you install the plugin.")
                    .foregroundStyle(Theme.soft)
                    .fixedSize(horizontal: false, vertical: true)
            }
            VStack(alignment: .leading, spacing: 0) {
                ForEach(versions) { version in
                    if version != versions.first {
                        HorizontalLine()
                    }
                    PluginVersionRow(
                        pluginID: pluginID, version: version, isInstalled: isUsable && version == versions.first)
                }
            }
        } else {
            Spinner()
        }
    }
}

private struct PluginVersionRow: View {
    @Environment(AppModel.self) private var model
    var pluginID: String
    var version: PluginVersion
    var isInstalled: Bool
    @State private var isShowingChanges = false
    /// Nil until the user asks for them.
    @State private var changes: [FileDiff]?

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 9) {
                Text(version.number ?? "No number").fontWeight(.medium)
                if isInstalled {
                    PluginTag(text: "Installed")
                }
                Spacer(minLength: 8)
                Text(version.date.formatted(.relative(presentation: .named)))
                    .foregroundStyle(Theme.faint)
                    .tip(version.date.formatted(date: .long, time: .shortened))
            }
            .lineLimit(1)
            Text(version.note)
                .foregroundStyle(Theme.soft)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 16) {
                TextLink(isShowingChanges ? "Hide changes" : "Show changes") { isShowingChanges.toggle() }
                if !isInstalled {
                    TextLink("Go back to this version") { model.askToGoBack(to: version, of: pluginID) }
                }
            }
            .font(.system(size: 13))
            if isShowingChanges {
                if let changes {
                    PluginDiff(files: changes).padding(.top, 6)
                } else {
                    Spinner()
                }
            }
        }
        .padding(.vertical, 16)
        .task(id: isShowingChanges) {
            guard isShowingChanges && changes == nil else {
                return
            }
            changes = await model.changes(in: version, of: pluginID)
            if changes == nil && !Task.isCancelled {
                isShowingChanges = false
            }
        }
    }
}

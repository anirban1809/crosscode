import CrosscodeCore
import SwiftUI

/// The installed plugins, and the ones that the user is making.
struct PluginsView: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays

    var body: some View {
        PageLayout(title: "Plugins") {
            Button("New plugin") { model.page = .newPlugin }
                .buttonStyle(MainButtonStyle(isPrimary: true))
        } content: {
            if model.plugins.installed.isEmpty && openDrafts.isEmpty {
                Text("Plugins are small apps inside Crosscode. Say what you need, and your agent makes one.")
                    .foregroundStyle(Theme.soft)
            }
            if !model.plugins.installed.isEmpty {
                section("Installed") {
                    ForEach(model.plugins.installed) { installedRow($0) }
                }
            }
            if !openDrafts.isEmpty {
                section("Drafts") {
                    ForEach(openDrafts) { draftRow($0) }
                }
            }
        }
    }

    /// A draft that was installed is shown as the installed plugin. "Edit" opens it again.
    private var openDrafts: [PluginDraft] {
        return model.pluginDrafts.filter { $0.installedID == nil }
    }

    private func section<Rows: View>(_ title: String, @ViewBuilder rows: () -> Rows) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(title).font(.system(size: 15, weight: .semibold)).padding(.bottom, 14)
            rows()
            HorizontalLine()
        }
    }

    private func installedRow(_ plugin: InstalledPlugin) -> some View {
        let manifest = plugin.package?.manifest
        return PluginPageRow(
            manifest: manifest, name: plugin.name, details: plugin.problem ?? manifest?.description ?? "",
            hasProblem: plugin.problem != nil, note: manifest?.mentionText ?? "",
            onOpen: { model.openPluginInfo(plugin.id) }
        ) {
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
                .buttonStyle(MainButtonStyle())
                .disabled(plugin.package == nil)
        }
    }

    private func draftRow(_ draft: PluginDraft) -> some View {
        // A draft that is not finished yet may have no readable plugin.json.
        let manifest = try? PluginPackage.read(draft.folder).manifest
        let title = model.session(draft.sessionID)?.title ?? "New plugin"
        return PluginPageRow(
            manifest: manifest, name: manifest?.name ?? title, details: manifest?.description ?? "Not finished yet",
            note: model.isWorking(draft.sessionID) ? "Working" : "",
            onOpen: { model.openPluginDraft(draft.id) }
        ) {
            MenuButton(name: "More for \(title)", alignsRight: true) {
                [MenuItem(title: "Delete...", isDestructive: true) { askToDelete(draft, name: manifest?.name ?? title) }]
            } label: {
                Image(systemName: "ellipsis").font(.system(size: 14))
            }
            Button("Continue") { model.openPluginDraft(draft.id) }
                .buttonStyle(MainButtonStyle())
        }
    }

    private func askToDelete(_ draft: PluginDraft, name: String) {
        overlays.question = Overlays.Question(
            title: "Delete the draft of \(name)?",
            message: "This deletes its files and its conversation. You can't undo this.",
            confirmTitle: "Delete", isDestructive: true
        ) { _ in
            model.removePluginDraft(draft)
        }
    }
}

extension Overlays.Question {
    /// Asks whether to remove an installed plugin.
    @MainActor
    static func removing(_ plugin: InstalledPlugin, model: AppModel) -> Overlays.Question {
        return Overlays.Question(
            title: "Remove \(plugin.name)?",
            message: "This also deletes what the plugin saved and all of its versions. "
                + "If you made it here, its draft stays.",
            confirmTitle: "Remove", isDestructive: true
        ) { _ in
            model.removePlugin(plugin.id)
        }
    }
}

private struct PluginPageRow<Buttons: View>: View {
    var manifest: PluginManifest?
    var name: String
    var details: String
    var hasProblem = false
    var note: String
    /// Runs when the user clicks on the row.
    var onOpen: () -> Void
    @ViewBuilder var buttons: Buttons

    var body: some View {
        VStack(spacing: 0) {
            HorizontalLine()
            HStack(spacing: 14) {
                Button(action: onOpen) { information }.buttonStyle(.plain)
                buttons
            }
            .lineLimit(1)
            .frame(height: 74)
        }
    }

    private var information: some View {
        HStack(spacing: 14) {
            PluginIcon(manifest: manifest)
            VStack(alignment: .leading, spacing: 5) {
                HStack(spacing: 9) {
                    Text(name).fontWeight(.medium)
                    if manifest?.kind == .chat {
                        PluginTag(text: "Chat")
                    }
                }
                Text(details)
                    .foregroundStyle(hasProblem ? Theme.bad : Theme.soft)
                    .tip(details)
            }
            Spacer(minLength: 12)
            Text(note).font(Theme.code(12)).foregroundStyle(Theme.faint)
        }
        .frame(maxHeight: .infinity)
        // The empty space between the texts belongs to the button too.
        .contentShape(Rectangle())
    }
}

/// Asks what a new plugin should do.
struct NewPluginView: View {
    @Environment(AppModel.self) private var model
    @State private var message = ""
    @State private var images: [DraftImage] = []
    @State private var agent: AgentChoice?
    @State private var projectID: UUID?

    private let ideas = [
        "Write release notes from my commits, for users or for developers",
        "List all TODO comments in this project, and let me open them",
        "Run my tests and show which ones failed",
        "Show my open pull requests on GitHub with the gh command"
    ]

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            Spacer().frame(maxHeight: 70)
            Text("What should your plugin do?").font(.system(size: 24, weight: .semibold)).padding(.bottom, 4)
            Composer(
                message: $message, images: $images,
                placeholder: "Describe what you want to see and do",
                agent: agent ?? model.newSessionAgent, canSend: isReady, minLines: 3, opensListsAbove: false,
                onChooseAgent: { agent = $0 },
                onSend: start)
            HStack(spacing: 10) {
                Text("Try it with").foregroundStyle(Theme.soft)
                PluginProjectMenu(projectID: projectID) { projectID = $0 }
            }
            .padding(.horizontal, 8)
            VStack(alignment: .leading, spacing: 4) {
                Text("Ideas").font(.system(size: 12.5)).foregroundStyle(Theme.faint).padding(.bottom, 4)
                ForEach(ideas, id: \.self) { idea in
                    Button(idea) { message = idea }
                        .buttonStyle(QuietButtonStyle())
                        .padding(.leading, -8)
                }
            }
            .padding(.leading, 8)
            .padding(.top, 14)
            Spacer(minLength: 0)
        }
        .font(.system(size: 13.5))
        .frame(maxWidth: Layout.columnWidth)
        .padding(.horizontal, Layout.columnMargin)
        .padding(.top, Layout.topBarHeight)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .overlay(alignment: .top) { WindowDragArea().frame(height: Layout.topBarHeight) }
        .onAppear { projectID = model.newSession.projectID }
    }

    private var isReady: Bool {
        guard let agent = agent ?? model.newSessionAgent else {
            return false
        }
        return model.harness(agent.harness)?.isReady == true
    }

    private func start() {
        model.startPlugin(
            message: message, images: images, agent: agent ?? model.newSessionAgent, previewProjectID: projectID)
    }
}

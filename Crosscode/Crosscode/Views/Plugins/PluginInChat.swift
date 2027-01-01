import CrosscodeCore
import SwiftUI

/// A plugin between the messages of a chat. The user works with it right there.
struct PluginInChat: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    var item: ChatItem
    var use: PluginUse

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            heading
            if let package = plugin?.package {
                switch package.manifest.kind {
                case .ui:
                    if let run {
                        content { PluginRunView(run: run, fixTitle: "Start again") { _ in start() } }
                    }
                case .chat:
                    content {
                        PluginForm(package: package, session: session, canSend: !model.isWorking(session.id)) { answers in
                            model.sendForm(of: package, answers: answers, item: item, sessionID: session.id)
                        }
                    }
                }
            } else {
                content { Text(plugin?.problem ?? "This plugin is not installed any more.").foregroundStyle(Theme.soft) }
            }
        }
        .font(.system(size: 13.5))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Plugin: \(use.name)")
    }

    private var plugin: InstalledPlugin? { return model.installedPlugin(use.pluginID) }
    /// Nil after a restart of the app, until the user opens the plugin again.
    private var run: PluginRun? { return model.plugins.runsInChats[item.id] }

    private var heading: some View {
        HStack(spacing: 10) {
            PluginIcon(manifest: plugin?.package?.manifest, size: 26)
            Text(plugin?.name ?? use.name).fontWeight(.semibold).layoutPriority(1)
            Text(use.request).foregroundStyle(Theme.soft).tip(use.request)
            Spacer(minLength: 8)
            if run == nil && plugin?.package?.manifest.kind == .ui {
                Button("Open again", action: start).buttonStyle(QuietButtonStyle())
            }
            Button {
                model.closeInChat(item, sessionID: session.id)
            } label: {
                Image(systemName: "xmark").font(.system(size: 11, weight: .medium))
            }
            .buttonStyle(QuietButtonStyle())
            .tip("Remove from this chat")
            .accessibilityLabel("Remove \(use.name) from this chat")
        }
        .lineLimit(1)
        .padding(.leading, Layout.cardMargin)
        .padding(.trailing, 10)
        .frame(height: 50)
    }

    @ViewBuilder
    private func content(@ViewBuilder _ content: () -> some View) -> some View {
        HorizontalLine()
        content()
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(Layout.cardMargin)
    }

    private func start() {
        model.runInChat(item.id, sessionID: session.id)
    }
}

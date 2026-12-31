import CrosscodeCore
import SwiftUI

struct MainView: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    @AppStorage(AppSettings.sidebarWidth) private var sidebarWidth = Layout.sidebarWidth

    var body: some View {
        ZoomedContent { size in
            layers(windowWidth: size.width)
        }
        .background(WindowSetup())
        .onChange(of: model.page) { overlays.closePopup() }
        .onChange(of: isShowingDialog) { overlays.isShowingDialog = isShowingDialog }
    }

    private func layers(windowWidth: Double) -> some View {
        ZStack {
            HStack(spacing: 0) {
                SidebarView()
                    .frame(width: min(sidebarWidth, windowWidth * Layout.largestSidebarShare))
                ResizableLine(resizedSide: .left, size: $sidebarWidth, range: Layout.sidebarRange)
                content
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            // Also keeps the Return and Escape keys for the dialog.
            .disabled(isShowingDialog)
            if isShowingDialog {
                DialogLayer { dialog }
            }
            OverlayLayer()
        }
        .coordinateSpace(.named(Overlays.windowSpace))
        .background(TintedBackground(color: Theme.window, brightCorner: .topTrailing))
        .foregroundStyle(Theme.ink)
        .tint(Theme.good)
    }

    private var isShowingDialog: Bool {
        let hasSheet = model.sheet != nil || model.installation != nil || model.agentSignIn.phase != nil
        let hasQuestion = overlays.question != nil || model.plugins.installation != nil
        return hasSheet || hasQuestion || model.errorMessage != nil
    }

    /// An error comes first, because it may be about the dialog behind it.
    @ViewBuilder
    private var dialog: some View {
        if let errorMessage = model.errorMessage {
            ErrorView(message: errorMessage) { model.errorMessage = nil }
        } else if let question = overlays.question {
            QuestionView(question: question)
        } else if let installation = model.plugins.installation {
            InstallPluginView(installation: installation)
        } else if let installation = model.installation {
            InstallView(installation: installation)
        } else if let phase = model.agentSignIn.phase {
            SignInView(signIn: model.agentSignIn, phase: phase)
        } else if model.sheet == .newProject {
            NewProjectView()
        }
    }

    @ViewBuilder
    private var content: some View {
        switch model.page {
        case .newSession, .session:
            TerminalSplit { conversations }
        case .projects:
            ProjectsView()
        case .environment(let projectID, let environment):
            EnvironmentView(projectID: projectID, environment: environment)
        case .importProjects:
            ImportView()
        case .skills:
            SkillsView(browser: model.skillBrowser)
        case .plugins:
            PluginsView()
        case .newPlugin:
            NewPluginView()
        case .plugin(let id):
            PluginPage(pluginID: id)
        case .pluginInfo(let id):
            PluginInfoView(pluginID: id).id(id)
        case .pluginDraft(let id):
            if let draft = model.pluginDraft(id), let session = model.session(draft.sessionID) {
                PluginBuilder(draft: draft, session: session).id(draft.id)
            }
        case .settings(let settingsPage):
            SettingsView(page: settingsPage)
        }
    }

    @ViewBuilder
    private var conversations: some View {
        switch model.view {
        case .code:
            CodeView(code: model.code)
        case .chat:
            if let session = model.selectedSession {
                SessionView(session: session)
                    // A new identity makes the chat start at its own latest message.
                    .id(session.id)
            } else {
                NewSessionView()
            }
        }
    }
}

/// Gives the window a tall top bar, so the round window buttons line up with
/// the title of the session.
private struct WindowSetup: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView {
        return WindowSetupView()
    }

    func updateNSView(_ view: NSView, context: Context) {}

    private final class WindowSetupView: NSView {
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            guard let window, window.toolbar == nil else {
                return
            }
            window.toolbar = NSToolbar()
            // With the taller style, macOS covers the top bars with a blur that takes their clicks.
            window.toolbarStyle = .unifiedCompact
            window.titlebarSeparatorStyle = .none
        }
    }
}

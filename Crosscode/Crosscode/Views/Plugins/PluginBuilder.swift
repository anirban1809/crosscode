import CrosscodeCore
import SwiftUI

/// The page on which the user makes a plugin: the chat with the agent on the left, and the plugin on the right.
struct PluginBuilder: View {
    @Environment(AppModel.self) private var model
    var draft: PluginDraft
    var session: ChatSession
    @AppStorage(AppSettings.pluginPreviewWidth) private var previewWidth = Layout.pluginPreviewWidth

    private var isWorking: Bool { return model.isWorking(session.id) }

    var body: some View {
        @Bindable var plugins = model.plugins

        SideBySide(rightWidth: $previewWidth) {
            Conversation(session: session)
        } right: {
            VStack(spacing: 0) {
                HStack(spacing: 6) {
                    ChoiceBar(
                        name: "Part", choices: PluginBrowser.BuilderPart.allCases, selection: $plugins.builderPart,
                        height: 32
                    ) { $0.label }
                        .fixedSize()
                    Spacer(minLength: 0)
                    Button("Install") {
                        if let package = model.plugins.preview.package {
                            model.plugins.installation = PluginBrowser.Installation(package: package)
                        }
                    }
                        .buttonStyle(MainButtonStyle(isPrimary: true))
                        .fixedSize()
                        .disabled(!canInstall)
                        .tip(canInstall ? "" : "The preview has to work first")
                }
                .padding(.leading, 18)
                .padding(.trailing, 14)
                .frame(height: Layout.topBarHeight)
                .background(WindowDragArea())
                HorizontalLine()
                switch plugins.builderPart {
                case .preview: PluginPreview(draft: draft, session: session)
                case .files: PluginFiles(draft: draft)
                case .permissions: permissions
                }
            }
            .frame(maxHeight: .infinity, alignment: .top)
            .background(Theme.window)
        }
        .onAppear { model.reloadPluginPreview() }
        .onChange(of: isWorking) {
            if !isWorking {
                model.reloadPluginPreview()
            }
        }
    }

    /// A problem in one action, such as a program that is not installed, does not stop the user.
    private var canInstall: Bool {
        guard !isWorking, let package = model.plugins.preview.package else {
            return false
        }
        if package.manifest.kind == .chat {
            return true
        }
        return model.plugins.run?.view != nil && model.plugins.run?.hasEnded == false
    }

    @ViewBuilder
    private var permissions: some View {
        ScrollView {
            if let package = model.plugins.preview.package {
                PluginPermissionList(package: package).padding(Layout.sidePanelMargin)
            } else {
                Text("The permissions show up here once the plugin works.")
                    .foregroundStyle(Theme.soft)
                    .padding(Layout.sidePanelMargin)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .font(.system(size: 13.5))
    }
}

/// Shows the plugin as it will look, and runs it.
private struct PluginPreview: View {
    @Environment(AppModel.self) private var model
    var draft: PluginDraft
    var session: ChatSession

    private var isWorking: Bool { return model.isWorking(session.id) }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 4) {
                Text("Uses").font(.system(size: 13)).foregroundStyle(Theme.soft)
                PluginProjectMenu(projectID: draft.previewProjectID) { model.setPreviewProject($0, of: draft.id) }
                Spacer()
                Button {
                    model.reloadPluginPreview(isForced: true)
                } label: {
                    Image(systemName: "arrow.clockwise").font(.system(size: 12, weight: .medium))
                }
                .buttonStyle(QuietButtonStyle())
                .disabled(isWorking)
                .tip("Start again")
                .accessibilityLabel("Start the preview again")
            }
            .padding(.horizontal, 18)
            .frame(height: 44)
            ScrollView {
                content
                    .padding(20)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.border) }
                    .padding(.horizontal, 18)
                    .padding(.bottom, 18)
            }
        }
        .font(.system(size: 13.5))
    }

    @ViewBuilder
    private var content: some View {
        switch model.plugins.preview {
        case .empty:
            HStack(spacing: 10) {
                if isWorking {
                    Spinner()
                }
                Text(isWorking ? "Your agent is making the plugin." : "The plugin shows up here once your agent has made it.")
                    .foregroundStyle(Theme.soft)
            }
        case .broken(let message):
            let problem = PluginProblem(message: message)
            PluginProblemView(
                title: "The preview can't be shown", problem: problem, fixTitle: "Fix this", isFixEnabled: !isWorking
            ) {
                model.askToFix(problem, in: draft)
            }
        case .ready(let package):
            VStack(alignment: .leading, spacing: 20) {
                PluginHeading(manifest: package.manifest)
                if let run = model.plugins.run {
                    PluginRunView(run: run, fixTitle: "Fix this", isFixEnabled: !isWorking) { problem in
                        model.askToFix(problem, in: draft)
                    }
                } else if package.manifest.kind == .chat {
                    PluginForm(package: package, projectID: draft.previewProjectID, buttonTitle: "Try it in a new session")
                        // New questions need new, empty answers.
                        .id(package.manifest.questions.map { $0.label })
                }
            }
        }
    }
}

/// The files that the agent wrote. They can only be read here.
private struct PluginFiles: View {
    @Environment(AppModel.self) private var model
    var draft: PluginDraft
    @State private var texts: [String: String] = [:]
    private let names = PluginPackage.allFiles

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                if texts.isEmpty {
                    Text("There are no files yet.").foregroundStyle(Theme.soft)
                }
                ForEach(names.filter { texts[$0] != nil }, id: \.self) { name in
                    VStack(alignment: .leading, spacing: 10) {
                        HStack(spacing: 8) {
                            FileIcon(path: name)
                            Text(name).font(Theme.code(12.5, weight: .medium))
                        }
                        Text(texts[name] ?? "")
                            .font(Theme.code(12))
                            .lineSpacing(3)
                            .textSelection(.enabled)
                            .padding(14)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: 8))
                    }
                }
                Button("Show in Finder") { model.showInFinder(path: draft.folder.path) }
                    .buttonStyle(MainButtonStyle())
            }
            .font(.system(size: 13.5))
            .padding(Layout.sidePanelMargin)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .onAppear(perform: readFiles)
        .onChange(of: model.isWorking(draft.sessionID)) { readFiles() }
    }

    private func readFiles() {
        texts = [:]
        for name in names {
            // No plugin has all of these files.
            texts[name] = try? String(contentsOf: draft.folder.appendingPathComponent(name), encoding: .utf8)
        }
    }
}

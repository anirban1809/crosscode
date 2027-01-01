import CrosscodeCore
import SwiftUI

/// The chat view of a session, with its changes on the right.
struct SessionView: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    @AppStorage(AppSettings.changesWidth) private var changesWidth = Layout.changesWidth

    var body: some View {
        let isRightShown = model.isShowingChanges || model.plugins.isPanelOpen
        SideBySide(isRightShown: isRightShown, rightWidth: $changesWidth) {
            Conversation(session: session)
        } right: {
            if model.plugins.isPanelOpen {
                PluginPanel()
            } else {
                ChangesPanel(session: session)
            }
        }
    }
}

/// The messages of one session, with the box to answer. Both views use it.
struct Conversation: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession

    var body: some View {
        VStack(spacing: 0) {
            topBar
            // The bar of the open file next to it has a line too.
            if isInCodeView {
                HorizontalLine()
            }
            ChatView(session: session)
            permissionCard
            composer
            bottomRow
        }
    }

    private var isInCodeView: Bool { return model.view == .code }

    private var topBar: some View {
        HStack(spacing: 10) {
            if isInCodeView {
                Button {
                    model.openNewSession()
                } label: {
                    Image(systemName: "chevron.left").font(.system(size: 12, weight: .semibold))
                }
                .buttonStyle(QuietButtonStyle())
                .tip("All threads")
                .accessibilityLabel("All threads")
            }
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 10) {
                    if !isInCodeView {
                        Image(systemName: "folder").font(.system(size: 13)).foregroundStyle(Theme.soft)
                    }
                    title
                    Text(place).font(.system(size: 13)).foregroundStyle(Theme.soft)
                }
                title
            }
            // Lets a drag that starts on the text move the window.
            .allowsHitTesting(false)
            Spacer(minLength: 12)
            if hasChangesButton {
                Button {
                    model.showChanges()
                } label: {
                    HStack(spacing: 7) {
                        Text("Changes")
                        ChangeCounts(files: model.files.map { ChangedFile($0) })
                    }
                }
                .buttonStyle(MainButtonStyle())
            }
            TerminalButton()
        }
        .lineLimit(1)
        .padding(.leading, isInCodeView ? 12 : Layout.columnMargin)
        .padding(.trailing, 14)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea().tip(workPlace))
    }

    /// The code view has less room, so there the button waits until there is something to see.
    private var hasChangesButton: Bool {
        // A plugin that the user is making shows its files next to the chat.
        if model.areChangesOnScreen || model.pluginDraft(of: session.id) != nil {
            return false
        }
        return !isInCodeView || !model.files.isEmpty
    }

    private var title: some View {
        Text(session.title).font(.system(size: 14, weight: .semibold))
    }

    private var workPlace: String {
        guard let workspace = session.workspace else {
            return ""
        }
        return workspace.isProjectFolder ? "Works in your project folder" : workspace.branchName
    }

    private var place: String {
        let projectName = model.project(session.projectID)?.name ?? "Removed project"
        guard let environment = model.environment(for: session) else {
            return projectName
        }
        return "\(projectName), \(environment.name)"
    }

    private var composer: some View {
        let isWorking = model.isWorking(session.id)
        return Composer(
            message: draft,
            images: draftImages,
            placeholder: placeholder,
            agent: session.agent,
            permissions: PermissionChoice(
                sessionMode: session.mode, mode: session.permissionMode ?? .standard,
                onChoose: { model.setPermissionMode($0, for: session.id) }),
            attachedCode: model.rewoundCode[session.id],
            attachedText: model.attachedText[session.id],
            isWorking: isWorking,
            onChooseAgent: { model.setAgent($0, for: session.id) },
            onSend: {
                let message = draft.wrappedValue
                let images = draftImages.wrappedValue
                let quote = model.attachedText[session.id]
                let code = model.rewoundCode[session.id]
                model.drafts[session.id] = nil
                model.draftImages[session.id] = nil
                model.clearSelectedText(in: session.id)
                model.detachText(in: session.id)
                model.detachRewoundCode(in: session.id)
                let openFile = quote == nil && code == nil ? model.openFile : nil
                model.send(message, images: images, to: session.id, about: code, quote: quote, openFile: openFile)
            },
            onOpenPlugin: { model.openInChat($0, sessionID: session.id) },
            onStop: { model.stop(session.id) },
            onDetachCode: { model.detachRewoundCode(in: session.id) },
            onDetachText: { model.detachText(in: session.id) }
        )
        .frame(maxWidth: Layout.columnWidth)
        .padding(.horizontal, Layout.columnMargin)
        .padding(.top, 12)
    }

    @ViewBuilder
    private var permissionCard: some View {
        let requests = model.permissionRequests[session.id] ?? []
        if let request = requests.first {
            PermissionCard(request: request, waitingCount: requests.count - 1) { answer in
                model.answer(request, with: answer, in: session.id)
            }
            .frame(maxWidth: Layout.columnWidth)
            .padding(.horizontal, Layout.columnMargin)
            .padding(.top, 12)
        }
    }

    @ViewBuilder
    private var bottomRow: some View {
        // Nothing is known before the first answer.
        if let contextUsage = session.contextUsage {
            ContextMeter(usage: contextUsage)
                .padding(.horizontal, 8)
                .frame(maxWidth: Layout.columnWidth, alignment: .trailing)
                .padding(.horizontal, Layout.columnMargin)
                .padding(.vertical, 6)
        } else {
            Spacer().frame(height: 18)
        }
    }

    private var draft: Binding<String> {
        return Binding(
            get: { model.drafts[session.id] ?? "" },
            set: { model.drafts[session.id] = $0 }
        )
    }

    private var draftImages: Binding<[DraftImage]> {
        return Binding(
            get: { model.draftImages[session.id] ?? [] },
            set: { model.draftImages[session.id] = $0 }
        )
    }

    private var placeholder: String {
        guard session.mode == .steps, let plan = session.activePlan, let stepIndex = plan.currentStepIndex else {
            return "Reply to \(session.agent.harness.name)"
        }
        if plan.steps[stepIndex].status == .review {
            return "Ask for a change to step \(stepIndex + 1), or accept it"
        }
        return "Start step \(stepIndex + 1) above, or ask for a different plan"
    }
}

struct ChangeCounts: View {
    var files: [ChangedFile]

    var body: some View {
        let added = files.reduce(0) { $0 + $1.addedCount }
        let removed = files.reduce(0) { $0 + $1.removedCount }
        HStack(spacing: 6) {
            if added > 0 {
                Text("+\(added)").foregroundStyle(Theme.good)
            }
            if removed > 0 {
                Text("-\(removed)").foregroundStyle(Theme.bad)
            }
        }
        .font(Theme.code(12.5, weight: .medium))
    }
}

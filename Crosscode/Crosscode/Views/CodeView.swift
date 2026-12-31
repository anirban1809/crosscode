import AppKit
import CrosscodeCore
import SwiftUI

/// Code on the left, and a chat on the right. Selecting lines starts a new thread about them.
struct CodeView: View {
    @Environment(AppModel.self) private var model
    var code: CodeBrowser
    @AppStorage(AppSettings.codeChatWidth) private var chatWidth = Layout.codeChatWidth

    var body: some View {
        SideBySide(rightWidth: $chatWidth) {
            if let session = model.selectedSession, model.areChangesOnScreen {
                ChangesPanel(session: session)
            } else {
                CodeReader(code: code)
            }
        } right: {
            // Selected lines come first. The open thread comes back when they are cleared.
            if let session = model.selectedSession, model.attachedCode == nil {
                Conversation(session: session)
                    // A new identity makes the chat start at its own latest message.
                    .id(session.id)
            } else {
                NewThread(code: code)
            }
        }
    }
}

/// The start of a thread, with the earlier threads of this project above it.
private struct NewThread: View {
    @Environment(AppModel.self) private var model
    var code: CodeBrowser

    var body: some View {
        @Bindable var model = model

        VStack(spacing: 0) {
            HStack {
                Text("New thread")
                    .font(.system(size: 14.5, weight: .semibold))
                    // Lets a drag that starts on the text move the window.
                    .allowsHitTesting(false)
                Spacer()
                TerminalButton()
            }
            .padding(.leading, Layout.sidePanelMargin)
            .padding(.trailing, 14)
            .frame(height: Layout.topBarHeight)
            .background(WindowDragArea())
            HorizontalLine()
            threads
            Composer(
                message: $model.newSession.message,
                images: $model.newSession.images,
                placeholder: placeholder,
                agent: model.newSessionAgent,
                attachedCode: model.attachedCode,
                attachedText: model.newSession.handoff?.quote,
                // Otherwise the keyboard stays in the code, so that copying selected lines works.
                takesFocus: model.newSession.handoff != nil,
                canSend: code.place != nil && model.isAgentReady,
                minLines: 2,
                onChooseAgent: { model.newSession.agent = $0 },
                onSend: { model.startNewSession() },
                onOpenPlugin: { model.startNewSession(with: $0) },
                onDetachCode: { code.select(nil) },
                onDetachText: { model.discardHandoff() }
            )
            .padding(.horizontal, Layout.sidePanelMargin)
            .padding(.top, 12)
            // A narrow panel has no room for all the names.
            ViewThatFits(in: .horizontal) {
                choices(showsBranch: true, showsWorkPlace: true)
                choices(showsBranch: true, showsWorkPlace: false)
                choices(showsBranch: false, showsWorkPlace: false)
            }
            .padding(.horizontal, Layout.sidePanelMargin)
            .padding(.vertical, 10)
        }
    }

    private func choices(showsBranch: Bool, showsWorkPlace: Bool) -> some View {
        let project = model.project(code.place?.projectID)
        return HStack {
            PermissionMenu(
                agent: model.newSessionAgent, sessionMode: model.newSessionMode,
                choice: model.newSessionPermissionMode, opensAbove: true,
                onChoose: { model.newSession.permissionMode = $0 })
            Spacer(minLength: 0)
            BranchMenu(project: project, opensAbove: true, showsName: showsBranch)
            WorkPlaceMenu(project: project, opensAbove: true, showsName: showsWorkPlace)
        }
    }

    private var threads: some View {
        let sessions = model.library.sessions.filter { $0.projectID == code.place?.projectID }
        return ScrollView {
            LazyVStack(alignment: .leading, spacing: 3) {
                Text(sessions.isEmpty ? "Select lines in the code to start a thread about them." : "Earlier threads")
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.soft)
                    .padding(.horizontal, 8)
                    .padding(.bottom, 6)
                ForEach(sessions.withSubSessionsBelowMainSessions()) { listed in
                    SessionRow(session: listed.session, isSubSession: listed.isSubSession)
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 18)
        }
        .frame(maxHeight: .infinity)
    }

    private var placeholder: String {
        if model.newSession.handoff != nil {
            return "Say what to do with the selected text"
        }
        if let selection = model.attachedCode {
            return "Ask about \(selection.place)"
        }
        if let openFile = model.openFile {
            return "Ask about \(FileTree.name(of: openFile.path))"
        }
        return "Ask about this project"
    }
}

/// One file. The user can edit it, and select lines in it.
private struct CodeReader: View {
    @Environment(AppModel.self) private var model
    var code: CodeBrowser
    @AppStorage(AppSettings.codeTextSize) private var textSize = AppSettings.standardCodeTextSize

    var body: some View {
        VStack(spacing: 0) {
            topBar
            HorizontalLine()
            if let problem = code.saveProblem {
                SaveProblemBar(code: code, problem: problem)
            }
            if let server = code.help.offeredServer {
                ServerOfferBar(help: code.help, server: server)
            }
            if let file = code.file {
                CodeTextView(
                    code: code, file: file, canEdit: readOnlyReason == nil, textSize: textSize,
                    colorScheme: ChosenColorScheme.shared.scheme
                )
                    .rightClickMenu { menu(for: file) }
                    .overlay(alignment: .topLeading) {
                        CodeHelpLayer(help: code.help) { code.chosenSuggestion = $0 }
                    }
            } else {
                Text(code.fileProblem ?? "Choose a file on the left, or search for some code.")
                    .font(.system(size: 13.5))
                    .foregroundStyle(Theme.soft)
                    .multilineTextAlignment(.center)
                    .padding(Layout.sidePanelMargin)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        // No green glow behind code, so its colors stay easy to tell apart.
        .background(Theme.window)
    }

    private var topBar: some View {
        HStack(spacing: 8) {
            FileTabBar(code: code).layoutPriority(1)
            Spacer(minLength: 12)
            if let readOnlyReason {
                Text("Read only").foregroundStyle(Theme.soft).fixedSize().tip(readOnlyReason)
            } else if hasRoomForHint && code.file != nil && !code.isAskingAboutSelection {
                Text("Select lines to start a thread")
                    .foregroundStyle(Theme.faint)
                    .allowsHitTesting(false)
            }
            CodeHelpButton(code: code).fixedSize()
        }
        .font(.system(size: 12.5))
        .lineLimit(1)
        .padding(.horizontal, 14)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea())
    }

    /// More than one tab needs the whole top bar.
    private var hasRoomForHint: Bool { return code.tabs.paths.count == 1 }

    /// Nil when the user can edit the file.
    private var readOnlyReason: String? {
        if let reason = code.file?.readOnlyReason {
            return reason
        }
        return model.isAgentUsingCodeFolder ? "An agent is working in this folder. You can edit when it is done." : nil
    }

    private func menu(for file: CodeFile) -> [MenuItem] {
        var items: [MenuItem] = []
        if let selectedLines = code.selectedLines {
            let selection = file.selection(selectedLines)
            items.append(MenuItem(title: "Copy \(selection.place)") { copy(selection.text) })
        }
        if code.help.canFindDefinitions {
            // The pointer moves to the menu, so remember where it was.
            let pointer = code.pointer
            items.append(MenuItem(title: "Go to definition") { code.goToDefinition(at: pointer) })
        }
        if code.canGoBack {
            items.append(MenuItem(title: "Go back") { code.goBack() })
        }
        items.append(MenuItem(title: "Copy file path") { copy(file.path) })
        items.append(MenuItem(title: "Show in Finder") { model.showInFinder(file) })
        return items
    }

    private func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }
}

/// Asks what to do with edits that could not be saved.
private struct SaveProblemBar: View {
    var code: CodeBrowser
    var problem: String

    var body: some View {
        HStack(spacing: 10) {
            Text(problem)
                .font(.system(size: 13))
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 12)
            Button("Discard my edits") { code.discardEdits() }
            Button("Save my version") { code.save(replacesOtherVersion: true) }
        }
        .buttonStyle(MainButtonStyle())
        .padding(.leading, Layout.sidePanelMargin)
        .padding(.trailing, 14)
        .padding(.vertical, 9)
        .background(Theme.note)
        .overlay(alignment: .bottom) { HorizontalLine(color: Theme.noteLine) }
    }
}

/// Offers to install the language server that the open file needs.
private struct ServerOfferBar: View {
    @Environment(AppModel.self) private var model
    var help: CodeHelp
    var server: LanguageServerKind

    var body: some View {
        HStack(spacing: 10) {
            Text("Install the \(server.languageName) language server to see mistakes and suggestions.")
                .font(.system(size: 13))
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 12)
            Button("Don't ask again") { help.hideServerOffer(for: server) }
            Button("Install...") { model.offerInstallation(of: server) }
                .accessibilityLabel("Install \(server.languageName) language server")
        }
        .buttonStyle(MainButtonStyle())
        .padding(.leading, Layout.sidePanelMargin)
        .padding(.trailing, 14)
        .padding(.vertical, 9)
        .background(Theme.note)
        .overlay(alignment: .bottom) { HorizontalLine(color: Theme.noteLine) }
    }
}

/// Shows what the language server is doing. Its menu lists the problems in the file.
private struct CodeHelpButton: View {
    @Environment(AppModel.self) private var model
    var code: CodeBrowser

    var body: some View {
        if code.help.status != .none {
            MenuButton(name: "Language server", width: 420, alignsRight: true) {
                return items
            } label: {
                HStack(spacing: 6) {
                    if let color {
                        Circle().fill(color).frame(width: 7, height: 7)
                    }
                    MenuLabel(title: title)
                }
            }
        }
    }

    private var problems: [CodeProblem] { return code.help.problems }

    private var title: String {
        switch code.help.status {
        case .none:
            return ""
        case .notInstalled(let kind):
            return "No help for \(kind.languageName)"
        case .starting(let languageName):
            return "Starting \(languageName)"
        case .failed:
            return "Language server stopped"
        case .ready(let serverName):
            if problems.isEmpty {
                return serverName
            }
            return problems.count == 1 ? "1 problem" : "\(problems.count) problems"
        }
    }

    private var color: Color? {
        switch code.help.status {
        case .failed: return Theme.bad
        case .ready: return problems.min { $0.severity.rawValue < $1.severity.rawValue }?.severity.color
        case .none, .notInstalled, .starting: return nil
        }
    }

    private var items: [MenuItem] {
        switch code.help.status {
        case .none:
            return []
        case .starting(let languageName):
            return [.heading("Reading the \(languageName) code of this project")]
        case .notInstalled(let kind):
            return [
                .heading("The \(kind.languageName) language server is not installed"),
                MenuItem(title: "Install...") { model.offerInstallation(of: kind) },
                MenuItem(title: "Look for it again") { code.help.restartServer() }
            ]
        case .failed(let reason):
            return [MenuItem(title: "Start it again", details: reason) { code.help.restartServer() }]
        case .ready(let serverName):
            var items: [MenuItem] = []
            for problem in problems {
                let firstLine = problem.message.components(separatedBy: "\n")[0]
                items.append(MenuItem(title: firstLine, details: "Line \(problem.lineNumber)") {
                    code.showLine(problem.lineNumber)
                })
            }
            items.append(problems.isEmpty ? .heading("\(serverName) found no problems") : .line())
            items.append(MenuItem(title: "Restart \(serverName)") { code.help.restartServer() })
            return items
        }
    }
}

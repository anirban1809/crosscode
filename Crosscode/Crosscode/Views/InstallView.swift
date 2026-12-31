import AppKit
import CrosscodeCore
import SwiftUI

/// Shows the exact install command, and runs it only after the user agrees.
struct InstallView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    var installation: AppModel.Installation

    private var name: String { return installation.recipe.target.name }

    var body: some View {
        SheetLayout(title: title) {
            content
        } buttons: {
            TextLink("Official instructions") { openURL(installation.recipe.instructionsPage) }
                .font(.system(size: 13))
            Spacer()
            buttons
        }
    }

    private var title: String {
        switch installation.phase {
        case .asking: return "Install \(name)?"
        case .needsProgram(let program): return "Install \(program.name) first"
        case .running: return "Installing \(name)"
        case .finished: return finishesInAnotherWindow ? "macOS is installing the tools" : "\(name) is installed"
        case .failed: return "\(name) was not installed"
        }
    }

    private var finishesInAnotherWindow: Bool {
        switch installation.recipe.target {
        case .harness: return false
        case .languageServer(let server): return server.installation.finishesInAnotherWindow
        case .tool(let tool): return tool.installation.finishesInAnotherWindow
        }
    }

    /// What the command does to this Mac.
    private var effect: String {
        switch installation.recipe.target {
        case .harness:
            return "It downloads the program into your home folder and may add that folder to your Terminal settings. It doesn't need your Mac password."
        case .languageServer where finishesInAnotherWindow:
            return "macOS then opens its own window, where you can agree to download Apple's developer tools."
        case .languageServer:
            return "It downloads the program from the internet. It doesn't need your Mac password."
        case .tool where finishesInAnotherWindow:
            return "macOS then opens its own window, where you can agree to download Apple's developer tools. "
                + "Git, C and Swift all come with them."
        case .tool(let tool) where tool.setup != nil:
            return "It downloads \(tool.name) into your home folder. \(settingsEffect) It doesn't need your Mac password."
        case .tool:
            return "It downloads \(name) from the internet, and may change your Terminal settings so that they find it. "
                + "It doesn't need your Mac password."
        }
    }

    private var settingsEffect: String {
        guard let file = TerminalSettings.standard.changedFile else {
            return "Crosscode and its agents can then use it. Your Terminal needs its folder in the search path."
        }
        let shortFile = (file as NSString).abbreviatingWithTildeInPath
        return "Crosscode then adds it to \(shortFile), so that Terminal and agents can use it."
    }

    @ViewBuilder
    private var content: some View {
        switch installation.phase {
        case .asking:
            Text("Crosscode will run this install command:")
            CommandText(installation.recipe.command)
            Text(effect)
                .foregroundStyle(Theme.soft)
                .fixedSize(horizontal: false, vertical: true)
        case .needsProgram(let program):
            Text(explanation(of: program))
                .fixedSize(horizontal: false, vertical: true)
        case .running(let lastLine):
            HStack(spacing: 10) {
                Spinner()
                Text(lastLine).lineLimit(2).foregroundStyle(Theme.soft)
            }
        case .finished:
            finishedContent
        case .failed(let message):
            ScrollView {
                Text(message)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 140)
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func explanation(of program: NeededProgram) -> String {
        let start = "To install \(installation.recipe.target.nameInSentence), Crosscode needs \(program.name) on this Mac."
        if program.tool == nil {
            return start + " Install \(program.name) from its website, then try again."
        }
        return start + " It can install that for you first."
    }

    @ViewBuilder
    private var finishedContent: some View {
        switch installation.recipe.target {
        case .harness:
            Text("If you haven't used it on this Mac before, sign in first.")
        case .languageServer where finishesInAnotherWindow:
            Text("When its window says that it is done, choose \"Look for it again\" in the menu at the top right of the code.")
                .fixedSize(horizontal: false, vertical: true)
        case .languageServer:
            Text("Crosscode is starting it for the open file. The first time can take a moment.")
                .fixedSize(horizontal: false, vertical: true)
        case .tool where finishesInAnotherWindow:
            Text("Come back to Crosscode when its window says that it is done.")
                .fixedSize(horizontal: false, vertical: true)
        case .tool:
            VStack(alignment: .leading, spacing: 10) {
                Text("Agents can use it from now on. A terminal that is already open has to be opened again.")
                if let server = installation.nextServer {
                    Text("To also see mistakes and suggestions in the editor, add the \(server.languageName) language server.")
                        .foregroundStyle(Theme.soft)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private var buttons: some View {
        switch installation.phase {
        case .asking:
            Button("Cancel") { model.closeInstallation() }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            Button("Install") { model.confirmInstallation() }
                .buttonStyle(MainButtonStyle(isPrimary: true))
        case .needsProgram(let program):
            Button("Close") { model.closeInstallation() }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            if let tool = program.tool {
                Button("Install \(tool.name)") { model.offerInstallation(of: tool, before: installation.nextServer) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            } else {
                Button("Open website") { openURL(program.page) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            }
        case .running:
            Button("Stop") { model.closeInstallation() }
                .buttonStyle(MainButtonStyle())
        case .finished:
            if case .harness(let harness) = installation.recipe.target {
                Button("Sign in") {
                    closeFinishedInstallation()
                    model.signIn(to: harness)
                }
                .buttonStyle(MainButtonStyle())
            }
            if let server = installation.nextServer, !finishesInAnotherWindow {
                Button("Add language server") { model.offerInstallation(of: server) }
                    .buttonStyle(MainButtonStyle())
            }
            Button("Done") { closeFinishedInstallation() }
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
        case .failed:
            Button("Close") { model.closeInstallation() }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            Button("Try again") { model.confirmInstallation() }
                .buttonStyle(MainButtonStyle(isPrimary: true))
        }
    }

    private func closeFinishedInstallation() {
        model.closeInstallation()
        if case .harness = installation.recipe.target {
            model.refreshHarnesses()
        }
    }
}

/// A command with a button that copies it.
struct CommandText: View {
    var command: String

    init(_ command: String) {
        self.command = command
    }

    var body: some View {
        HStack(spacing: 10) {
            Text(command)
                .font(Theme.code(12.5))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
            Button {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(command, forType: .string)
            } label: {
                Image(systemName: "doc.on.doc")
            }
            .buttonStyle(.plain)
            .foregroundStyle(Theme.soft)
            .tip("Copy")
            .accessibilityLabel("Copy command")
        }
        .padding(12)
        .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: 8))
    }
}

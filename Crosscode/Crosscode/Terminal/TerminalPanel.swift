import AppKit
import CrosscodeCore
import SwiftUI

/// Puts the terminal next to the chat or the code, on the right or below.
struct TerminalSplit<Content: View>: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.terminalWidth) private var terminalWidth = Layout.terminalWidth
    @AppStorage(AppSettings.terminalHeight) private var terminalHeight = Layout.terminalHeight
    @ViewBuilder var content: Content

    var body: some View {
        GeometryReader { space in
            let isOnRight = model.terminals.place == .right && hasRoomOnRight(space.size.width)
            // Changing the direction of one layout, instead of using two, keeps the content
            // as it is. Otherwise the chat would scroll back to its last message.
            let layout = isOnRight ? AnyLayout(HStackLayout(spacing: 0)) : AnyLayout(VStackLayout(spacing: 0))
            layout {
                content.frame(maxWidth: .infinity, maxHeight: .infinity)
                if model.terminals.isShown {
                    if isOnRight {
                        let range = Layout.smallestPartWidth...(space.size.width - contentWidth)
                        ResizableLine(resizedSide: .right, size: $terminalWidth, range: range)
                        panel(isOnRight: true).frame(width: terminalWidth.limited(to: range))
                    } else {
                        let largest = max(space.size.height - Layout.smallestHeightAboveTerminal, Layout.smallestTerminalHeight)
                        let range = Layout.smallestTerminalHeight...largest
                        ResizableLine(resizedSide: .below, size: $terminalHeight, range: range)
                        panel(isOnRight: false).frame(height: terminalHeight.limited(to: range))
                    }
                }
            }
        }
    }

    private func panel(isOnRight: Bool) -> some View {
        return TerminalPanel(session: model.terminal, isOnRight: isOnRight)
    }

    /// In a small window with two parts already open, the terminal goes below them instead.
    private func hasRoomOnRight(_ width: Double) -> Bool {
        return width >= contentWidth + Layout.smallestPartWidth
    }

    /// The smallest width of what is next to the terminal.
    private var contentWidth: Double {
        let hasTwoParts = model.view == .code || (model.isShowingChanges && model.selectedSession != nil)
        return hasTwoParts ? 2 * Layout.smallestPartWidth : Layout.smallestPartWidth
    }
}

/// The terminal with its title and buttons.
private struct TerminalPanel: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    @AppStorage(AppSettings.terminalTextSize) private var textSize = AppSettings.standardTerminalTextSize
    var session: TerminalSession
    var isOnRight: Bool

    var body: some View {
        @Bindable var terminals = model.terminals

        VStack(spacing: 0) {
            header
            if isOnRight {
                HorizontalLine()
            }
            TerminalView(
                session: session, textSize: textSize, colorScheme: ChosenColorScheme.shared.scheme,
                isFocusRequested: $terminals.isFocusRequested, onRiskyPaste: askToPaste,
                onKeyboardChange: model.terminalKeyboardChanged
            )
            .rightClickMenu { menu }
            if session.hasEnded {
                endMessage
            }
        }
        // No green glow here, so that the colors of programs stay easy to tell apart.
        .background(Theme.window)
    }

    /// A session's own copy of a project has a folder name that means nothing to the user.
    private var title: String {
        if !session.programTitle.isEmpty {
            return session.programTitle
        }
        return model.terminalProject?.name ?? URL(fileURLWithPath: session.folder).lastPathComponent
    }

    private var header: some View {
        HStack(spacing: 2) {
            HStack(spacing: 8) {
                Image(systemName: "terminal").font(.system(size: 12)).foregroundStyle(Theme.soft)
                Text(title).font(.system(size: isOnRight ? 14.5 : 13, weight: .semibold))
            }
            // Lets a drag that starts on the text move the window.
            .allowsHitTesting(false)
            Spacer(minLength: 12)
            placeButton
            Button {
                model.terminals.isShown = false
            } label: {
                Image(systemName: "xmark").font(.system(size: 12, weight: .medium))
            }
            .buttonStyle(QuietButtonStyle())
            .tip("Hide. Programs keep running.")
            .accessibilityLabel("Hide the terminal")
        }
        .lineLimit(1)
        .truncationMode(.middle)
        .padding(.leading, 14)
        .padding(.trailing, 14)
        .frame(height: isOnRight ? Layout.topBarHeight : Layout.terminalBarHeight)
        .background {
            // Only the bar at the top of the window acts as its title bar.
            if isOnRight {
                WindowDragArea()
            }
        }
    }

    private var placeButton: some View {
        let newPlace: TerminalPlace = isOnRight ? .below : .right
        // The user already chose the right side, but the window is too small for it.
        let lacksRoom = !isOnRight && model.terminals.place == .right
        var title = newPlace == .right ? "Move to the right" : "Move below"
        if lacksRoom {
            title = "Make the window wider to have the terminal on the right"
        }
        return Button {
            model.terminals.move(to: newPlace)
        } label: {
            Image(systemName: newPlace == .right ? "rectangle.righthalf.inset.filled" : "rectangle.bottomhalf.inset.filled")
                .font(.system(size: 13))
        }
        .buttonStyle(QuietButtonStyle())
        .disabled(lacksRoom)
        .tip(title)
        .accessibilityLabel(title)
    }

    private var endMessage: some View {
        HStack(spacing: 12) {
            Text(session.problem ?? "The shell has ended.")
                .font(.system(size: 13))
                .foregroundStyle(session.problem == nil ? Theme.soft : Theme.bad)
            Spacer(minLength: 0)
            Button("Start again") { restart() }
                .buttonStyle(MainButtonStyle())
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
    }

    private var menu: [MenuItem] {
        let selectedText = session.engine?.selectedText()
        return [
            MenuItem(title: "Copy", isEnabled: selectedText != nil) { copy(selectedText ?? "") },
            MenuItem(title: "Paste", isEnabled: !session.hasEnded) { paste() },
            MenuItem(title: "Select all") { session.engine?.selectAll() },
            MenuItem(title: "Clear") { session.engine?.clear() },
            MenuItem.line(),
            MenuItem(title: "Restart the shell") { askToRestart() }
        ]
    }

    private func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    private func paste() {
        guard let text = NSPasteboard.general.string(forType: .string) else {
            return
        }
        if session.paste(text, isAllowedToRunCommands: false) == .needsPermission {
            askToPaste(text)
        }
    }

    private func askToPaste(_ text: String) {
        overlays.question = Overlays.Question(
            title: "Paste several lines?",
            message: "The running program may run each line as a command right away.",
            confirmTitle: "Paste",
            onConfirm: { _ in
                _ = session.paste(text, isAllowedToRunCommands: true)
                model.terminals.isFocusRequested = true
            }
        )
    }

    private func askToRestart() {
        if !session.isRunningProgram {
            restart()
            return
        }
        overlays.question = Overlays.Question(
            title: "Restart the shell?",
            message: "The program that is running in it will stop.",
            confirmTitle: "Restart",
            isDestructive: true,
            onConfirm: { _ in restart() }
        )
    }

    private func restart() {
        session.restart()
        model.terminals.isFocusRequested = true
    }
}

/// Shows or hides the terminal. It is in the top bar of each chat.
struct TerminalButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let title = model.terminals.isShown ? "Hide the terminal" : "Show the terminal"
        Button {
            model.terminals.showOrHide()
        } label: {
            Image(systemName: "terminal").font(.system(size: 14))
        }
        .buttonStyle(QuietButtonStyle())
        .tip(title)
        .accessibilityLabel(title)
    }
}

/// The terminal commands in the View menu.
struct TerminalCommands: View {
    var model: AppModel

    var body: some View {
        Button("Show or Hide Terminal") { model.terminals.showOrHide() }
            .keyboardShortcut("j")
            .disabled(!model.hasTerminal)
        Button("Terminal on the Right") { model.terminals.move(to: .right) }
            .disabled(!model.hasTerminal)
        Button("Terminal Below") { model.terminals.move(to: .below) }
            .disabled(!model.hasTerminal)
    }
}

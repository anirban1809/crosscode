import CrosscodeCore
import SwiftUI

/// A message of the user with small buttons on its left. They appear when the pointer is over the message.
/// Nothing else is ever in that place, so they need no space above or below the message.
struct UserMessageWithActions<Message: View>: View {
    var text: String
    /// Nil when the user can't go back to this message.
    var onRewind: (() -> Void)?
    @ViewBuilder var message: Message

    @Environment(\.accessibilityVoiceOverEnabled) private var isVoiceOverOn
    @State private var isHovered = false
    private let maxMessageWidth: CGFloat = 560
    /// Enough for two buttons and a small space next to the message.
    private let actionsWidth: CGFloat = 66

    var body: some View {
        message
            .overlay(alignment: .leading) {
                actions.offset(x: -actionsWidth)
            }
            .padding(.leading, actionsWidth)
            .frame(maxWidth: maxMessageWidth + actionsWidth, alignment: .trailing)
            .frame(maxWidth: .infinity, alignment: .trailing)
            .contentShape(Rectangle())
            .onHover { isHovered = $0 }
    }

    private var actions: some View {
        HStack(spacing: 0) {
            if let onRewind {
                Button(action: onRewind) {
                    Image(systemName: "arrow.uturn.backward")
                }
                .buttonStyle(QuietButtonStyle())
                .tip("Rewind to this message")
                .accessibilityLabel("Rewind to this message")
            }
            CopyButton(name: "Copy message") { text }
        }
        .padding(.trailing, 6)
        .frame(width: actionsWidth, alignment: .trailing)
        .opacity(areActionsShown ? 1 : 0)
        .allowsHitTesting(areActionsShown)
        .animation(.easeOut(duration: 0.12), value: areActionsShown)
    }

    private var areActionsShown: Bool { return isHovered || isVoiceOverOn }
}

/// The button at the end of an answer, below everything that belongs to it.
struct AnswerActions: View {
    /// Gives the text of the reply. It is only needed after a click.
    var reply: () -> String

    var body: some View {
        CopyButton(name: "Copy reply", text: reply)
            // Lines up the picture in the button with the text, not the edge of the button.
            .padding(.leading, -8)
            .padding(.top, Layout.answerActionsSpacing)
    }
}

/// Copies a message. Shows a check mark for a moment, because copying has no other visible result.
private struct CopyButton: View {
    var name: String
    var text: () -> String
    @State private var copyCount = 0
    @State private var isCopied = false

    var body: some View {
        Button {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text(), forType: .string)
            isCopied = true
            copyCount += 1
        } label: {
            // Both pictures have the same width, so the button does not change its size.
            Image(systemName: isCopied ? "checkmark" : "doc.on.doc").frame(width: 16)
        }
        .buttonStyle(QuietButtonStyle())
        .tip(name)
        .accessibilityLabel(isCopied ? "Copied" : name)
        // A second click starts the wait again.
        .task(id: copyCount) {
            try? await Task.sleep(for: .seconds(1.5))
            if !Task.isCancelled {
                isCopied = false
            }
        }
    }
}

/// Asks whether to go back to an earlier message, and says which files that changes.
@MainActor
enum RewindQuestion {
    private static let maxShownFiles = 5

    static func make(for messageID: UUID, in session: ChatSession, model: AppModel) async -> Overlays.Question {
        var files: [String] = []
        var aboutFiles = "No files have to change for this."
        do {
            files = try await model.filesToRewind(to: messageID, in: session.id)
        } catch {
            aboutFiles = "Your files stay as they are. \(error.localizedDescription)"
        }
        return make(for: messageID, in: session, files: files, aboutFiles: aboutFiles, model: model)
    }

    static func make(
        for messageID: UUID, in session: ChatSession, files: [String], aboutFiles: String, model: AppModel
    ) -> Overlays.Question {
        let aboutChat = "This message and everything after it leave the chat. "
            + "You get the message back in the box, to change it or send it again."
        if files.isEmpty {
            return Overlays.Question(
                title: "Rewind to this message?",
                message: aboutChat + "\n\n" + aboutFiles,
                confirmTitle: "Rewind",
                isDestructive: true,
                onConfirm: { _ in model.rewind(to: messageID, in: session.id, restoresFiles: false) })
        }

        var fileList = files.prefix(maxShownFiles).joined(separator: "\n")
        if files.count > maxShownFiles {
            fileList += "\nand \(files.count - maxShownFiles) more"
        }
        let filesTitle = files.count == 1 ? "This file" : "These \(files.count) files"
        return Overlays.Question(
            title: "Rewind to this message?",
            message: aboutChat + "\n\n\(filesTitle) can also go back to how they were before it. "
                + "Your own later edits in them are then lost too.\n\n" + fileList,
            confirmTitle: "Chat and files",
            isDestructive: true,
            otherChoice: Overlays.OtherChoice(title: "Only the chat") {
                model.rewind(to: messageID, in: session.id, restoresFiles: false)
            },
            onConfirm: { _ in model.rewind(to: messageID, in: session.id, restoresFiles: true) })
    }
}

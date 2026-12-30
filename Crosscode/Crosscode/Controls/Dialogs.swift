import AppKit
import SwiftUI

/// Darkens the window and shows a dialog in the middle of it.
struct DialogLayer<Dialog: View>: View {
    @ViewBuilder var dialog: Dialog

    var body: some View {
        ZStack {
            Color.black.opacity(0.45)
                .contentShape(Rectangle())
                // Keeps clicks away from the page behind the dialog.
                .onTapGesture {}
                .accessibilityHidden(true)
            // The window can still be moved while a dialog is open.
            WindowDragArea()
                .frame(height: Layout.topBarHeight)
                .frame(maxHeight: .infinity, alignment: .top)
            dialog
                .clipShape(RoundedRectangle(cornerRadius: 16))
                .overlay { RoundedRectangle(cornerRadius: 16).strokeBorder(Theme.border) }
                .shadow(color: .black.opacity(0.3), radius: 30, y: 12)
                .accessibilityElement(children: .contain)
                .accessibilityAddTraits(.isModal)
        }
        // Otherwise typing would still go to the message box behind the dialog.
        .onAppear { NSApp.keyWindow?.makeFirstResponder(nil) }
    }
}

struct QuestionView: View {
    @Environment(Overlays.self) private var overlays
    var question: Overlays.Question
    @State private var text: String
    @FocusState private var isFieldFocused: Bool

    init(question: Overlays.Question) {
        self.question = question
        _text = State(initialValue: question.startText)
    }

    var body: some View {
        SheetLayout(title: question.title) {
            if !question.message.isEmpty {
                Text(question.message)
                    .foregroundStyle(Theme.soft)
                    .lineSpacing(3)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let fieldLabel = question.fieldLabel {
                LabeledField(label: fieldLabel, example: "", text: $text)
                    .focused($isFieldFocused)
            }
        } buttons: {
            Spacer()
            Button("Cancel") { overlays.question = nil }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
            if let otherChoice = question.otherChoice {
                Button(otherChoice.title) {
                    overlays.question = nil
                    otherChoice.action()
                }
                .buttonStyle(MainButtonStyle())
            }
            Button(question.confirmTitle, action: confirm)
                .buttonStyle(MainButtonStyle(isPrimary: true, isDestructive: question.isDestructive))
                // Return must not delete anything by accident.
                .keyboardShortcut(question.isDestructive ? nil : .defaultAction)
                .disabled(!canConfirm)
        }
        // Runs after the dialog has taken the focus away from the page.
        .task { isFieldFocused = question.fieldLabel != nil }
    }

    private var trimmedText: String { return text.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var canConfirm: Bool { return question.fieldLabel == nil || !trimmedText.isEmpty }

    private func confirm() {
        overlays.question = nil
        question.onConfirm(trimmedText)
    }
}

struct ErrorView: View {
    var message: String
    var onClose: () -> Void

    var body: some View {
        SheetLayout(title: "Something went wrong") {
            Text(message)
                .lineSpacing(3)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
        } buttons: {
            Spacer()
            Button("OK", action: onClose)
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
        }
    }
}

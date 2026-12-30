import AppKit
import SwiftUI

/// A large box for plain text. Long lines continue on the next line.
///
/// SwiftUI has a text editor too, but that one changes straight quotes into curly ones.
/// Agents could then no longer read the file.
struct PlainTextEditor: NSViewRepresentable {
    var name: String
    @Binding var text: String
    var textSize: Double
    /// Watching this makes the text get its new color.
    var colorScheme: AppColorScheme
    /// Lets the user type in it right away.
    var takesKeyboard = true
    var isEditable = true
    private let spaceAround = NSSize(width: 19, height: 16)

    func makeCoordinator() -> Coordinator {
        return Coordinator(text: $text)
    }

    func makeNSView(context: Context) -> NSScrollView {
        let textView = NSTextView()
        textView.delegate = context.coordinator
        textView.isRichText = false
        textView.allowsUndo = true
        textView.usesFindBar = true
        textView.drawsBackground = false
        textView.textContainerInset = spaceAround
        textView.turnOffHelpForLetters()
        textView.setAccessibilityLabel(name)
        // As wide as the box, and as high as the text.
        textView.autoresizingMask = .width
        textView.isVerticallyResizable = true
        textView.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)

        let scrollView = EditorScrollView()
        scrollView.takesKeyboard = takesKeyboard
        scrollView.documentView = textView
        scrollView.drawsBackground = false
        scrollView.hasVerticalScroller = true
        scrollView.autohidesScrollers = true
        scrollView.automaticallyAdjustsContentInsets = false
        return scrollView
    }

    func updateNSView(_ scrollView: NSScrollView, context: Context) {
        guard let textView = scrollView.documentView as? NSTextView else {
            return
        }
        context.coordinator.text = $text
        if textView.string != text {
            textView.string = text
            textView.setSelectedRange(NSRange(location: 0, length: 0))
        }
        textView.isEditable = isEditable
        textView.font = Theme.codeFont(textSize)
        textView.textColor = NSColor(Theme.ink)
        textView.insertionPointColor = NSColor(Theme.ink)
    }

    /// Gives the keyboard to the text as soon as it is on screen.
    private final class EditorScrollView: NSScrollView {
        var takesKeyboard = true

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            guard takesKeyboard, let window, let documentView else {
                return
            }
            Task {
                // SwiftUI is still building the page now, and would take the keyboard back.
                window.makeFirstResponder(documentView)
            }
        }
    }

    @MainActor
    final class Coordinator: NSObject, NSTextViewDelegate {
        var text: Binding<String>

        init(text: Binding<String>) {
            self.text = text
        }

        func textDidChange(_ notification: Notification) {
            if let textView = notification.object as? NSTextView {
                text.wrappedValue = textView.string
            }
        }
    }
}

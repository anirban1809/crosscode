import AppKit
import SwiftUI

/// The sizes that the screens share, so that their edges line up.
enum Layout {
    static let topBarHeight: CGFloat = 56
    /// How far the middle of the round window buttons is from the top.
    static let middleOfWindowButtons = 20.0
    /// Chats, pages and the message box all use this width.
    static let columnWidth: CGFloat = 760
    static let columnMargin: CGFloat = 36
    /// The empty space between two entries of a chat, such as a list of actions and a reply.
    /// It is too small for buttons, so those of a message are never in it.
    static let messageSpacing: CGFloat = 22
    /// The space above a message of the user. It is larger, so that each question and its answer look like one part.
    static let turnSpacing: CGFloat = 32
    /// The space between a message and what it is about, such as pictures or lines of code.
    static let attachmentSpacing: CGFloat = 8
    /// The space above the button at the end of an answer. The button also has some space inside it.
    static let answerActionsSpacing: CGFloat = 4
    static let sheetWidth: CGFloat = 540
    static let sheetMargin: CGFloat = 28
    /// The space inside cards, and around the text in the changes.
    static let cardMargin: CGFloat = 16
    static let sidePanelMargin: CGFloat = 24

    /// The round corners of rows in a list, of cards and blocks of code, and of the message box.
    static let rowCorner: CGFloat = 10
    static let cardCorner: CGFloat = 14
    static let messageBoxCorner: CGFloat = 24

    static let sidebarWidth = 290.0
    static let sidebarRange = 230.0...400.0
    /// In a small window, the sidebar leaves more room for the chat.
    static let largestSidebarShare = 0.3
    static let changesWidth = 560.0
    static let skillListWidth = 330.0
    static let skillListRange = 250.0...440.0
    static let pluginPreviewWidth = 580.0
    static let codeChatWidth = 440.0
    static let terminalWidth = 480.0
    static let terminalHeight = 260.0
    static let smallestTerminalHeight = 120.0
    /// Enough for the top bar, the message box and a few lines of the chat.
    static let smallestHeightAboveTerminal = 300.0
    /// The bar of a terminal below. It is not at the top of the window, so it can be lower.
    static let terminalBarHeight: CGFloat = 40
    /// The smallest width of a chat, the code or the changes when they share the window.
    static let smallestPartWidth = 340.0
    static let smallestWindow = CGSize(width: 1000, height: 560)
}

/// A page with a title, such as Projects or Settings.
struct PageLayout<TitleButton: View, Content: View>: View {
    var title: String
    /// Pages that were opened from another page have a button to go back.
    var onBack: (() -> Void)?
    @ViewBuilder var titleButton: TitleButton
    @ViewBuilder var content: Content

    var body: some View {
        // Lists that reach the top of the window are blurred there by macOS,
        // so the list starts below the top area.
        VStack(spacing: 0) {
            WindowDragArea().frame(height: Layout.topBarHeight)
            page
        }
    }

    private var page: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 48) {
                HStack(spacing: 8) {
                    if let onBack {
                        Button(action: onBack) {
                            Image(systemName: "chevron.left").font(.system(size: 14, weight: .semibold))
                        }
                        .buttonStyle(QuietButtonStyle())
                        .padding(.leading, -8)
                        .tip("Back")
                        .accessibilityLabel("Back")
                    }
                    Text(title).font(.system(size: 24, weight: .semibold))
                    Spacer()
                    titleButton
                }
                .frame(height: 32)
                content
            }
            .font(.system(size: 13.5))
            .frame(maxWidth: Layout.columnWidth, alignment: .leading)
            .padding(.horizontal, Layout.columnMargin)
            .padding(.top, 20)
            .padding(.bottom, 64)
            .frame(maxWidth: .infinity)
        }
    }
}

/// A sheet with a title above and its buttons below.
struct SheetLayout<Content: View, Buttons: View>: View {
    var title: String
    @ViewBuilder var content: Content
    @ViewBuilder var buttons: Buttons

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(title)
                .font(.system(size: 17, weight: .semibold))
                .padding(.horizontal, Layout.sheetMargin)
                .padding(.top, 26)
            VStack(alignment: .leading, spacing: 22) { content }
                .padding(.horizontal, Layout.sheetMargin)
                .padding(.top, 22)
                .padding(.bottom, 28)
            HorizontalLine()
            HStack(spacing: 10) { buttons }
                .padding(.horizontal, Layout.sheetMargin)
                .frame(height: 72)
        }
        .font(.system(size: 13.5))
        .foregroundStyle(Theme.ink)
        .frame(width: Layout.sheetWidth)
        .background(Theme.window)
    }
}

/// Moves the window when dragged, like the title bar of other Mac apps.
/// Put it behind the buttons of a top bar.
struct WindowDragArea: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView {
        return WindowDragAreaView()
    }

    func updateNSView(_ view: NSView, context: Context) {}
}

private final class WindowDragAreaView: NSView {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool {
        return true
    }

    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 {
            doDoubleClickAction()
        } else {
            window?.performDrag(with: event)
        }
    }

    /// The user chooses in System Settings what a double-click on a title bar does.
    private func doDoubleClickAction() {
        switch UserDefaults.standard.string(forKey: "AppleActionOnDoubleClick") {
        case "None": break
        case "Minimize": window?.performMiniaturize(nil)
        default: window?.performZoom(nil)
        }
    }
}

/// Two parts next to each other. The user can change the width of the right one.
struct SideBySide<Left: View, Right: View>: View {
    var isRightShown = true
    @Binding var rightWidth: Double
    @ViewBuilder var left: Left
    @ViewBuilder var right: Right

    var body: some View {
        GeometryReader { space in
            let smallest = Layout.smallestPartWidth
            let range = smallest...max(space.size.width - smallest, smallest)
            HStack(spacing: 0) {
                left.frame(maxWidth: .infinity, maxHeight: .infinity)
                if isRightShown {
                    ResizableLine(resizedSide: .right, size: $rightWidth, range: range)
                    right.frame(width: rightWidth.limited(to: range))
                }
            }
        }
    }
}

/// The line between two parts of the window. Drag it to change their sizes.
struct ResizableLine: View {
    enum Side {
        case left
        case right
        case below
    }

    /// The side of the line where the part with this size is.
    var resizedSide: Side
    /// The width of that part, or its height when it is below the line.
    @Binding var size: Double
    var range: ClosedRange<Double>
    @State private var sizeAtStart = 0.0
    /// The line itself is too thin to grab.
    private let grabWidth: CGFloat = 9

    private var isHorizontal: Bool { return resizedSide == .below }

    var body: some View {
        line
            .overlay {
                DragArea(
                    movesUpAndDown: isHorizontal,
                    onStart: { sizeAtStart = size.limited(to: range) },
                    onMove: { distance in
                        let change = resizedSide == .left ? distance : -distance
                        size = (sizeAtStart + change).limited(to: range)
                    }
                )
                .frame(width: isHorizontal ? nil : grabWidth, height: isHorizontal ? grabWidth : nil)
            }
            // The parts next to the line would otherwise cover the grab area.
            .zIndex(1)
    }

    @ViewBuilder
    private var line: some View {
        if isHorizontal {
            HorizontalLine()
        } else {
            VerticalLine()
        }
    }
}

/// Follows the mouse during a drag. SwiftUI's own drag gesture does not react
/// reliably on an area this narrow.
private struct DragArea: NSViewRepresentable {
    var movesUpAndDown: Bool
    var onStart: () -> Void
    /// Gets the distance from where the drag started, to the right or down.
    var onMove: (Double) -> Void

    func makeNSView(context: Context) -> DragAreaView {
        return DragAreaView(movesUpAndDown: movesUpAndDown)
    }

    func updateNSView(_ view: DragAreaView, context: Context) {
        view.onStart = onStart
        view.onMove = onMove
    }
}

private final class DragAreaView: NSView {
    var onStart: (() -> Void)?
    var onMove: ((Double) -> Void)?
    private let movesUpAndDown: Bool
    private var start = NSPoint.zero

    init(movesUpAndDown: Bool) {
        self.movesUpAndDown = movesUpAndDown
        super.init(frame: .zero)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("This view is only made in code.")
    }

    /// Otherwise dragging near the top would move the whole window.
    override var mouseDownCanMoveWindow: Bool { return false }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool {
        return true
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: movesUpAndDown ? .resizeUpDown : .resizeLeftRight)
    }

    override func mouseDown(with event: NSEvent) {
        start = event.locationInWindow
        onStart?()
    }

    override func mouseDragged(with event: NSEvent) {
        let place = event.locationInWindow
        // The window counts from the bottom, so moving down makes y smaller.
        let distance = movesUpAndDown ? start.y - place.y : place.x - start.x
        // At 200% zoom, two points in the window are one point in the layout.
        onMove?(distance / Zoom.scale)
    }
}

extension Double {
    func limited(to range: ClosedRange<Double>) -> Double {
        return min(max(self, range.lowerBound), range.upperBound)
    }
}

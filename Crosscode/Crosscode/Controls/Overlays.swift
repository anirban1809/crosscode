import AppKit
import SwiftUI

/// Everything that floats above the window's content: menus, lists, tips and questions.
/// Only one menu or list is open at a time.
@MainActor
@Observable
final class Overlays {
    struct Popup {
        var id: UUID
        /// The button that opened it, or the pointer for a right-click menu.
        var anchor: CGRect
        var width: CGFloat
        var opensAbove = false
        var alignsRight = false
        /// True for a list that helps while the user types. It only takes the keys that choose from it.
        var allowsTyping = false
        /// The list scrolls when it is higher than this.
        var maxHeight = CGFloat.infinity
        /// True for a list with its own search field. It gets all keys, does its own scrolling, and
        /// is always as high as it can be, so that the field stays in its place while the user types.
        var hasSearchField = false
        var onClose: () -> Void = {}
        var content: AnyView
    }

    struct Tip: Equatable {
        var text: String
        var anchor: CGRect
    }

    /// Asks the user to confirm something, or to type a name.
    struct Question {
        var title: String
        var message = ""
        /// Nil means that there is nothing to type.
        var fieldLabel: String?
        var startText = ""
        var confirmTitle: String
        var isDestructive = false
        /// Another way to go on, shown next to the main one.
        var otherChoice: OtherChoice?
        var onConfirm: (String) -> Void
    }

    struct OtherChoice {
        var title: String
        var action: () -> Void
    }

    /// The name of the coordinates that start at the top left of the window.
    nonisolated static let windowSpace = "window"

    private(set) var popup: Popup?
    /// Where the open menu or list is in the window.
    var popupPlace = CGRect.zero
    private(set) var menuItems: [MenuItem] = []
    var highlightedItemID: UUID?
    /// The item that the menu must scroll to. The pointer does not set this, or the menu would move under it.
    private(set) var itemToShow: UUID?
    var tip: Tip?
    var question: Question?
    /// Rows behind a dialog must not open their menus.
    var isShowingDialog = false
    /// Opens the button with this name without a click. Used for screenshots.
    var requestedPopup: String?
    private var eventMonitor: Any?

    // MARK: Opening and closing

    func open(_ popup: Popup) {
        menuItems = []
        highlightedItemID = nil
        tip = nil
        self.popup = popup
    }

    func openMenu(
        _ items: [MenuItem], id: UUID, anchor: CGRect, width: CGFloat = 230, opensAbove: Bool = false,
        alignsRight: Bool = false, allowsTyping: Bool = false, maxHeight: CGFloat = .infinity
    ) {
        open(Popup(
            id: id, anchor: anchor, width: width, opensAbove: opensAbove, alignsRight: alignsRight,
            allowsTyping: allowsTyping, maxHeight: maxHeight, content: AnyView(MenuList(items: items))))
        menuItems = items
        if allowsTyping {
            // The Return key then chooses the best match right away.
            highlightedItemID = items.first { $0.canBeChosen }?.id
            itemToShow = highlightedItemID
        }
    }

    func closePopup() {
        let closedPopup = popup
        popupPlace = .zero
        popup = nil
        menuItems = []
        highlightedItemID = nil
        closedPopup?.onClose()
    }

    func choose(_ item: MenuItem) {
        guard item.canBeChosen else {
            return
        }
        closePopup()
        item.action()
    }

    // MARK: Keyboard and right-clicks

    func startListening() {
        if eventMonitor != nil {
            return
        }
        let events: NSEvent.EventTypeMask = [.keyDown, .rightMouseDown, .leftMouseDown]
        eventMonitor = NSEvent.addLocalMonitorForEvents(matching: events) { event in
            let isHandled = MainActor.assumeIsolated { self.handle(event) }
            // Nil keeps the event from reaching the rest of the app.
            return isHandled ? nil : event
        }
    }

    private func handle(_ event: NSEvent) -> Bool {
        tip = nil
        switch event.type {
        case .keyDown:
            return handleKey(event)
        case .rightMouseDown:
            return openMenuUnderPointer(event)
        case .leftMouseDown where event.modifierFlags.contains(.control):
            return openMenuUnderPointer(event)
        case .leftMouseDown:
            return closePopupAfterClick(event)
        default:
            return false
        }
    }

    /// A click next to an open menu only closes it. It does not press what is behind it.
    private func closePopupAfterClick(_ event: NSEvent) -> Bool {
        guard popup != nil, let pointer = placeInWindow(event), !popupPlace.contains(pointer) else {
            return false
        }
        closePopup()
        return true
    }

    /// AppKit counts from the bottom of the window, SwiftUI from the top and before zooming.
    private func placeInWindow(_ event: NSEvent) -> CGPoint? {
        guard let content = event.window?.contentView else {
            return nil
        }
        let distanceFromTop = content.bounds.height - event.locationInWindow.y
        return CGPoint(x: event.locationInWindow.x / Zoom.scale, y: distanceFromTop / Zoom.scale)
    }

    private func handleKey(_ event: NSEvent) -> Bool {
        guard let popup else {
            return false
        }
        let isShortcut = event.modifierFlags.contains(.command)
        // Such as Command-V in a search field.
        let editingKeys = ["a", "c", "v", "x", "z"]
        if isShortcut && popup.hasSearchField && editingKeys.contains(event.charactersIgnoringModifiers ?? "") {
            return false
        }
        if isShortcut {
            closePopup()
            return false
        }
        let returnKey: UInt16 = 36
        let tabKey: UInt16 = 48
        let spaceKey: UInt16 = 49
        let escapeKey: UInt16 = 53
        let downKey: UInt16 = 125
        let upKey: UInt16 = 126

        switch event.keyCode {
        case escapeKey:
            closePopup()
        case _ where popup.hasSearchField:
            return false
        case downKey:
            moveHighlight(by: 1)
        case upKey:
            moveHighlight(by: -1)
        case spaceKey where popup.allowsTyping:
            return false
        case returnKey, spaceKey, tabKey:
            if let item = menuItems.first(where: { $0.id == highlightedItemID }) {
                choose(item)
            }
        default:
            if popup.allowsTyping {
                return false
            }
        }
        // Any other open menu keeps all keys, so nothing is typed behind it.
        return true
    }

    private func moveHighlight(by change: Int) {
        let choices = menuItems.filter { $0.canBeChosen }
        if choices.isEmpty {
            return
        }
        guard let current = choices.firstIndex(where: { $0.id == highlightedItemID }) else {
            highlightedItemID = change > 0 ? choices.first?.id : choices.last?.id
            itemToShow = highlightedItemID
            return
        }
        let next = min(max(current + change, 0), choices.count - 1)
        highlightedItemID = choices[next].id
        itemToShow = highlightedItemID
    }

    private func openMenuUnderPointer(_ event: NSEvent) -> Bool {
        if popup != nil {
            closePopup()
            return true
        }
        guard !isShowingDialog, let pointer = placeInWindow(event), let content = event.window?.contentView,
              let area = RightClickAreaView.find(at: event.locationInWindow, in: content) else {
            return false
        }
        let items = area.items()
        if items.isEmpty {
            return false
        }
        openMenu(items, id: UUID(), anchor: CGRect(origin: pointer, size: .zero))
        return true
    }
}

/// Draws the open menu or list and the tip. It covers the whole window.
struct OverlayLayer: View {
    @Environment(Overlays.self) private var overlays

    var body: some View {
        GeometryReader { window in
            if let popup = overlays.popup {
                PopupCard(popup: popup, windowSize: window.size)
                    .id(popup.id)
            }
            if let tip = overlays.tip {
                TipBubble(tip: tip, windowSize: window.size)
            }
        }
        .onAppear { overlays.startListening() }
        .onGeometryChange(for: CGSize.self) { $0.size } action: { _ in
            // The button may have moved away from its menu.
            overlays.closePopup()
        }
    }
}

/// The box around a menu or list. It goes below its button, or above when there
/// is more room there, and scrolls when it does not fit.
private struct PopupCard: View {
    var popup: Overlays.Popup
    var windowSize: CGSize
    @Environment(Overlays.self) private var overlays
    @State private var contentHeight: CGFloat = 0
    private let gap: CGFloat = 6
    private let windowMargin: CGFloat = 12

    var body: some View {
        Group {
            if popup.hasSearchField {
                popup.content
            } else {
                scrollingContent
            }
        }
        .scrollBounceBehavior(.basedOnSize)
        .frame(width: popup.width, height: height)
        .background(Theme.raised)
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(Theme.border) }
        .shadow(color: .black.opacity(0.22), radius: 22, y: 8)
        .foregroundStyle(Theme.ink)
        .offset(x: left, y: top)
        .onChange(of: place, initial: true) { overlays.popupPlace = place }
        // Its place is only known once its height is.
        .opacity(wantedHeight > 0 ? 1 : 0)
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(popup.allowsTyping ? [] : .isModal)
    }

    private var scrollingContent: some View {
        ScrollViewReader { scroller in
            ScrollView {
                popup.content
                    .frame(width: popup.width)
                    .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { contentHeight = $0 }
            }
            .onChange(of: overlays.itemToShow) {
                if let itemToShow = overlays.itemToShow {
                    scroller.scrollTo(itemToShow)
                }
            }
        }
    }

    private var place: CGRect { return CGRect(x: left, y: top, width: popup.width, height: height) }
    private var spaceBelow: CGFloat { return windowSize.height - popup.anchor.maxY - gap - windowMargin }
    private var spaceAbove: CGFloat { return popup.anchor.minY - gap - windowMargin }

    private var wantedHeight: CGFloat {
        return popup.hasSearchField ? popup.maxHeight : min(contentHeight, popup.maxHeight)
    }

    private var isAbove: Bool {
        if popup.opensAbove {
            return wantedHeight <= spaceAbove || spaceAbove >= spaceBelow
        }
        return wantedHeight > spaceBelow && spaceAbove > spaceBelow
    }

    private var height: CGFloat {
        return min(wantedHeight, max(isAbove ? spaceAbove : spaceBelow, 0))
    }

    private var top: CGFloat {
        return isAbove ? popup.anchor.minY - gap - height : popup.anchor.maxY + gap
    }

    private var left: CGFloat {
        let wanted = popup.alignsRight ? popup.anchor.maxX - popup.width : popup.anchor.minX
        let largest = windowSize.width - popup.width - windowMargin
        return max(min(wanted, largest), windowMargin)
    }
}

// MARK: Tips

private struct TipBubble: View {
    var tip: Overlays.Tip
    var windowSize: CGSize
    @State private var size = CGSize.zero
    private let gap: CGFloat = 6
    private let windowMargin: CGFloat = 8
    private let maxWidth: CGFloat = 280

    var body: some View {
        Text(tip.text)
            .font(.system(size: 12))
            .foregroundStyle(Theme.ink)
            .lineSpacing(2)
            .padding(.horizontal, 10)
            .padding(.vertical, 7)
            .background(Theme.raised, in: RoundedRectangle(cornerRadius: 8))
            .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(Theme.border) }
            .shadow(color: .black.opacity(0.16), radius: 10, y: 3)
            .frame(maxWidth: maxWidth, alignment: .leading)
            .fixedSize(horizontal: false, vertical: true)
            .onGeometryChange(for: CGSize.self) { $0.size } action: { size = $0 }
            .offset(x: left, y: top)
            .opacity(size == .zero ? 0 : 1)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
    }

    private var left: CGFloat {
        let largest = windowSize.width - size.width - windowMargin
        return max(min(tip.anchor.minX, largest), windowMargin)
    }

    private var top: CGFloat {
        let below = tip.anchor.maxY + gap
        let fitsBelow = below + size.height + windowMargin <= windowSize.height
        return fitsBelow ? below : tip.anchor.minY - gap - size.height
    }
}

private struct TipModifier: ViewModifier {
    @Environment(Overlays.self) private var overlays
    var text: String
    @State private var place = CGRect.zero
    @State private var waiting: Task<Void, Never>?
    private let delay = Duration.milliseconds(700)

    func body(content: Content) -> some View {
        content
            .onGeometryChange(for: CGRect.self) { $0.frame(in: .named(Overlays.windowSpace)) } action: { place = $0 }
            .onHover { isInside in
                hide()
                if isInside && !text.isEmpty {
                    waiting = Task { await showAfterDelay() }
                }
            }
            .onDisappear(perform: hide)
            .accessibilityHint(text)
    }

    private func showAfterDelay() async {
        try? await Task.sleep(for: delay)
        if !Task.isCancelled && overlays.popup == nil {
            overlays.tip = Overlays.Tip(text: text, anchor: place)
        }
    }

    private func hide() {
        waiting?.cancel()
        overlays.tip = nil
    }
}

extension View {
    /// Shows a short explanation when the pointer rests here.
    func tip(_ text: String) -> some View {
        return modifier(TipModifier(text: text))
    }
}

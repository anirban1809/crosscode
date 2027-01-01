import AppKit
import SwiftUI

/// One line in a menu.
struct MenuItem: Identifiable {
    enum Kind {
        case choice
        case heading
        case line
    }

    let id = UUID()
    var kind = Kind.choice
    var title = ""
    var details = ""
    var isChosen = false
    var isEnabled = true
    var isDestructive = false
    var action: () -> Void = {}

    var canBeChosen: Bool { return kind == .choice && isEnabled }

    static func heading(_ title: String) -> MenuItem {
        return MenuItem(kind: .heading, title: title)
    }

    static func line() -> MenuItem {
        return MenuItem(kind: .line)
    }
}

struct MenuList: View {
    var items: [MenuItem]

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            ForEach(items) { item in
                switch item.kind {
                case .choice:
                    MenuRow(item: item)
                case .heading:
                    Text(item.title)
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.faint)
                        .padding(.horizontal, 10)
                        .frame(height: 28)
                case .line:
                    HorizontalLine().padding(.vertical, 5)
                }
            }
        }
        .padding(7)
    }
}

private struct MenuRow: View {
    @Environment(Overlays.self) private var overlays
    var item: MenuItem

    var body: some View {
        let isHighlighted = item.isEnabled && overlays.highlightedItemID == item.id
        Button {
            overlays.choose(item)
        } label: {
            HStack(spacing: 10) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(item.title)
                        .font(.system(size: 13.5))
                        .foregroundStyle(item.isDestructive ? Theme.bad : Theme.ink)
                    if !item.details.isEmpty {
                        Text(item.details).font(.system(size: 12.5)).foregroundStyle(Theme.soft)
                    }
                }
                .lineLimit(1)
                Spacer(minLength: 8)
                if item.isChosen {
                    Image(systemName: "checkmark").font(.system(size: 11, weight: .semibold))
                }
            }
            .padding(.horizontal, 10)
            .frame(height: item.details.isEmpty ? 34 : 50)
            .background(isHighlighted ? Theme.selected : Color.clear, in: RoundedRectangle(cornerRadius: 8))
            .contentShape(Rectangle())
            .opacity(item.isEnabled ? 1 : 0.4)
        }
        .buttonStyle(.plain)
        .disabled(!item.isEnabled)
        .onHover { isInside in
            overlays.highlightedItemID = isInside ? item.id : nil
        }
        .accessibilityAddTraits(item.isChosen ? .isSelected : [])
    }
}

/// A button that opens something at its own place in the window.
struct PopupButton<Label: View>: View {
    @Environment(Overlays.self) private var overlays
    var name: String
    var hasBorder = false
    /// Gets an id for the popup, and the place of this button.
    var open: (UUID, CGRect) -> Void
    @ViewBuilder var label: Label
    @State private var id = UUID()
    @State private var place = CGRect.zero

    var body: some View {
        Group {
            if hasBorder {
                button.buttonStyle(MainButtonStyle())
            } else {
                button.buttonStyle(QuietButtonStyle())
            }
        }
        .onGeometryChange(for: CGRect.self) { $0.frame(in: .named(Overlays.windowSpace)) } action: { newPlace in
            place = newPlace
            // Happens when the page scrolls. The menu would stay behind.
            if overlays.popup?.id == id {
                overlays.closePopup()
            }
        }
        .accessibilityLabel(name)
        .onChange(of: overlays.requestedPopup) {
            if overlays.requestedPopup == name {
                open(id, place)
            }
        }
    }

    private var button: some View {
        Button {
            open(id, place)
        } label: {
            label
        }
    }
}

/// A button that opens a menu.
struct MenuButton<Label: View>: View {
    @Environment(Overlays.self) private var overlays
    var name: String
    var width: CGFloat = 230
    var hasBorder = false
    var opensAbove = false
    var alignsRight = false
    var items: () -> [MenuItem]
    @ViewBuilder var label: Label

    var body: some View {
        PopupButton(name: name, hasBorder: hasBorder) { id, place in
            overlays.openMenu(
                items(), id: id, anchor: place, width: width, opensAbove: opensAbove, alignsRight: alignsRight)
        } label: {
            label
        }
    }
}

/// The text on a menu button, with a small arrow.
struct MenuLabel: View {
    var icon: String?
    var title: String

    var body: some View {
        HStack(spacing: 6) {
            if let icon {
                Image(systemName: icon).font(.system(size: 12))
            }
            // Where there is no room for the title, there is none for the arrow either.
            if !title.isEmpty {
                Text(title)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold))
            }
        }
    }
}

// MARK: Right-click menus

/// Marks the place of a row, so that a right-click can find the row's menu.
final class RightClickAreaView: NSView {
    var items: () -> [MenuItem] = { [] }

    /// Lets all clicks through to the row itself.
    override func hitTest(_ point: NSPoint) -> NSView? {
        return nil
    }

    static func find(at pointInWindow: NSPoint, in view: NSView) -> RightClickAreaView? {
        if let area = view as? RightClickAreaView {
            // Leaves out the part of a row that is scrolled out of sight. The visible part
            // that macOS reports can be larger than the row, so keep it within the row.
            let visiblePart = area.visibleRect.intersection(area.bounds)
            let isInside = visiblePart.contains(area.convert(pointInWindow, from: nil))
            return isInside ? area : nil
        }
        for subview in view.subviews {
            if let area = find(at: pointInWindow, in: subview) {
                return area
            }
        }
        return nil
    }
}

private struct RightClickArea: NSViewRepresentable {
    var items: () -> [MenuItem]

    func makeNSView(context: Context) -> RightClickAreaView {
        return RightClickAreaView()
    }

    func updateNSView(_ view: RightClickAreaView, context: Context) {
        view.items = items
    }
}

private struct RightClickMenu: ViewModifier {
    var items: () -> [MenuItem]

    func body(content: Content) -> some View {
        content
            .background(RightClickArea(items: items))
            .accessibilityActions {
                ForEach(items().filter { $0.canBeChosen }) { item in
                    Button(item.title, action: item.action)
                }
            }
    }
}

extension View {
    func rightClickMenu(_ items: @escaping () -> [MenuItem]) -> some View {
        return modifier(RightClickMenu(items: items))
    }
}

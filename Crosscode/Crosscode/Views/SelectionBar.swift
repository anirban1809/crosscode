import SwiftUI

/// What the user can do with text that they selected in a chat. It floats next to that text.
struct SelectionBar: View {
    var onAdd: () -> Void
    var onHandOff: () -> Void

    private static let size = CGSize(width: 322, height: 38)
    /// The space between the bar and the selected text.
    private static let gap: CGFloat = 6

    var body: some View {
        HStack(spacing: 2) {
            Button(action: onAdd) {
                label("Add to this chat", icon: "text.quote")
            }
            .tip("Your next message here will be about this text")
            VerticalLine().frame(height: 18)
            Button(action: onHandOff) {
                label("Hand off to new chat", icon: "arrow.turn.down.right")
            }
            .tip("Starts a sub-session about this text, below this session")
        }
        .buttonStyle(QuietButtonStyle())
        .frame(width: Self.size.width, height: Self.size.height)
        .background(Theme.raised, in: RoundedRectangle(cornerRadius: 10))
        .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(Theme.border) }
        .shadow(color: .black.opacity(0.16), radius: 10, y: 3)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Selected text")
    }

    private func label(_ title: String, icon: String) -> some View {
        HStack(spacing: 6) {
            Image(systemName: icon).font(.system(size: 11))
            Text(title).foregroundStyle(Theme.ink)
        }
    }

    /// The top left corner of the bar: below the selected text, or above it when there is no room below.
    static func place(firstLine: CGRect, lastLine: CGRect, visibleArea: CGRect) -> CGPoint {
        let below = lastLine.maxY + gap
        let above = firstLine.minY - gap - size.height
        let lowestTop = visibleArea.maxY - gap - size.height
        let isOnScreen = lastLine.maxY > visibleArea.minY && firstLine.minY < visibleArea.maxY

        var top = below
        if isOnScreen && below > lowestTop {
            // A selection that is taller than the window has no room above it either.
            top = above >= visibleArea.minY ? above : lowestTop
        }
        let rightmostLeft = visibleArea.maxX - gap - size.width
        let left = max(min(lastLine.minX, rightmostLeft), visibleArea.minX + gap)
        return CGPoint(x: left, y: top)
    }
}

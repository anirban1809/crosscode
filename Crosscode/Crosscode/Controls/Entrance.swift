import SwiftUI

/// Lets a view fade in and move up a little when it first appears.
private struct Entrance: ViewModifier {
    @Environment(\.accessibilityReduceMotion) private var reducesMotion
    var delaySeconds: Double
    @State private var isVisible: Bool

    private let durationSeconds = 0.35
    private let startOffset: CGFloat = 8

    init(isAnimated: Bool, delaySeconds: Double) {
        self.delaySeconds = delaySeconds
        // This only counts for the first time that the view is on screen.
        _isVisible = State(initialValue: !isAnimated)
    }

    func body(content: Content) -> some View {
        let isShown = isVisible || reducesMotion
        content
            .opacity(isShown ? 1 : 0)
            .offset(y: isShown ? 0 : startOffset)
            .onAppear {
                withAnimation(.easeOut(duration: durationSeconds).delay(delaySeconds)) {
                    isVisible = true
                }
            }
    }
}

extension View {
    /// Without animation, the view is there right away.
    func entrance(isAnimated: Bool, delaySeconds: Double = 0) -> some View {
        return modifier(Entrance(isAnimated: isAnimated, delaySeconds: delaySeconds))
    }
}

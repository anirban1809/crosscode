import AppKit
import SwiftUI

/// Makes everything in the window larger or smaller, like the zoom of a web browser.
enum Zoom {
    static let settingName = "zoomPercent"
    static let normalPercent = 100.0
    static let stepPercent = 10.0
    private static let smallestPercent = 80.0
    private static let largestPercent = 200.0

    static var percent: Double {
        let savedPercent = UserDefaults.standard.double(forKey: settingName)
        // Zero means that nothing is saved yet.
        return savedPercent == 0 ? normalPercent : savedPercent
    }

    /// 1 means normal size, and 1.5 means one and a half times as large.
    static var scale: Double { return percent / normalPercent }

    /// Ends where the smallest window would no longer fit on this screen.
    @MainActor
    static var range: ClosedRange<Double> {
        guard let screen = NSScreen.main?.visibleFrame.size else {
            return smallestPercent...largestPercent
        }
        let largestScale = min(
            screen.width / Layout.smallestWindow.width,
            screen.height / Layout.smallestWindow.height)
        let stepCount = (largestScale * normalPercent / stepPercent).rounded(.down)
        return smallestPercent...(stepCount * stepPercent).limited(to: normalPercent...largestPercent)
    }
}

/// The zoom commands in the View menu.
struct ZoomCommands: View {
    @AppStorage(Zoom.settingName) private var percent = Zoom.normalPercent

    var body: some View {
        Button("Zoom In") { change(by: Zoom.stepPercent) }
            .keyboardShortcut("+")
        Button("Zoom Out") { change(by: -Zoom.stepPercent) }
            .keyboardShortcut("-")
        Button("Actual Size") { percent = Zoom.normalPercent }
            .keyboardShortcut("0")
        Divider()
    }

    private func change(by amount: Double) {
        percent = (percent + amount).limited(to: Zoom.range)
    }
}

/// Lays out its content for a window of normal size, then scales it to fill the real one.
struct ZoomedContent<Content: View>: View {
    @AppStorage(Zoom.settingName) private var percent = Zoom.normalPercent
    /// Gets the size that the content has before it is scaled.
    @ViewBuilder var content: (CGSize) -> Content

    var body: some View {
        let scale = percent / Zoom.normalPercent
        GeometryReader { window in
            let size = CGSize(width: window.size.width / scale, height: window.size.height / scale)
            content(size)
                .frame(width: size.width, height: size.height)
                .scaleEffect(scale, anchor: .topLeading)
        }
        .ignoresSafeArea()
        .frame(minWidth: Layout.smallestWindow.width * scale, minHeight: Layout.smallestWindow.height * scale)
    }
}

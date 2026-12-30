import AppKit
import CrosscodeCore
import SwiftUI

/// Goes from the colors of the app to the ones that the terminal works with.
@MainActor
enum TerminalTheme {
    /// Has to be called again when the window changes between light and dark, or gets another color scheme.
    static func colors(for appearance: NSAppearance) -> TerminalColors {
        // In the order that terminal programs use. See `TerminalColors.named`.
        let named: [Color] = [
            Theme.terminalBlack, Theme.bad, Theme.good, Theme.yellowIcon,
            Theme.function, Theme.keyword, Theme.tealIcon, Theme.terminalWhite,
            Theme.faint, Theme.redIcon, Theme.greenIcon, Theme.orangeIcon,
            Theme.blueIcon, Theme.pinkIcon, Theme.tealIcon, Theme.terminalBrightWhite
        ]
        return TerminalColors(
            text: color(Theme.ink, for: appearance),
            background: color(Theme.window, for: appearance),
            named: named.map { color($0, for: appearance) },
            isDark: appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        )
    }

    private static func color(_ color: Color, for appearance: NSAppearance) -> TerminalColor {
        var result = TerminalColor(red: 0, green: 0, blue: 0)
        // Colors with a light and a dark version are looked up when they are used.
        appearance.performAsCurrentDrawingAppearance {
            result = self.color(NSColor(color))
        }
        return result
    }

    nonisolated static func color(_ color: NSColor) -> TerminalColor {
        guard let color = color.usingColorSpace(.sRGB) else {
            return TerminalColor(red: 0, green: 0, blue: 0)
        }
        let largestPart: CGFloat = 255
        return TerminalColor(
            red: UInt8((color.redComponent * largestPart).rounded()),
            green: UInt8((color.greenComponent * largestPart).rounded()),
            blue: UInt8((color.blueComponent * largestPart).rounded())
        )
    }

    nonisolated static func color(_ color: TerminalColor) -> NSColor {
        let largestPart: CGFloat = 255
        return NSColor(
            srgbRed: CGFloat(color.red) / largestPart, green: CGFloat(color.green) / largestPart,
            blue: CGFloat(color.blue) / largestPart, alpha: 1
        )
    }
}

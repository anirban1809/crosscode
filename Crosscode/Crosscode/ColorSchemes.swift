import AppKit
import Observation
import SwiftUI

/// The sets of colors that the user can choose from. Each one has a light and a dark version.
enum AppColorScheme: String, CaseIterable {
    case crosscode
    case catppuccin
    case gruvbox
    case neutral
    case nord
    case solarized

    var label: String {
        switch self {
        case .crosscode: return "Crosscode"
        case .catppuccin: return "Catppuccin"
        case .gruvbox: return "Gruvbox"
        case .neutral: return "Neutral"
        case .nord: return "Nord"
        case .solarized: return "Solarized"
        }
    }

    var colors: ThemeColors {
        switch self {
        case .crosscode: return .crosscode
        case .catppuccin: return .catppuccin
        case .gruvbox: return .gruvbox
        case .neutral: return .neutral
        case .nord: return .nord
        case .solarized: return .solarized
        }
    }
}

/// Remembers which color scheme the user chose. macOS saves it between launches.
@Observable
final class ChosenColorScheme {
    static let shared = ChosenColorScheme()

    var scheme: AppColorScheme {
        didSet { UserDefaults.standard.set(scheme.rawValue, forKey: AppSettings.colorScheme) }
    }

    private init() {
        let name = UserDefaults.standard.string(forKey: AppSettings.colorScheme) ?? ""
        scheme = AppColorScheme(rawValue: name) ?? .crosscode
    }
}

/// The list of color schemes in the View menu.
struct ColorSchemeCommands: View {
    @Bindable private var chosen = ChosenColorScheme.shared

    var body: some View {
        Picker("Color Scheme", selection: $chosen.scheme) {
            ForEach(AppColorScheme.allCases, id: \.self) { scheme in
                Text(scheme.label).tag(scheme)
            }
        }
    }
}

/// All colors of one color scheme. Every color has a light and a dark version.
/// The values here are the ones of the standard scheme, Crosscode.
/// Its dark text is light gray, because pure white on dark is tiring to read.
final class ThemeColors {
    fileprivate(set) var window = ThemeColors.color(light: 0xFCFEFC, dark: 0x191D1C)
    fileprivate(set) var sidebar = ThemeColors.color(light: 0xF1F5F1, dark: 0x121615)
    /// The green of the app icon. Only used very faintly, behind everything else.
    fileprivate(set) var tint = ThemeColors.color(light: 0x35CE7D, dark: 0x35CE7D)
    fileprivate(set) var raised = ThemeColors.color(light: 0xFFFFFF, dark: 0x242726)
    fileprivate(set) var bubble = ThemeColors.color(light: 0xEDF0ED, dark: 0x2A2D2C)
    fileprivate(set) var hover = ThemeColors.color(light: 0xE7EBE7, dark: 0x222625)
    fileprivate(set) var selected = ThemeColors.color(light: 0xDDE2DD, dark: 0x2C302F)
    fileprivate(set) var codeBlock = ThemeColors.color(light: 0xF5F7F5, dark: 0x131615)

    fileprivate(set) var ink = ThemeColors.color(light: 0x17181B, dark: 0xC8C9CC)
    fileprivate(set) var soft = ThemeColors.color(light: 0x5D6068, dark: 0x9A9CA3)
    fileprivate(set) var faint = ThemeColors.color(light: 0x74777F, dark: 0x8A8D95)
    fileprivate(set) var onInk = ThemeColors.color(light: 0xFFFFFF, dark: 0x17181B)
    fileprivate(set) var line = ThemeColors.color(light: 0xE0E4E0, dark: 0x2D3130)
    fileprivate(set) var border = ThemeColors.color(light: 0xCBD0CB, dark: 0x414645)
    /// Lines of code that the user selected.
    fileprivate(set) var selectedCode = ThemeColors.color(light: 0xDDF1E5, dark: 0x213A2D)
    fileprivate(set) var track = ThemeColors.color(light: 0xDADFDA, dark: 0x343837)

    fileprivate(set) var raisedChoice = ThemeColors.color(light: 0xFFFFFF, dark: 0x4B504E)
    fileprivate(set) var switchOff = ThemeColors.color(light: 0xB0B5B0, dark: 0x4B504E)
    fileprivate(set) var switchKnob = ThemeColors.color(light: 0xFFFFFF, dark: 0xE1E2E4)

    fileprivate(set) var accent = ThemeColors.color(light: 0xFFC61A, dark: 0xEBB92E)
    fileprivate(set) var onAccent = ThemeColors.color(light: 0x17181B, dark: 0x17181B)
    fileprivate(set) var note = ThemeColors.color(light: 0xFFF5D1, dark: 0x2A2616)
    fileprivate(set) var noteLine = ThemeColors.color(light: 0xECD68A, dark: 0x57491D)

    fileprivate(set) var addedRow = ThemeColors.color(light: 0xE4F6E6, dark: 0x18301F)
    fileprivate(set) var removedRow = ThemeColors.color(light: 0xFDE8E6, dark: 0x381E1E)
    fileprivate(set) var good = ThemeColors.color(light: 0x1B7F37, dark: 0x6DB583)
    fileprivate(set) var bad = ThemeColors.color(light: 0xC5291F, dark: 0xDC857E)

    fileprivate(set) var lineNumber = ThemeColors.color(light: 0x8C8F8C, dark: 0x6F727A)
    fileprivate(set) var keyword = ThemeColors.color(light: 0x8A2FA8, dark: 0xB792D4)
    fileprivate(set) var string = ThemeColors.color(light: 0xA14A00, dark: 0xCF9C6E)
    fileprivate(set) var function = ThemeColors.color(light: 0x1B4FC4, dark: 0x82A6E3)

    // The icons of folders and files.
    fileprivate(set) var folderIcon = ThemeColors.color(light: 0x7FA38D, dark: 0x6F8F7D)
    fileprivate(set) var blueIcon = ThemeColors.color(light: 0x2F6FC9, dark: 0x7FA9DE)
    fileprivate(set) var tealIcon = ThemeColors.color(light: 0x0B7F92, dark: 0x67B3C0)
    fileprivate(set) var greenIcon = ThemeColors.color(light: 0x2C8247, dark: 0x79B88C)
    fileprivate(set) var yellowIcon = ThemeColors.color(light: 0x8F6A00, dark: 0xCDB05C)
    fileprivate(set) var orangeIcon = ThemeColors.color(light: 0xBC5312, dark: 0xD6966B)
    fileprivate(set) var redIcon = ThemeColors.color(light: 0xBF3A35, dark: 0xD9857F)
    fileprivate(set) var pinkIcon = ThemeColors.color(light: 0xB03A7C, dark: 0xCF8AB0)
    fileprivate(set) var purpleIcon = ThemeColors.color(light: 0x7748B8, dark: 0xAE94D6)

    /// For the parts of the context meter, in this order. They are the same in every scheme,
    /// because they were chosen so that color-blind people can tell neighbors apart.
    let meterColors = [
        ThemeColors.color(light: 0x257DE0, dark: 0x338CED),
        ThemeColors.color(light: 0xF47230, dark: 0xE76624),
        ThemeColors.color(light: 0x00B894, dark: 0x00A888),
        ThemeColors.color(light: 0xF2A600, dark: 0xD28E05),
        ThemeColors.color(light: 0xEE7FAC, dark: 0xE24D8B),
        ThemeColors.color(light: 0x008A17, dark: 0x0AAC23)
    ]

    // Programs in the terminal ask for these by name. "White" text has to be readable on
    // a light background too, so there it is gray. The other names use colors from above.
    fileprivate(set) var terminalBlack = ThemeColors.color(light: 0x17181B, dark: 0x414645)
    fileprivate(set) var terminalWhite = ThemeColors.color(light: 0x5D6068, dark: 0xC8C9CC)
    fileprivate(set) var terminalBrightWhite = ThemeColors.color(light: 0x8C8F8C, dark: 0xFFFFFF)

    fileprivate init() {}

    fileprivate static func color(light: Int, dark: Int) -> Color {
        let adaptive = NSColor(name: nil) { appearance in
            let isDark = appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
            return makeColor(isDark ? dark : light)
        }
        return Color(nsColor: adaptive)
    }

    private static func makeColor(_ hex: Int) -> NSColor {
        let red = CGFloat((hex >> 16) & 0xFF) / 255
        let green = CGFloat((hex >> 8) & 0xFF) / 255
        let blue = CGFloat(hex & 0xFF) / 255
        return NSColor(srgbRed: red, green: green, blue: blue, alpha: 1)
    }
}

// MARK: Making a color scheme from a few colors

/// The colors that a scheme has to choose itself, for either light or dark.
/// Text in any of these colors has to be easy to read on `window`, `sidebar`, `raised` and `codeBlock`.
private struct BaseColors {
    // Backgrounds
    var window: Int
    var sidebar: Int
    /// For boxes that lie on top of the window, such as menus.
    var raised: Int
    var codeBlock: Int

    // Text, from strong to weak
    var ink: Int
    var soft: Int
    var faint: Int

    /// Marks what needs attention. There can be dark text on top of it.
    var accent: Int

    var red: Int
    var orange: Int
    var yellow: Int
    var green: Int
    var teal: Int
    var blue: Int
    var purple: Int
    var pink: Int

    /// Behind removed lines. Only needed when some red in the window color does not look red.
    var removedRow: Int?
    /// Behind added lines. Nil means some green in the window color.
    var addedRow: Int?
    /// Behind lines of code that the user selected. Nil means some green in the window color.
    var selectedCode: Int?
    /// The faint glow behind everything else. Nil means that it is green.
    var tint: Int?
    /// Text on top of the accent color. Nil means that it is dark.
    var onAccent: Int?
}

extension ThemeColors {
    /// Mixes all other colors from the base colors.
    fileprivate convenience init(light: BaseColors, dark: BaseColors) {
        self.init()

        /// Takes the same color from the light and the dark version.
        func same(_ part: KeyPath<BaseColors, Int>) -> Color {
            return ThemeColors.color(light: light[keyPath: part], dark: dark[keyPath: part])
        }

        /// The background of the window, with some of another color in it.
        func windowMixed(with part: KeyPath<BaseColors, Int>, share: Double) -> Color {
            return ThemeColors.color(
                light: ThemeColors.mix(light.window, with: light[keyPath: part], share: share),
                dark: ThemeColors.mix(dark.window, with: dark[keyPath: part], share: share))
        }

        window = same(\.window)
        sidebar = same(\.sidebar)
        tint = ThemeColors.color(light: light.tint ?? light.green, dark: dark.tint ?? dark.green)
        raised = same(\.raised)
        bubble = windowMixed(with: \.ink, share: 0.08)
        hover = windowMixed(with: \.ink, share: 0.07)
        selected = windowMixed(with: \.ink, share: 0.13)
        codeBlock = same(\.codeBlock)

        ink = same(\.ink)
        soft = same(\.soft)
        faint = same(\.faint)
        onInk = same(\.window)
        line = windowMixed(with: \.ink, share: 0.12)
        border = windowMixed(with: \.ink, share: 0.23)
        selectedCode = ThemeColors.color(
            light: light.selectedCode ?? ThemeColors.mix(light.window, with: light.green, share: 0.17),
            dark: dark.selectedCode ?? ThemeColors.mix(dark.window, with: dark.green, share: 0.17))
        track = windowMixed(with: \.ink, share: 0.15)

        raisedChoice = ThemeColors.color(
            light: light.raised, dark: ThemeColors.mix(dark.window, with: dark.ink, share: 0.29))
        switchOff = windowMixed(with: \.ink, share: 0.32)

        accent = same(\.accent)
        let darkText = 0x17181B
        onAccent = ThemeColors.color(light: light.onAccent ?? darkText, dark: dark.onAccent ?? darkText)
        note = windowMixed(with: \.accent, share: 0.12)
        noteLine = windowMixed(with: \.accent, share: 0.4)

        addedRow = ThemeColors.color(
            light: light.addedRow ?? ThemeColors.mix(light.window, with: light.green, share: 0.13),
            dark: dark.addedRow ?? ThemeColors.mix(dark.window, with: dark.green, share: 0.13))
        removedRow = ThemeColors.color(
            light: light.removedRow ?? ThemeColors.mix(light.window, with: light.red, share: 0.13),
            dark: dark.removedRow ?? ThemeColors.mix(dark.window, with: dark.red, share: 0.13))
        good = same(\.green)
        bad = same(\.red)

        lineNumber = windowMixed(with: \.faint, share: 0.8)
        keyword = same(\.purple)
        string = same(\.orange)
        function = same(\.blue)

        folderIcon = same(\.faint)
        blueIcon = same(\.blue)
        tealIcon = same(\.teal)
        greenIcon = same(\.green)
        yellowIcon = same(\.yellow)
        orangeIcon = same(\.orange)
        redIcon = same(\.red)
        pinkIcon = same(\.pink)
        purpleIcon = same(\.purple)

        terminalBlack = ThemeColors.color(
            light: light.ink, dark: ThemeColors.mix(dark.window, with: dark.ink, share: 0.23))
        terminalWhite = ThemeColors.color(light: light.soft, dark: dark.ink)
        terminalBrightWhite = ThemeColors.color(light: light.faint, dark: 0xFFFFFF)
    }

    /// A share of 0 gives the first color, and a share of 1 gives the second one.
    private static func mix(_ first: Int, with second: Int, share: Double) -> Int {
        var result = 0
        // Red, green and blue each have eight bits of the number.
        for shift in [16, 8, 0] {
            let firstPart = Double((first >> shift) & 0xFF)
            let secondPart = Double((second >> shift) & 0xFF)
            let mixedPart = firstPart + (secondPart - firstPart) * share
            result += Int(mixedPart.rounded()) << shift
        }
        return result
    }
}

// MARK: The color schemes

// These follow the well-known schemes with the same names. Some of the original colors are
// too weak for small text, so here those are a bit darker on light, or lighter on dark.
extension ThemeColors {
    static let crosscode = ThemeColors()

    static let catppuccin = ThemeColors(
        light: BaseColors(
            window: 0xEFF1F5, sidebar: 0xE6E9EF, raised: 0xFFFFFF, codeBlock: 0xE6E9EF,
            ink: 0x4C4F69, soft: 0x5C5F77, faint: 0x65677C, accent: 0xDF8E1D,
            red: 0xBF0E34, orange: 0xB74301, yellow: 0x915D13, green: 0x2E731F,
            teal: 0x127479, blue: 0x0E5BF4, purple: 0x8737EF, pink: 0xBE1D93),
        dark: BaseColors(
            window: 0x1E1E2E, sidebar: 0x181825, raised: 0x313244, codeBlock: 0x181825,
            ink: 0xCDD6F4, soft: 0xA6ADC8, faint: 0x949AB3, accent: 0xF9E2AF,
            red: 0xF38BA8, orange: 0xFAB387, yellow: 0xF9E2AF, green: 0xA6E3A1,
            teal: 0x94E2D5, blue: 0x89B4FA, purple: 0xCBA6F7, pink: 0xF5C2E7))

    static let gruvbox = ThemeColors(
        light: BaseColors(
            window: 0xFBF1C7, sidebar: 0xF2E5BC, raised: 0xFFF9DE, codeBlock: 0xF2E5BC,
            ink: 0x3C3836, soft: 0x665C54, faint: 0x70645A, accent: 0xD79921,
            red: 0x9D0006, orange: 0xAF3A03, yellow: 0x8D5C10, green: 0x6A660C,
            teal: 0x3C7050, blue: 0x076678, purple: 0x8F3F71, pink: 0x9B4D71),
        dark: BaseColors(
            window: 0x282828, sidebar: 0x1D2021, raised: 0x3C3836, codeBlock: 0x1D2021,
            ink: 0xEBDBB2, soft: 0xBDAE93, faint: 0xAEA08C, accent: 0xFABD2F,
            red: 0xFC6B5A, orange: 0xFE8019, yellow: 0xFABD2F, green: 0xB8BB26,
            teal: 0x8EC07C, blue: 0x83A598, purple: 0xD3869B, pink: 0xE8A5B8))

    /// White, black and grays with some blue. The glow has the color of the sidebar, so nobody sees it.
    static let neutral = ThemeColors(
        light: BaseColors(
            window: 0xFFFFFF, sidebar: 0xF9F9F9, raised: 0xFFFFFF, codeBlock: 0xF7F7F7,
            ink: 0x0D0D0D, soft: 0x5F5F5F, faint: 0x6F6F6F, accent: 0x0285FF,
            red: 0xC92A24, orange: 0xAE4A06, yellow: 0x856000, green: 0x007A30,
            teal: 0x0B7480, blue: 0x0B66C2, purple: 0x8A3FC7, pink: 0xB02F78,
            removedRow: 0xFDECEA, addedRow: 0xE6F6EB, selectedCode: 0xE3F1FF, tint: 0xF9F9F9, onAccent: 0xFFFFFF),
        dark: BaseColors(
            window: 0x181818, sidebar: 0x202020, raised: 0x2A2A2A, codeBlock: 0x1F1F1F,
            ink: 0xF2F2F2, soft: 0xAFAFAF, faint: 0x9A9A9A, accent: 0x339CFF,
            red: 0xFF8583, orange: 0xFFB27A, yellow: 0xE6C35C, green: 0x40C977,
            teal: 0x5CC8D0, blue: 0x7CC0FF, purple: 0xC79BF2, pink: 0xF29AC4,
            selectedCode: 0x1B3044, tint: 0x202020))

    static let nord = ThemeColors(
        light: BaseColors(
            window: 0xF4F6F9, sidebar: 0xE5E9F0, raised: 0xFFFFFF, codeBlock: 0xECEFF4,
            ink: 0x2E3440, soft: 0x4C566A, faint: 0x5F697E, accent: 0xDDA63A,
            red: 0xA64650, orange: 0xA3522C, yellow: 0x86631C, green: 0x556F40,
            teal: 0x44706F, blue: 0x4B6B92, purple: 0x885A7F, pink: 0x9A507E),
        dark: BaseColors(
            window: 0x2E3440, sidebar: 0x272C36, raised: 0x373E4C, codeBlock: 0x272C36,
            ink: 0xD8DEE9, soft: 0xB3BCCB, faint: 0xA3ADBF, accent: 0xEBCB8B,
            red: 0xE6979E, orange: 0xDC9A7A, yellow: 0xEBCB8B, green: 0xA3BE8C,
            teal: 0x8FBCBB, blue: 0x82A2C2, purple: 0xB894B1, pink: 0xD3A5C6))

    static let solarized = ThemeColors(
        light: BaseColors(
            window: 0xFDF6E3, sidebar: 0xF3ECD9, raised: 0xFFFDF5, codeBlock: 0xF5EEDC,
            ink: 0x2F464E, soft: 0x52666D, faint: 0x5A6E75, accent: 0xD9A60A,
            red: 0xC32421, orange: 0xBA4514, yellow: 0x866500, green: 0x606E00,
            teal: 0x1F7770, blue: 0x1E70A9, purple: 0x5C62BE, pink: 0xC42B75),
        dark: BaseColors(
            window: 0x002B36, sidebar: 0x00242D, raised: 0x073642, codeBlock: 0x00242D,
            ink: 0xB4C1C1, soft: 0x97A5A5, faint: 0x8B9B9D, accent: 0xD9A60A,
            red: 0xE66B69, orange: 0xE96833, yellow: 0xB58900, green: 0x90A500,
            teal: 0x2AA198, blue: 0x3496DA, purple: 0x8589CE, pink: 0xDE67A0, removedRow: 0x3B2B33))
}

import AppKit
import SwiftUI

/// The colors and fonts of the app. The colors come from the color scheme that the user chose.
/// See ColorSchemes.swift for their values.
enum Theme {
    /// Views that use a color are drawn again when the user chooses another color scheme.
    static var colors: ThemeColors { return ChosenColorScheme.shared.scheme.colors }

    static var window: Color { return colors.window }
    static var sidebar: Color { return colors.sidebar }
    /// The green of the app icon. Only used very faintly, behind everything else.
    static var tint: Color { return colors.tint }
    static var raised: Color { return colors.raised }
    static var bubble: Color { return colors.bubble }
    static var hover: Color { return colors.hover }
    static var selected: Color { return colors.selected }
    static var codeBlock: Color { return colors.codeBlock }

    static var ink: Color { return colors.ink }
    static var soft: Color { return colors.soft }
    static var faint: Color { return colors.faint }
    static var onInk: Color { return colors.onInk }
    static var line: Color { return colors.line }
    static var border: Color { return colors.border }
    /// Lines of code that the user selected.
    static var selectedCode: Color { return colors.selectedCode }
    static var track: Color { return colors.track }

    static var raisedChoice: Color { return colors.raisedChoice }
    static var switchOff: Color { return colors.switchOff }
    static var switchKnob: Color { return colors.switchKnob }

    static var accent: Color { return colors.accent }
    static var onAccent: Color { return colors.onAccent }
    static var note: Color { return colors.note }
    static var noteLine: Color { return colors.noteLine }

    static var addedRow: Color { return colors.addedRow }
    static var removedRow: Color { return colors.removedRow }
    static var good: Color { return colors.good }
    /// The name of a file that a click opens.
    static var link: Color { return colors.blueIcon }
    static var bad: Color { return colors.bad }

    static var lineNumber: Color { return colors.lineNumber }
    static var keyword: Color { return colors.keyword }
    static var string: Color { return colors.string }
    static var function: Color { return colors.function }

    // The icons of folders and files.
    static var folderIcon: Color { return colors.folderIcon }
    static var blueIcon: Color { return colors.blueIcon }
    static var tealIcon: Color { return colors.tealIcon }
    static var greenIcon: Color { return colors.greenIcon }
    static var yellowIcon: Color { return colors.yellowIcon }
    static var orangeIcon: Color { return colors.orangeIcon }
    static var redIcon: Color { return colors.redIcon }
    static var pinkIcon: Color { return colors.pinkIcon }
    static var purpleIcon: Color { return colors.purpleIcon }

    // Programs in the terminal ask for these by name. "White" text has to be readable on
    // a light background too, so there it is gray. The other names use colors from above.
    static var terminalBlack: Color { return colors.terminalBlack }
    static var terminalWhite: Color { return colors.terminalWhite }
    static var terminalBrightWhite: Color { return colors.terminalBrightWhite }

    static func code(_ size: CGFloat, weight: Font.Weight = .regular) -> Font {
        return Font(codeFont(size)).weight(weight)
    }

    /// JetBrains Mono when it is installed, or else the Mac's own code font.
    static func codeFont(_ size: CGFloat) -> NSFont {
        if let codeFontName {
            // Code fonts can join characters, so ":=" looks like one symbol.
            // Turn that off, because a reviewer must see the exact characters.
            let joining: [NSFontDescriptor.FeatureKey: Any] = [
                NSFontDescriptor.FeatureKey(rawValue: kCTFontOpenTypeFeatureTag as String): "calt",
                NSFontDescriptor.FeatureKey(rawValue: kCTFontOpenTypeFeatureValue as String): 0
            ]
            let descriptor = NSFontDescriptor(fontAttributes: [
                .family: codeFontName,
                .featureSettings: [joining]
            ])
            if let font = NSFont(descriptor: descriptor, size: size) {
                return font
            }
        }
        return NSFont.monospacedSystemFont(ofSize: size, weight: .regular)
    }

    private static let codeFontName: String? = {
        let possibleNames = ["JetBrains Mono", "JetBrainsMono Nerd Font Mono", "JetBrainsMono Nerd Font"]
        let installedNames = NSFontManager.shared.availableFontFamilies
        return possibleNames.first { installedNames.contains($0) }
    }()
}

/// The usual button. The main action on a screen is filled in.
struct MainButtonStyle: ButtonStyle {
    var isPrimary = false
    /// For a main action that deletes something.
    var isDestructive = false
    @Environment(\.isEnabled) private var isEnabled
    private let height: CGFloat = 34
    /// Half circles at the ends. A Capsule draws its thin border with small gaps there.
    private var shape: RoundedRectangle { return RoundedRectangle(cornerRadius: height / 2, style: .circular) }

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 13, weight: .medium))
            .lineLimit(1)
            .padding(.horizontal, 16)
            .frame(height: height)
            .foregroundStyle(isPrimary ? Theme.onInk : Theme.ink)
            .background(background, in: shape)
            .overlay {
                if !isPrimary {
                    shape.strokeBorder(Theme.border)
                }
            }
            .contentShape(shape)
            .opacity(opacity(isPressed: configuration.isPressed))
    }

    private var background: Color {
        if !isPrimary {
            return Theme.raised
        }
        return isDestructive ? Theme.bad : Theme.ink
    }

    private func opacity(isPressed: Bool) -> Double {
        if !isEnabled {
            return 0.4
        }
        return isPressed ? 0.7 : 1
    }
}

/// A button without a border. A background appears under the pointer.
struct QuietButtonStyle: ButtonStyle {
    @State private var isHovered = false
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 13))
            .lineLimit(1)
            .padding(.horizontal, 8)
            .frame(minWidth: 30, minHeight: 30)
            .foregroundStyle(Theme.soft)
            .background(isHovered ? Theme.hover : Color.clear, in: RoundedRectangle(cornerRadius: 8))
            .contentShape(RoundedRectangle(cornerRadius: 8))
            .opacity(isEnabled ? 1 : 0.4)
            .onHover { isHovered = $0 }
    }
}

/// Underlined text that acts as a button.
struct TextLink: View {
    var title: String
    var action: () -> Void

    init(_ title: String, action: @escaping () -> Void) {
        self.title = title
        self.action = action
    }

    var body: some View {
        Button(action: action) {
            Text(title).fontWeight(.medium).underline()
        }
        .buttonStyle(.plain)
        .foregroundStyle(Theme.ink)
    }
}

/// A background with a faint green glow in one corner.
struct TintedBackground: View {
    var color: Color
    var brightCorner: UnitPoint
    @Environment(\.colorScheme) private var colorScheme

    // More than this makes gray text harder to read.
    private let strengthInLight = 0.11
    private let strengthInDark = 0.09

    var body: some View {
        GeometryReader { area in
            let strength = colorScheme == .dark ? strengthInDark : strengthInLight
            let reach = max(area.size.width, area.size.height) * 0.9
            color.overlay {
                RadialGradient(
                    colors: [Theme.tint.opacity(strength), Theme.tint.opacity(0)],
                    center: brightCorner, startRadius: 0, endRadius: reach)
            }
        }
        .accessibilityHidden(true)
    }
}

struct HorizontalLine: View {
    var color = Theme.line

    var body: some View {
        Rectangle().fill(color).frame(height: 1)
    }
}

struct VerticalLine: View {
    var body: some View {
        Rectangle().fill(Theme.line).frame(width: 1)
    }
}

/// A small button that adds one more to the list above it.
struct AddButton: View {
    var title: String
    var action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 7) {
                Image(systemName: "plus").font(.system(size: 11, weight: .medium))
                Text(title)
            }
        }
        .buttonStyle(QuietButtonStyle())
        // Lines up the plus sign with the list.
        .padding(.leading, -8)
    }
}

struct BorderedField: View {
    var label: String
    var example: String
    @Binding var text: String
    var usesCodeFont = false
    /// Shows dots instead of the text.
    var isSecret = false
    /// With more than one, the field gets higher when the text is long.
    var maxLines = 1

    var body: some View {
        field
            .textFieldStyle(.plain)
            .background(alignment: .leading) {
                // The text field draws its own example text as dark as typed text.
                if text.isEmpty {
                    Text(example)
                        .foregroundStyle(Theme.faint)
                        .lineLimit(1)
                        .accessibilityHidden(true)
                }
            }
            .font(usesCodeFont ? Theme.code(12.5) : .system(size: 13.5))
            .padding(.horizontal, 12)
            .padding(.vertical, maxLines > 1 ? 10 : 0)
            .frame(minHeight: 38, maxHeight: maxLines > 1 ? nil : 38)
            .overlay { RoundedRectangle(cornerRadius: Layout.rowCorner).strokeBorder(Theme.border) }
            .accessibilityLabel(label)
            .accessibilityHint(example)
    }

    @ViewBuilder
    private var field: some View {
        if isSecret {
            SecureField(label, text: $text, prompt: Text(verbatim: ""))
        } else if maxLines > 1 {
            TextField(label, text: $text, prompt: Text(verbatim: ""), axis: .vertical)
                .lineLimit(1...maxLines)
                .wrapsLinesAtNewWidth()
        } else {
            TextField(label, text: $text, prompt: Text(verbatim: ""))
        }
    }
}

/// A text field with its name above it, used in the sheets.
struct LabeledField: View {
    var label: String
    var example: String
    @Binding var text: String

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            Text(label).fontWeight(.medium)
            BorderedField(label: label, example: example, text: $text)
        }
    }
}

import AppKit
import SwiftUI

/// Shows all choices next to each other, for when there are only two or three.
struct ChoiceBar<Choice: Hashable>: View {
    var name: String
    var choices: [Choice]
    @Binding var selection: Choice
    var height: CGFloat = 34
    var title: (Choice) -> String
    private let edge: CGFloat = 3

    var body: some View {
        HStack(spacing: 3) {
            ForEach(choices, id: \.self) { choice in
                let isSelected = choice == selection
                Button {
                    selection = choice
                } label: {
                    Text(title(choice))
                        .font(.system(size: 13, weight: isSelected ? .medium : .regular))
                        .foregroundStyle(isSelected ? Theme.ink : Theme.soft)
                        .lineLimit(1)
                        .padding(.horizontal, 14)
                        .frame(maxWidth: .infinity)
                        .frame(height: height - edge * 2)
                        .background(isSelected ? Theme.raisedChoice : Color.clear, in: RoundedRectangle(cornerRadius: 6))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(isSelected ? .isSelected : [])
            }
        }
        .padding(edge)
        .background(Theme.track, in: RoundedRectangle(cornerRadius: 9))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(name)
    }
}

/// A menu that shows the current choice on its button.
struct ChoiceMenu<Choice: Hashable>: View {
    var name: String
    var choices: [Choice]
    @Binding var selection: Choice
    var title: (Choice) -> String
    var details: (Choice) -> String = { _ in "" }
    var width: CGFloat = 230

    var body: some View {
        MenuButton(name: name, width: width, hasBorder: true, alignsRight: true) {
            choices.map { choice in
                MenuItem(title: title(choice), details: details(choice), isChosen: choice == selection) {
                    selection = choice
                }
            }
        } label: {
            MenuLabel(title: title(selection))
        }
        .accessibilityValue(title(selection))
    }
}

struct SwitchControl: View {
    var name: String
    @Binding var isOn: Bool

    var body: some View {
        Button {
            isOn.toggle()
        } label: {
            Capsule()
                .fill(isOn ? Theme.good : Theme.switchOff)
                .frame(width: 40, height: 24)
                .overlay(alignment: isOn ? .trailing : .leading) {
                    Circle().fill(Theme.switchKnob).padding(3)
                }
                .contentShape(Capsule())
                .animation(.easeOut(duration: 0.15), value: isOn)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(name)
        .accessibilityValue(isOn ? "On" : "Off")
        .accessibilityAddTraits(.isToggle)
    }
}

/// The small box at the start of a row that can be chosen.
struct CheckMark: View {
    var isOn: Bool

    var body: some View {
        RoundedRectangle(cornerRadius: 5)
            .fill(isOn ? Theme.ink : Color.clear)
            .strokeBorder(isOn ? Theme.ink : Theme.border, lineWidth: 1.5)
            .frame(width: 18, height: 18)
            .overlay {
                if isOn {
                    Image(systemName: "checkmark").font(.system(size: 10, weight: .bold)).foregroundStyle(Theme.onInk)
                }
            }
            .accessibilityHidden(true)
    }
}

/// A number with a minus and a plus button.
struct SizeControl: View {
    var name: String
    @Binding var size: Double
    var range: ClosedRange<Double>
    var step = 0.5
    var unit = ""

    var body: some View {
        HStack(spacing: 0) {
            stepButton("minus", isEnabled: size > range.lowerBound) { change(by: -step) }
            Text(size.formatted() + unit)
                .monospacedDigit()
                .frame(width: 48)
            stepButton("plus", isEnabled: size < range.upperBound) { change(by: step) }
        }
        .frame(height: 34)
        .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(Theme.border) }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(name)
        .accessibilityValue(size.formatted() + unit)
        .accessibilityAdjustableAction { direction in
            change(by: direction == .increment ? step : -step)
        }
    }

    private func change(by amount: Double) {
        size = (size + amount).limited(to: range)
    }

    private func stepButton(_ icon: String, isEnabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: icon).font(.system(size: 11, weight: .semibold))
        }
        .buttonStyle(QuietButtonStyle())
        .disabled(!isEnabled)
        .padding(.horizontal, 2)
    }
}

/// Turns while the app is busy.
struct Spinner: View {
    var size: CGFloat = 14
    private let secondsPerTurn = 0.9
    private let secondsPerFrame = 1.0 / 30

    var body: some View {
        TimelineView(.animation(minimumInterval: secondsPerFrame)) { moment in
            let seconds = moment.date.timeIntervalSinceReferenceDate
            let turn = seconds.truncatingRemainder(dividingBy: secondsPerTurn) / secondsPerTurn
            Circle()
                .trim(from: 0, to: 0.7)
                .stroke(Theme.soft, style: StrokeStyle(lineWidth: 1.6, lineCap: .round))
                .rotationEffect(.degrees(turn * 360))
        }
        .frame(width: size, height: size)
        .accessibilityLabel("Working")
    }
}

extension View {
    /// Keeps the lines of a text field with several lines inside the field when its width changes,
    /// for example because a panel opens next to it.
    func wrapsLinesAtNewWidth() -> some View {
        return modifier(LinesAtNewWidth())
    }
}

private struct LinesAtNewWidth: ViewModifier {
    @FocusState private var hasKeyboard: Bool

    func body(content: Content) -> some View {
        content
            .focused($hasKeyboard)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { newWidth in
                if hasKeyboard {
                    setLineWidth(newWidth)
                }
            }
    }

    /// While the user types in a text field, macOS puts a text editor over it.
    /// That editor becomes as wide as the field, but its lines keep the width that they started with.
    private func setLineWidth(_ width: CGFloat) {
        for window in NSApp.windows {
            guard let editor = window.firstResponder as? NSTextView, editor.isFieldEditor,
                  let lines = editor.textContainer else {
                continue
            }
            // The editor leaves a little room on both sides of each line, outside the field.
            lines.size.width = width + lines.lineFragmentPadding * 2
        }
    }
}

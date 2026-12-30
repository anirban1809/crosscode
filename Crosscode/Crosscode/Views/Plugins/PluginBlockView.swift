import CrosscodeCore
import SwiftUI

/// Draws what a plugin describes, with the same controls as the rest of the app.
struct PluginBlockView: View {
    var block: PluginBlock
    var run: PluginRun

    var body: some View {
        switch block {
        case .column(let children):
            PluginColumn(children: children, run: run)
        case .row(let children):
            PluginRow(children: children, run: run)
        case .card(let children):
            PluginColumn(children: children, run: run)
                .padding(Layout.cardMargin)
                .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.line) }
        case .section(let title, let children):
            VStack(alignment: .leading, spacing: 12) {
                Text(title).font(.system(size: 15, weight: .semibold))
                PluginColumn(children: children, run: run)
            }
        case .split(let left, let right):
            PluginSplit(left: left, right: right, run: run)
        case .line:
            HorizontalLine()

        case .text(let text, let style):
            PluginText(text: text, style: style)
        case .markdown(let text):
            MarkdownText(text)
        case .code(let text):
            CodeBlock(text: text)
        case .diff(let text):
            PluginDiff(text: text)
        case .note(let text):
            Text(text)
                .textSelection(.enabled)
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Theme.note, in: RoundedRectangle(cornerRadius: 8))
        case .progress(let share):
            PluginProgress(share: share)
        case .loading(let text):
            HStack(spacing: 9) {
                Spinner()
                Text(text).foregroundStyle(Theme.soft)
            }

        case .field, .choice, .toggle, .number, .checkbox:
            PluginInputView(block: block, run: run)
        case .button(let title, let action, let isMain, let isEnabled):
            PluginButton(title: title, action: action, isMain: isMain, isEnabled: isEnabled, run: run)
        case .link(let title, let action):
            TextLink(title) { run.act(action) }.disabled(run.isBusy(action))
        case .menu(let title, let choices):
            MenuButton(name: title, hasBorder: true) {
                choices.map { choice in
                    MenuItem(title: choice.title) { run.act(choice.action) }
                }
            } label: {
                MenuLabel(title: title)
            }

        case .list(let input, let items):
            PluginList(input: input, items: items, run: run)
        case .table(let input, let columns, let rows):
            PluginTable(input: input, columns: columns, rows: rows, run: run)
        }
    }
}

// MARK: Layout

private struct PluginColumn: View {
    var children: [PluginBlock]
    var run: PluginRun

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            // Two blocks can be the same, so their place in the list tells them apart.
            ForEach(children.indices, id: \.self) { index in
                PluginBlockView(block: children[index], run: run)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

private struct PluginRow: View {
    var children: [PluginBlock]
    var run: PluginRun

    var body: some View {
        if hasOnlyButtons {
            // In a narrow panel, the names of the buttons would be cut off.
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 12) { blocks }
                VStack(alignment: .leading, spacing: 10) { blocks }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } else {
            // A button next to a field lines up with the field, not with the label above it.
            HStack(alignment: hasLabels ? .bottom : .center, spacing: 12) { blocks }
                .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var blocks: some View {
        ForEach(children.indices, id: \.self) { index in
            PluginBlockView(block: children[index], run: run)
        }
    }

    private var hasOnlyButtons: Bool {
        return children.allSatisfy { child in
            if case .button = child {
                return true
            }
            return false
        }
    }

    private var hasLabels: Bool {
        return children.contains { child in
            switch child {
            case .field(let input, _, _), .choice(let input, _): return !input.label.isEmpty
            default: return false
            }
        }
    }
}

/// Two blocks next to each other, or below each other when there is not enough room.
private struct PluginSplit: View {
    var left: PluginBlock
    var right: PluginBlock
    var run: PluginRun
    private let smallestWidth: CGFloat = 640
    private let leftWidth: CGFloat = 300

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack(alignment: .top, spacing: 28) {
                PluginBlockView(block: left, run: run).frame(width: leftWidth)
                PluginBlockView(block: right, run: run).frame(maxWidth: .infinity, alignment: .topLeading)
            }
            .frame(minWidth: smallestWidth)
            VStack(alignment: .leading, spacing: 24) {
                PluginBlockView(block: left, run: run)
                PluginBlockView(block: right, run: run)
            }
        }
    }
}

// MARK: Text

private struct PluginText: View {
    var text: String
    var style: PluginBlock.TextStyle

    var body: some View {
        Text(text)
            .font(font)
            .foregroundStyle(color)
            .lineSpacing(3)
            .textSelection(.enabled)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var font: Font {
        switch style {
        case .normal, .soft, .good, .bad: return .system(size: 13.5)
        case .title: return .system(size: 20, weight: .semibold)
        case .heading: return .system(size: 14.5, weight: .semibold)
        case .code: return Theme.code(12.5)
        }
    }

    private var color: Color {
        switch style {
        case .normal, .title, .heading, .code: return Theme.ink
        case .soft: return Theme.soft
        case .good: return Theme.good
        case .bad: return Theme.bad
        }
    }
}

private struct PluginDiff: View {
    var text: String

    var body: some View {
        let files = DiffParser.parse(text)
        if files.isEmpty {
            Text("No changes.").foregroundStyle(Theme.soft)
        } else {
            LazyVStack(alignment: .leading, spacing: 0) {
                ForEach(files) { file in
                    FileHeader(file: file)
                    ForEach(file.hunks) { hunk in
                        HunkView(fileName: file.path, hunk: hunk)
                        HorizontalLine()
                    }
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 10))
            .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(Theme.line) }
        }
    }
}

private struct PluginProgress: View {
    /// From 0 to 1.
    var share: Double

    var body: some View {
        let shownShare = share.limited(to: 0...1)
        GeometryReader { space in
            ZStack(alignment: .leading) {
                Capsule().fill(Theme.track)
                Capsule().fill(Theme.good).frame(width: space.size.width * shownShare)
            }
        }
        .frame(height: 6)
        .accessibilityElement()
        .accessibilityLabel("Progress")
        .accessibilityValue("\(Int(shownShare * 100))%")
    }
}

// MARK: Input

/// The blocks that change a value of the plugin.
private struct PluginInputView: View {
    var block: PluginBlock
    var run: PluginRun
    private let maxChoicesInBar = 3
    private let maxCharactersInBar = 36

    var body: some View {
        switch block {
        case .field(let input, let example, let isLong):
            withLabelAbove(input) {
                BorderedField(label: input.label, example: example, text: text(input), maxLines: isLong ? 12 : 1)
            }
        case .choice(let input, let options):
            withLabelAbove(input) { choice(input, options: options) }
        case .toggle(let input):
            withLabelBefore(input) { SwitchControl(name: input.label, isOn: isOn(input)) }
        case .number(let input, let smallest, let largest, let step):
            withLabelBefore(input) {
                SizeControl(name: input.label, size: number(input), range: smallest...largest, step: step)
            }
        case .checkbox(let label, let isOn, let action):
            Button {
                run.act(action)
            } label: {
                HStack(spacing: 10) {
                    CheckMark(isOn: isOn)
                    Text(label)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityAddTraits(isOn ? [.isToggle, .isSelected] : .isToggle)
        default:
            EmptyView()
        }
    }

    /// A few short options fit next to each other. More of them go in a menu.
    @ViewBuilder
    private func choice(_ input: PluginBlock.Input, options: [String]) -> some View {
        let characterCount = options.reduce(0) { $0 + $1.count }
        let hasDoubles = Set(options).count != options.count
        let fitsInBar = options.count <= maxChoicesInBar && characterCount <= maxCharactersInBar && !hasDoubles
        if options.isEmpty {
            Text("Nothing to choose from").foregroundStyle(Theme.faint).frame(height: 34)
        } else if fitsInBar {
            ChoiceBar(name: input.label, choices: options, selection: text(input)) { $0 }
                .fixedSize()
        } else {
            ChoiceMenu(name: input.label, choices: options, selection: text(input)) { $0 }
        }
    }

    private func withLabelAbove<Control: View>(
        _ input: PluginBlock.Input, @ViewBuilder control: () -> Control
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            if !input.label.isEmpty {
                Text(input.label).fontWeight(.medium)
            }
            control()
        }
    }

    private func withLabelBefore<Control: View>(
        _ input: PluginBlock.Input, @ViewBuilder control: () -> Control
    ) -> some View {
        HStack(spacing: 12) {
            Text(input.label)
            Spacer(minLength: 12)
            control()
        }
    }

    // MARK: Values

    private func text(_ input: PluginBlock.Input) -> Binding<String> {
        return Binding(
            get: { PluginText.describe(run.value(of: input)) },
            set: { run.change(input, to: .text($0)) })
    }

    private func isOn(_ input: PluginBlock.Input) -> Binding<Bool> {
        return Binding(
            get: { run.value(of: input) == .yesOrNo(true) },
            set: { run.change(input, to: .yesOrNo($0)) })
    }

    private func number(_ input: PluginBlock.Input) -> Binding<Double> {
        return Binding(
            get: {
                guard case .number(let value) = run.value(of: input) else {
                    return 0
                }
                return value
            },
            set: { run.change(input, to: .number($0)) })
    }
}

private extension PluginText {
    /// A field can also show a number that the script put in its state.
    static func describe(_ value: PluginValue) -> String {
        switch value {
        case .text(let text): return text
        case .number(let number): return number.formatted(.number.grouping(.never))
        default: return ""
        }
    }
}

private struct PluginButton: View {
    var title: String
    var action: PluginBlock.Action
    var isMain: Bool
    var isEnabled: Bool
    var run: PluginRun

    var body: some View {
        let isBusy = run.isBusy(action)
        Button {
            run.act(action)
        } label: {
            HStack(spacing: 8) {
                if isBusy {
                    Spinner(size: 12)
                }
                Text(title)
            }
        }
        .buttonStyle(MainButtonStyle(isPrimary: isMain))
        .disabled(!isEnabled || isBusy)
    }
}

// MARK: Data

/// Drawing thousands of rows would make the window freeze.
private let maxShownRows = 300

private struct PluginList: View {
    var input: PluginBlock.Input
    var items: [PluginBlock.ListItem]
    var run: PluginRun

    var body: some View {
        LazyVStack(alignment: .leading, spacing: 2) {
            ForEach(items.prefix(maxShownRows).indices, id: \.self) { index in
                let item = items[index]
                SelectableRow(input: input, id: item.id, run: run) {
                    row(item)
                }
            }
            MoreRowsNote(count: items.count)
        }
    }

    private func row(_ item: PluginBlock.ListItem) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            if let color = item.color {
                Circle().fill(PluginLook.color(color)).frame(width: 8, height: 8)
            }
            VStack(alignment: .leading, spacing: 3) {
                Text(item.title)
                if let details = item.details {
                    Text(details).font(.system(size: 12.5)).foregroundStyle(Theme.soft)
                }
            }
            Spacer(minLength: 10)
            if let note = item.note {
                Text(note).font(.system(size: 12.5)).foregroundStyle(Theme.faint)
            }
        }
        .lineLimit(1)
        .padding(.horizontal, 10)
        .padding(.vertical, 9)
    }
}

private struct PluginTable: View {
    var input: PluginBlock.Input
    var columns: [String]
    var rows: [PluginBlock.TableRow]
    var run: PluginRun

    var body: some View {
        LazyVStack(alignment: .leading, spacing: 0) {
            cells(columns)
                .font(.system(size: 12.5, weight: .medium))
                .foregroundStyle(Theme.soft)
            HorizontalLine()
            ForEach(rows.prefix(maxShownRows).indices, id: \.self) { index in
                SelectableRow(input: input, id: rows[index].id, run: run) {
                    cells(rows[index].cells)
                }
                HorizontalLine()
            }
            MoreRowsNote(count: rows.count)
        }
    }

    private func cells(_ texts: [String]) -> some View {
        HStack(spacing: 14) {
            ForEach(columns.indices, id: \.self) { index in
                Text(index < texts.count ? texts[index] : "")
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .padding(.horizontal, 10)
        .frame(height: 36)
    }
}

/// A row that the user can choose, when the plugin has a place for the choice.
private struct SelectableRow<Content: View>: View {
    var input: PluginBlock.Input
    var id: String
    var run: PluginRun
    @ViewBuilder var content: Content
    @State private var isHovered = false

    var body: some View {
        if input.name.isEmpty {
            content
        } else {
            let isSelected = run.value(of: input) == .text(id)
            Button {
                run.change(input, to: .text(id))
            } label: {
                content
                    .background(background(isSelected: isSelected), in: RoundedRectangle(cornerRadius: 7))
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .onHover { isHovered = $0 }
            .accessibilityAddTraits(isSelected ? .isSelected : [])
        }
    }

    private func background(isSelected: Bool) -> Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }
}

private struct MoreRowsNote: View {
    var count: Int

    var body: some View {
        if count > maxShownRows {
            Text("These are the first \(maxShownRows) of \(count).")
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.soft)
                .padding(10)
        }
    }
}

import CrosscodeCore
import SwiftUI

/// The parts of a long task. The agent ticks them off while it works.
struct ChecklistView: View {
    var checklist: Checklist

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Text("Checklist").font(.system(size: 13, weight: .medium))
                Spacer()
                ChecklistCount(checklist: checklist)
            }
            .padding(.bottom, 12)
            VStack(alignment: .leading, spacing: 8) {
                // Two items can have the same text, so the place in the list tells them apart.
                ForEach(Array(checklist.items.enumerated()), id: \.offset) { _, item in
                    ChecklistRow(item: item)
                }
            }
        }
        .padding(.horizontal, Layout.cardMargin)
        .padding(.vertical, 14)
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
        .animation(.easeOut(duration: 0.25), value: checklist)
    }
}

/// How far the work is, such as "2 of 5 done".
private struct ChecklistCount: View {
    var checklist: Checklist

    var body: some View {
        Text("\(checklist.doneCount) of \(checklist.items.count) done")
            .font(.system(size: 13))
            .foregroundStyle(Theme.soft)
            // Only the digits that change roll over to the new number.
            .contentTransition(.numericText(value: Double(checklist.doneCount)))
    }
}

private struct ChecklistRow: View {
    var item: Checklist.Item
    private let markSize: CGFloat = 16

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            mark.frame(width: markSize, height: markSize)
            Text(item.title)
                .font(.system(size: 13, weight: item.status == .inProgress ? .medium : .regular))
                .foregroundStyle(item.status == .done ? Theme.soft : Theme.ink)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(item.title), \(statusName)")
    }

    @ViewBuilder
    private var mark: some View {
        switch item.status {
        case .waiting:
            Circle().strokeBorder(Theme.border, lineWidth: 1.5)
        case .inProgress:
            Spinner()
        case .done:
            ZStack {
                Circle().fill(Theme.ink)
                Image(systemName: "checkmark")
                    .font(.system(size: 8, weight: .bold))
                    .foregroundStyle(Theme.onInk)
            }
        }
    }

    private var statusName: String {
        switch item.status {
        case .waiting: return "not done"
        case .inProgress: return "in progress"
        case .done: return "done"
        }
    }
}

/// The current item in one line, for when the checklist itself is further up in the chat.
struct ChecklistProgress: View {
    var checklist: Checklist

    var body: some View {
        HStack(spacing: 10) {
            if let currentItem = checklist.currentItem {
                Text(currentItem.title)
                    .font(.system(size: 13, weight: .medium))
                    .lineLimit(1)
            }
            ChecklistCount(checklist: checklist)
        }
        .animation(.easeOut(duration: 0.25), value: checklist)
        .accessibilityElement(children: .combine)
    }
}

import CrosscodeCore
import SwiftUI

/// Shows how full the agent's context is. Stands under the message box, and opens a list of what fills it.
struct ContextMeter: View {
    static let name = "Context"

    @Environment(Overlays.self) private var overlays
    var usage: ContextUsage

    private let listWidth: CGFloat = 340

    var body: some View {
        PopupButton(name: Self.name) { id, place in
            overlays.open(Overlays.Popup(
                id: id, anchor: place, width: listWidth, opensAbove: true, alignsRight: true,
                content: AnyView(ContextDetails(usage: usage))))
        } label: {
            HStack(spacing: 8) {
                ContextBar(usage: usage, showsParts: false).frame(width: 44)
                Text(ContextUsage.wholePercent(usage.usedPercent)).monospacedDigit()
            }
        }
        .tip("How much of the agent's context this conversation fills.")
        .accessibilityValue("\(ContextUsage.wholePercent(usage.usedPercent)) used")
    }
}

/// Everything that is in the agent's context, with the size of each part.
private struct ContextDetails: View {
    var usage: ContextUsage

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text("Context").font(.system(size: 13.5, weight: .semibold))
            HStack {
                Text("\(ContextUsage.wholePercent(usage.usedPercent)) used")
                Spacer()
                Text("\(shortNumber(usage.usedTokens)) / \(shortNumber(usage.maxTokens))")
                    .foregroundStyle(Theme.soft)
            }
            .padding(.top, 14)
            ContextBar(usage: usage, showsParts: true).padding(.top, 8)
            if let compactsAtTokens = usage.compactsAtTokens {
                compacting(at: compactsAtTokens).padding(.top, 14)
            }

            VStack(spacing: 9) {
                ForEach(usage.sortedUsedParts) { part in
                    row(part.name, tokens: part.tokens, color: Theme.contextPart(part.id))
                }
                if usage.sortedUsedParts.isEmpty {
                    row("Used", tokens: usage.usedTokens, color: Theme.contextPart("messages"))
                }
            }
            .padding(.top, 16)

            VStack(spacing: 9) {
                ForEach(usage.parts(of: .buffer)) { part in
                    row(part.name, tokens: part.tokens, color: Theme.contextBuffer)
                }
                row("Free space", tokens: usage.freeTokens, color: Theme.track)
            }
            .padding(.top, 18)

            let deferredParts = usage.parts(of: .deferred)
            if !deferredParts.isEmpty {
                VStack(spacing: 9) {
                    ForEach(deferredParts) { part in
                        row(part.name, tokens: part.tokens, color: nil)
                    }
                }
                .padding(.top, 18)
            }

            Text("Updates after each answer.")
                .font(.system(size: 12))
                .foregroundStyle(Theme.soft)
                .padding(.top, 18)
        }
        .font(.system(size: 13))
        .lineLimit(1)
        .padding(18)
    }

    private func compacting(at tokens: Int) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text("Auto-compact at")
                Spacer()
                Text(shortNumber(tokens))
            }
            Text("The agent then summarizes older messages.")
                .font(.system(size: 12))
                .foregroundStyle(Theme.soft)
        }
    }

    /// A part without a color is not loaded yet, so it has no place in the bar and no share.
    private func row(_ name: String, tokens: Int, color: Color?) -> some View {
        HStack(spacing: 0) {
            RoundedRectangle(cornerRadius: 3)
                .fill(color ?? Color.clear)
                .overlay {
                    if color == nil {
                        RoundedRectangle(cornerRadius: 3).strokeBorder(Theme.border)
                    }
                }
                .frame(width: 10, height: 10)
                .accessibilityHidden(true)
            Text(name).foregroundStyle(Theme.soft).padding(.leading, 12)
            Spacer(minLength: 8)
            Text(shortNumber(tokens)).foregroundStyle(Theme.soft)
            Text(color == nil ? "\u{2013}" : String(format: "%.1f%%", usage.percent(of: tokens)))
                .frame(width: 56, alignment: .trailing)
        }
        .monospacedDigit()
        .accessibilityElement(children: .combine)
    }

    private func shortNumber(_ tokens: Int) -> String {
        return ContextUsage.shortNumber(tokens)
    }
}

/// A thin bar for the whole context. It has one color for each part, or a single color for all of them.
private struct ContextBar: View {
    var usage: ContextUsage
    var showsParts: Bool

    private struct Piece: Identifiable {
        var id: String
        var tokens: Int
        var color: Color
    }

    private let gap: CGFloat = 2
    /// Anything narrower can't be seen.
    private let smallestWidth: CGFloat = 2

    var body: some View {
        GeometryReader { space in
            HStack(spacing: gap) {
                ForEach(pieces) { piece in
                    Rectangle()
                        .fill(piece.color)
                        .frame(width: width(of: piece, in: space.size.width))
                }
                Rectangle().fill(Theme.track)
            }
            .frame(width: space.size.width, alignment: .leading)
            .clipShape(Capsule())
        }
        .frame(height: 4)
        .accessibilityHidden(true)
    }

    private var pieces: [Piece] {
        let parts = usage.sortedUsedParts
        if !showsParts || parts.isEmpty {
            let color = showsParts ? Theme.contextPart("messages") : Theme.ink
            return [Piece(id: "used", tokens: usage.usedTokens, color: color)]
        }
        let used = parts.map { Piece(id: $0.id, tokens: $0.tokens, color: Theme.contextPart($0.id)) }
        let buffers = usage.parts(of: .buffer).map { Piece(id: $0.id, tokens: $0.tokens, color: Theme.contextBuffer) }
        return used + buffers
    }

    private func width(of piece: Piece, in fullWidth: CGFloat) -> CGFloat {
        let widthWithoutGaps = max(fullWidth - gap * CGFloat(pieces.count), 0)
        let share = min(usage.percent(of: piece.tokens) / 100, 1)
        return max(widthWithoutGaps * share, smallestWidth)
    }
}

private extension ContextUsage {
    /// Always in the same order, so that each part keeps its place when another one grows.
    /// Neighbors in this order have colors that are easy to tell apart.
    var sortedUsedParts: [Part] {
        let known = Theme.contextPartOrder.compactMap { id in
            parts(of: .used).first { $0.id == id }
        }
        let others = parts(of: .used).filter { !Theme.contextPartOrder.contains($0.id) }
        return known + others
    }

    static func wholePercent(_ percent: Double) -> String {
        return "\(Int(percent.rounded()))%"
    }
}

private extension Theme {
    static let contextPartOrder = [
        "messages", "mcp_tools", "system_tools", "system_prompt", "skills", "mcp_instructions"
    ]

    /// Parts that a later version of the agent may add are gray. Their names are in the list.
    static func contextPart(_ id: String) -> Color {
        guard let index = contextPartOrder.firstIndex(of: id) else {
            return faint
        }
        return colors.meterColors[index]
    }

    static var contextBuffer: Color { return border }
}

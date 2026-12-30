import CrosscodeCore
import SwiftUI

/// Floats over the code: the suggestions while typing, and the explanation under the pointer.
struct CodeHelpLayer: View {
    var help: CodeHelp
    var onChoose: (Completion) -> Void

    var body: some View {
        GeometryReader { area in
            if let suggestions = help.suggestions {
                CodeHelpCard(anchor: suggestions.anchor, areaSize: area.size, width: SuggestionList.width) {
                    SuggestionList(suggestions: suggestions, onChoose: onChoose)
                }
            } else if let explanation = help.explanation {
                CodeHelpCard(
                    anchor: explanation.anchor, areaSize: area.size, width: ExplanationView.width,
                    onMove: { help.explanationPlace = $0 }
                ) {
                    ExplanationView(explanation: explanation)
                }
            }
        }
    }
}

/// The box around the help. It goes below the line of code, or above it when there is more room there.
private struct CodeHelpCard<Content: View>: View {
    var anchor: CGRect
    var areaSize: CGSize
    var width: CGFloat
    /// Gets the place of the card, together with the line of code that it belongs to.
    var onMove: (CGRect) -> Void = { _ in }
    @ViewBuilder var content: Content
    @State private var height: CGFloat = 0
    private let gap: CGFloat = 3
    private let margin: CGFloat = 8

    var body: some View {
        content
            .frame(width: cardWidth, alignment: .leading)
            .background(Theme.raised)
            .clipShape(RoundedRectangle(cornerRadius: 9))
            .overlay { RoundedRectangle(cornerRadius: 9).strokeBorder(Theme.border) }
            .shadow(color: .black.opacity(0.18), radius: 14, y: 5)
            .foregroundStyle(Theme.ink)
            .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { height = $0 }
            .offset(x: left, y: top)
            // Its place is only known once its height is.
            .opacity(height > 0 ? 1 : 0)
            .onChange(of: place, initial: true) { onMove(place.union(anchor)) }
    }

    private var place: CGRect { return CGRect(x: left, y: top, width: cardWidth, height: height) }
    private var cardWidth: CGFloat { return min(width, areaSize.width - margin * 2) }

    private var left: CGFloat {
        return max(min(anchor.minX, areaSize.width - cardWidth - margin), margin)
    }

    private var top: CGFloat {
        let below = anchor.maxY + gap
        let fitsBelow = below + height + margin <= areaSize.height
        let hasMoreRoomBelow = areaSize.height - anchor.maxY >= anchor.minY
        return fitsBelow || hasMoreRoomBelow ? below : anchor.minY - gap - height
    }
}

private struct SuggestionList: View {
    static let width: CGFloat = 460
    var suggestions: CodeHelp.Suggestions
    var onChoose: (Completion) -> Void
    private let rowHeight: CGFloat = 26
    private let maxVisibleRows = 9

    var body: some View {
        let visibleRows = min(suggestions.matches.count, maxVisibleRows)
        ScrollViewReader { scroller in
            ScrollView {
                LazyVStack(spacing: 0) {
                    ForEach(Array(suggestions.matches.enumerated()), id: \.element.id) { index, completion in
                        row(completion, isSelected: index == suggestions.selectedIndex)
                    }
                }
            }
            .frame(height: CGFloat(visibleRows) * rowHeight)
            .padding(4)
            .onChange(of: suggestions.selectedIndex) {
                scroller.scrollTo(suggestions.matches[suggestions.selectedIndex].id)
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Suggestions")
    }

    private func row(_ completion: Completion, isSelected: Bool) -> some View {
        Button {
            onChoose(completion)
        } label: {
            HStack(spacing: 14) {
                Text(completion.label).foregroundStyle(Theme.ink).layoutPriority(1)
                Spacer(minLength: 0)
                Text(completion.details).foregroundStyle(Theme.faint).truncationMode(.tail)
            }
            .font(Theme.code(12))
            .lineLimit(1)
            .padding(.horizontal, 8)
            .frame(height: rowHeight)
            .background(isSelected ? Theme.selected : Color.clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

private struct ExplanationView: View {
    static let width: CGFloat = 520
    var explanation: CodeHelp.Explanation
    @State private var contentHeight: CGFloat = 0
    private let maxHeight: CGFloat = 280

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 10) {
                ForEach(explanation.problems) { problem in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Circle().fill(problem.severity.color).frame(width: 7, height: 7)
                        Text(problem.message)
                            .font(.system(size: 12.5))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                if !explanation.text.isEmpty {
                    MarkdownText(textWithoutLines, textSize: 12.5)
                }
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { contentHeight = $0 }
        }
        .scrollBounceBehavior(.basedOnSize)
        .frame(height: min(contentHeight, maxHeight))
    }

    /// Servers put lines of dashes between the parts. The space between paragraphs is enough here.
    private var textWithoutLines: String {
        let lines = explanation.text.components(separatedBy: "\n")
        return lines.map { $0 == "---" || $0 == "***" ? "" : $0 }.joined(separator: "\n")
    }
}

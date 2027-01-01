import CrosscodeCore
import SwiftUI

/// The changes that are not committed yet, with the reasons for them when the
/// session works step by step.
struct ChangesPanel: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var session: ChatSession

    private var isWorking: Bool { return model.isWorking(session.id) }
    /// The space around the cards. It is small, because lines of code need the width.
    private let cardsMargin: CGFloat = 14

    /// The step waiting for review, if there is one.
    private var stepInReview: Step? {
        guard let plan = session.activePlan, let stepIndex = plan.currentStepIndex else {
            return nil
        }
        let step = plan.steps[stepIndex]
        return step.status == .review ? step : nil
    }

    var body: some View {
        VStack(spacing: 0) {
            header
            if model.files.isEmpty {
                Text(isWorking ? "Changes show up here when the agent is done." : "Nothing to review. New changes show up here.")
                    .font(.system(size: 13.5))
                    .foregroundStyle(Theme.soft)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                changes
                footer
            }
        }
        // No green glow here, because green means "added" in this panel.
        .background(Theme.window)
    }

    private var header: some View {
        HStack(spacing: 12) {
            Group {
                HStack(spacing: 7) {
                    Image(systemName: "plus.forwardslash.minus").font(.system(size: 11))
                    Text("Changes")
                }
                .font(.system(size: 13, weight: .medium))
                .padding(.horizontal, 12)
                .frame(height: 30)
                .background(Theme.bubble, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
                ChangeCounts(files: model.files.map { ChangedFile($0) })
            }
            // Lets a drag that starts on the text move the window.
            .allowsHitTesting(false)
            Spacer()
            Button {
                model.hideChanges()
            } label: {
                Image(systemName: "xmark").font(.system(size: 12, weight: .medium))
            }
            .buttonStyle(QuietButtonStyle())
            .tip("Close")
            .accessibilityLabel("Close the changes")
        }
        .padding(.horizontal, cardsMargin)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea())
    }

    private var changes: some View {
        var notes: [String: HunkNotes] = [:]
        if let stepInReview {
            notes = NoteMatcher.match(step: stepInReview, files: model.files)
        }
        return ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                ForEach(model.files) { file in
                    FileHeader(file: file, hasLineBelow: !file.hunks.isEmpty)
                        .cardPart(isFirst: true, isLast: file.hunks.isEmpty)
                    ForEach(Array(file.hunks.enumerated()), id: \.element.id) { index, hunk in
                        VStack(alignment: .leading, spacing: 0) {
                            if index > 0 {
                                UnchangedLines(count: hunk.unchangedLineCount(after: file.hunks[index - 1]))
                            }
                            HunkView(fileName: file.path, hunk: hunk)
                            if let hunkNotes = notes[hunk.id] {
                                HunkNotesView(session: session, notes: hunkNotes)
                            }
                        }
                        .cardPart(isFirst: false, isLast: index == file.hunks.count - 1)
                    }
                    Spacer().frame(height: cardsMargin)
                }
                if stepInReview != nil {
                    secondOpinion.padding(.horizontal, Layout.cardMargin).padding(.bottom, cardsMargin)
                }
            }
            .padding(.horizontal, cardsMargin)
        }
    }

    @ViewBuilder
    private var secondOpinion: some View {
        if let reviewer = stepInReview?.reviewedBy {
            Text("Checked by \(reviewer).").font(.system(size: 13)).foregroundStyle(Theme.soft)
        } else if !isWorking, let reviewer = model.reviewer(for: session) {
            TextLink("Get a second opinion from \(reviewer.kind.name)") {
                model.askForSecondOpinion(session.id)
            }
            .font(.system(size: 13))
        }
    }

    private func askToDiscard() {
        overlays.question = Overlays.Question(
            title: "Discard these changes?",
            message: discardExplanation,
            confirmTitle: "Discard", isDestructive: true
        ) { _ in
            model.discardChanges(session.id)
        }
    }

    private var discardExplanation: String {
        if model.isInProjectFolder(session) {
            return "This puts your project folder back to how it was before these changes. "
                + "Edits you made there yourself since then are lost too."
        }
        return "This deletes everything in this session that is not committed. Your project folder is not touched."
    }

    private var footer: some View {
        HStack(spacing: 10) {
            Button("Discard", action: askToDiscard)
                .buttonStyle(MainButtonStyle())
            if let workspace = session.workspace {
                Button("Open folder") { model.showInFinder(workspace) }
                    .buttonStyle(MainButtonStyle())
            }
            Spacer()
            if stepInReview != nil {
                Button("Accept step") { model.acceptStep(session.id) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            } else {
                Button(model.isInProjectFolder(session) ? "Keep changes" : "Commit") { model.commitChanges(session.id) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            }
        }
        .disabled(isWorking)
        .padding(.horizontal, cardsMargin)
        .frame(height: 62)
    }
}

private extension View {
    /// Draws the part of a card that belongs to this view. The parts of one file stand below each other.
    /// One view for the whole card would make a long file slow, because all of it would be drawn at once.
    func cardPart(isFirst: Bool, isLast: Bool) -> some View {
        let corner: CGFloat = 14
        let shape = UnevenRoundedRectangle(
            topLeadingRadius: isFirst ? corner : 0, bottomLeadingRadius: isLast ? corner : 0,
            bottomTrailingRadius: isLast ? corner : 0, topTrailingRadius: isFirst ? corner : 0)
        return clipShape(shape)
            .overlay {
                shape.strokeBorder(Theme.line)
                    // Moves the edge between two parts outside of what is visible.
                    .padding(.top, isFirst ? 0 : -1)
                    .padding(.bottom, isLast ? 0 : -1)
                    .clipped()
                    .allowsHitTesting(false)
            }
    }
}

/// Stands between two parts of a file, where lines are left out.
private struct UnchangedLines: View {
    var count: Int

    var body: some View {
        VStack(spacing: 0) {
            HorizontalLine()
            if count > 0 {
                Text(count == 1 ? "1 unchanged line" : "\(count) unchanged lines")
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.faint)
                    .padding(.horizontal, Layout.cardMargin)
                    .frame(maxWidth: .infinity, minHeight: 26, alignment: .leading)
                    .background(Theme.codeBlock)
                HorizontalLine()
            }
        }
    }
}

struct FileHeader: View {
    var file: FileDiff
    var hasLineBelow = true

    var body: some View {
        HStack(spacing: 10) {
            Text(file.path).truncationMode(.middle).textSelection(.enabled)
            ChangeCounts(files: [ChangedFile(file)])
            if file.isBinary {
                Text("Not a text file").foregroundStyle(Theme.soft)
            }
            Spacer()
        }
        .font(Theme.code(12.5, weight: .medium))
        .lineLimit(1)
        .padding(.horizontal, Layout.cardMargin)
        .frame(height: 42)
        .background(Theme.codeBlock)
        .overlay(alignment: .bottom) {
            if hasLineBelow {
                HorizontalLine()
            }
        }
    }
}

struct HunkView: View {
    var fileName: String
    var hunk: Hunk
    @State private var showsAllLines = false
    /// Drawing thousands of lines at once would make the window freeze.
    private let maxLines = 300

    var body: some View {
        let shownLines = showsAllLines ? hunk.lines : Array(hunk.lines.prefix(maxLines))
        VStack(alignment: .leading, spacing: 0) {
            ForEach(shownLines) { line in
                CodeRow(line: line, fileName: fileName)
            }
            if shownLines.count < hunk.lines.count {
                TextLink("Show all \(hunk.lines.count) lines") { showsAllLines = true }
                    .font(.system(size: 13))
                    .padding(.horizontal, Layout.cardMargin)
                    .padding(.vertical, 8)
            }
        }
        .padding(.vertical, 8)
    }
}

private struct CodeRow: View {
    var line: DiffLine
    var fileName: String
    @AppStorage(AppSettings.codeTextSize) private var textSize = AppSettings.standardCodeTextSize

    private var rowHeight: Double { return textSize + 10 }

    var body: some View {
        HStack(alignment: .top, spacing: 0) {
            Text("\(line.number)")
                .foregroundStyle(Theme.lineNumber)
                .frame(width: textSize * 3.4, height: rowHeight, alignment: .trailing)
                .padding(.trailing, 14)
            Text(SyntaxColorer.color(line.text, fileName: fileName))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, minHeight: rowHeight, alignment: .leading)
                .fixedSize(horizontal: false, vertical: true)
        }
        .font(Theme.code(textSize))
        .padding(.trailing, 16)
        .background(background)
        .overlay(alignment: .leading) { mark }
    }

    /// A solid bar for added lines and a dashed one for removed lines, so that nobody has to
    /// tell them apart by their color.
    @ViewBuilder
    private var mark: some View {
        let width: CGFloat = 3
        switch line.kind {
        case .same:
            EmptyView()
        case .added:
            Rectangle().fill(Theme.good).frame(width: width).accessibilityLabel("Added")
        case .removed:
            GeometryReader { row in
                Path { path in
                    path.move(to: CGPoint(x: width / 2, y: 0))
                    path.addLine(to: CGPoint(x: width / 2, y: row.size.height))
                }
                .stroke(Theme.bad, style: StrokeStyle(lineWidth: width, dash: [3, 2.5]))
            }
            .frame(width: width)
            .accessibilityLabel("Removed")
        }
    }

    private var background: Color {
        switch line.kind {
        case .same: return Color.clear
        case .added: return Theme.addedRow
        case .removed: return Theme.removedRow
        }
    }
}

/// Why a change was made, and what a second agent thinks of it.
private struct HunkNotesView: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    var notes: HunkNotes

    private var isExplained: Bool { return !notes.explanations.isEmpty }
    private var canAct: Bool { return !model.isWorking(session.id) }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            ForEach(Array(notes.explanations.enumerated()), id: \.offset) { _, explanation in
                VStack(alignment: .leading, spacing: 6) {
                    Text(explanation.title).fontWeight(.semibold)
                    Text(explanation.why)
                    if !explanation.notChosen.isEmpty {
                        Text("\(Text("Not chosen:").foregroundStyle(Theme.soft)) \(explanation.notChosen)")
                            .padding(.top, 3)
                    }
                }
            }
            if !isExplained {
                HStack(spacing: 6) {
                    Text("The agent didn't explain this change.")
                    if canAct {
                        TextLink("Ask why") { model.askWhy(session.id) }
                    }
                }
            }
            ForEach(Array(notes.reviewNotes.enumerated()), id: \.offset) { _, note in
                HorizontalLine(color: isExplained ? Theme.noteLine : Theme.line)
                reviewNote(note)
            }
        }
        .font(.system(size: 13))
        .lineSpacing(4)
        .textSelection(.enabled)
        .fixedSize(horizontal: false, vertical: true)
        .padding(.horizontal, Layout.cardMargin)
        .padding(.vertical, 16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(isExplained ? Theme.note : Color.clear)
    }

    private func reviewNote(_ note: ReviewNote) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Second opinion from \(note.reviewer)").fontWeight(.semibold)
            Text(note.detail)
            if canAct {
                TextLink("Fix this") {
                    model.send("Fix this in \(note.file) near line \(note.line): \(note.detail)", to: session.id)
                }
                .padding(.top, 3)
            }
        }
    }
}

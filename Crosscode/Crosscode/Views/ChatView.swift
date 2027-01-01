import CrosscodeCore
import SwiftUI

/// The messages in a session, with the newest at the bottom.
struct ChatView: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    /// False while the messages from before are put on screen. Only what comes later is animated.
    @State private var isOpen = false

    var body: some View {
        let startsOfTurns = session.items.startsOfTurns
        let answers = finishedAnswers
        ScrollView {
            VStack(alignment: .leading, spacing: Layout.messageSpacing) {
                ForEach(session.items) { item in
                    VStack(alignment: .leading, spacing: 0) {
                        ChatItemView(session: session, item: item, isAnimated: isOpen)
                        if let replyID = answers[item.id] {
                            AnswerActions { textOfReply(replyID) }
                        }
                    }
                    .padding(.top, extraSpace(above: item, startsOfTurns: startsOfTurns))
                    // The options for selected text can reach over the next message.
                    .zIndex(model.selectedText[session.id]?.itemID == item.id ? 1 : 0)
                }
                if let activity = model.visibleActivity(of: session.id) {
                    VStack(alignment: .leading, spacing: 8) {
                        if let checklist = checklistFurtherUp {
                            ChecklistProgress(checklist: checklist)
                        }
                        HStack(spacing: 9) {
                            Spinner()
                            Text(activity)
                                .font(.system(size: 13))
                                .foregroundStyle(Theme.soft)
                                .lineLimit(1)
                                // The old text fades into the new one.
                                .contentTransition(.opacity)
                                .animation(.easeOut(duration: 0.25), value: activity)
                        }
                        .frame(height: 20)
                    }
                    .entrance(isAnimated: isOpen)
                } else if !suggestions.isEmpty {
                    SuggestionList(suggestions: suggestions) { model.useSuggestion($0, in: session.id) }
                        .entrance(isAnimated: isOpen)
                }
            }
            .frame(maxWidth: Layout.columnWidth, alignment: .leading)
            .padding(.horizontal, Layout.columnMargin)
            .padding(.top, 20)
            .padding(.bottom, 28)
            .frame(maxWidth: .infinity)
        }
        .startingAtLatestMessage()
        .onAppear { isOpen = true }
        // An agent can add and remove files, so they are listed again when it starts and when it is done.
        .task(id: FileNamesKey(sessionID: session.id, isWorking: model.isWorking(session.id))) {
            await model.loadFileNames(for: session.id)
        }
    }

    /// What comes on top of the space between all entries. It is negative for entries that belong closer together.
    private func extraSpace(above item: ChatItem, startsOfTurns: Set<UUID>) -> CGFloat {
        if item.id == session.items.first?.id || !item.isFromUser {
            return 0
        }
        let space = startsOfTurns.contains(item.id) ? Layout.turnSpacing : Layout.attachmentSpacing
        return space - Layout.messageSpacing
    }

    /// The entries that end an answer, with the reply to copy there. An answer that the agent
    /// is still working on is not one of them.
    private var finishedAnswers: [UUID: UUID] {
        var answers = session.items.repliesByEndOfAnswer
        if let lastItem = session.items.last, model.isWorking(session.id) {
            answers[lastItem.id] = nil
        }
        return answers
    }

    private func textOfReply(_ id: UUID) -> String {
        guard case .agent(let text) = session.items.first(where: { $0.id == id })?.content else {
            return ""
        }
        return ChecklistText(text).otherText
    }

    /// The checklist of the current work, once newer messages have moved it up.
    /// Nil while it is still at the end of the chat, where everyone can see it.
    private var checklistFurtherUp: Checklist? {
        if case .checklist = session.items.last?.content {
            return nil
        }
        return session.items.latestChecklist
    }

    private struct FileNamesKey: Equatable {
        var sessionID: UUID
        var isWorking: Bool
    }

    /// Hidden once there is text in the message box, so that a suggestion never replaces what the user typed.
    private var suggestions: [String] {
        let draft = model.drafts[session.id] ?? ""
        return draft.isEmpty ? model.suggestions[session.id] ?? [] : []
    }
}

/// What the user may want to ask next. A click puts it in the message box.
private struct SuggestionList: View {
    var suggestions: [String]
    var onChoose: (String) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(suggestions, id: \.self) { suggestion in
                SuggestionButton(suggestion: suggestion) { onChoose(suggestion) }
            }
        }
    }
}

private struct SuggestionButton: View {
    var suggestion: String
    var action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(alignment: .firstTextBaseline, spacing: 9) {
                Image(systemName: "arrow.turn.down.right").font(.system(size: 11)).foregroundStyle(Theme.soft)
                Text(suggestion).multilineTextAlignment(.leading)
            }
            .font(.system(size: 13.5))
            .padding(.horizontal, 14)
            .padding(.vertical, 9)
            .background(isHovered ? Theme.hover : Theme.raised, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
            .overlay { RoundedRectangle(cornerRadius: Layout.rowCorner).strokeBorder(Theme.border) }
            .contentShape(RoundedRectangle(cornerRadius: Layout.rowCorner))
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityHint("Puts this in the message box")
    }
}

private extension View {
    /// Opens a long chat at its newest message and stays there as it grows.
    /// A short chat starts at the top.
    @ViewBuilder
    func startingAtLatestMessage() -> some View {
        if #available(macOS 15.0, *) {
            defaultScrollAnchor(.bottom)
                .defaultScrollAnchor(.top, for: .alignment)
        } else {
            defaultScrollAnchor(.bottom)
        }
    }
}

private struct ChatItemView: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var session: ChatSession
    var item: ChatItem
    var isAnimated: Bool

    var body: some View {
        switch item.content {
        case .user(let text):
            UserMessageWithActions(text: text, onRewind: model.canRewind(session) ? { askToRewind() } : nil) {
                UserMessage(text: text, selection: selection)
            }
        case .images(let images):
            SentImages(images: images)
        case .code(let selection):
            SelectedCode(selection: selection) {
                model.openFile(selection.path, lines: selection.firstLine...selection.lastLine)
            }
        case .openFile(let path):
            OpenFileView(path: path) { model.openFile(path) }
        case .quote(let quote):
            QuoteView(quote: quote)
        case .agent(let text):
            // A checklist in the text moves to its own entry once the message is complete.
            MarkdownText(
                ChecklistText(text).otherText, isAnimated: isAnimated, selection: selection, fileLinks: fileLinks)
        case .tools(let tools):
            let isInProgress = model.isWorking(session.id) && item.id == session.items.latestMessage?.id
            ToolList(
                tools: tools, changedFiles: session.items.changedFiles(byToolsNear: item.id), fileLinks: fileLinks,
                isInProgress: isInProgress, isAnimated: isAnimated)
        case .checklist(let checklist):
            ChecklistView(checklist: checklist)
                .entrance(isAnimated: isAnimated)
        case .plan(let planID):
            if let plan = session.plans.first(where: { $0.id == planID }) {
                PlanView(session: session, plan: plan, isAnimated: isAnimated)
                    .entrance(isAnimated: isAnimated)
            }
        case .changes(let files):
            ChangesSummary(files: files)
                .entrance(isAnimated: isAnimated)
        case .check(let check):
            CheckView(session: session, check: check, isLatest: item.id == session.items.latestMessage?.id)
                .entrance(isAnimated: isAnimated)
        case .plugin(let use):
            PluginInChat(session: session, item: item, use: use)
                .entrance(isAnimated: isAnimated)
        case .notice(let text):
            Text(text)
                .font(.system(size: 13))
                .foregroundStyle(Theme.soft)
                .textSelection(.enabled)
                .entrance(isAnimated: isAnimated)
        case .problem(let text):
            ProblemView(text: text)
                .entrance(isAnimated: isAnimated)
        case .signInNeeded(let harness, let text):
            VStack(alignment: .leading, spacing: 14) {
                ProblemView(text: text)
                Button(harness.signInTitle) { model.signIn(to: harness, for: session) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            }
            .entrance(isAnimated: isAnimated)
        }
    }

    /// Nil until the files of the project are known.
    private var fileLinks: MarkdownText.FileLinks? {
        guard let names = model.fileNames[session.id] else {
            return nil
        }
        return MarkdownText.FileLinks(names: names) { model.openFile($0, mentionedIn: session.id) }
    }

    private func askToRewind() {
        Task {
            overlays.question = await RewindQuestion.make(for: item.id, in: session, model: model)
        }
    }

    /// What the user selected in this message, and what they can do with it.
    private var selection: MarkdownText.Selection {
        var ranges: [NSRange] = []
        if let selectedText = model.selectedText[session.id], selectedText.itemID == item.id {
            ranges = selectedText.ranges
        }
        return MarkdownText.Selection(
            ranges: ranges,
            onChange: { newRanges, text in
                model.selectText(text, ranges: newRanges, itemID: item.id, in: session.id)
            },
            onAdd: { model.attachSelectedText(in: session.id) },
            onHandOff: { model.handOffSelectedText(in: session.id) })
    }
}

/// Says why the work stopped.
private struct ProblemView: View {
    var text: String

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 9) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Theme.bad)
            Text(text).textSelection(.enabled)
        }
        .font(.system(size: 13))
    }
}

/// The part of an earlier message that a message is about.
private struct QuoteView: View {
    var quote: QuotedText
    private let maxVisibleLines = 4

    var body: some View {
        Text(quote.text)
            .font(.system(size: 13))
            .foregroundStyle(Theme.soft)
            .lineSpacing(3)
            .lineLimit(maxVisibleLines)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.leading, 14)
            .overlay(alignment: .leading) {
                RoundedRectangle(cornerRadius: 1.5).fill(Theme.border).frame(width: 3)
            }
            .frame(maxWidth: 560, alignment: .trailing)
            .frame(maxWidth: .infinity, alignment: .trailing)
            .accessibilityLabel("Selected text: \(quote.text)")
    }
}

/// The file that was open when a message was sent. A click opens it again.
private struct OpenFileView: View {
    var path: String
    var onOpen: () -> Void

    var body: some View {
        Button(action: onOpen) {
            HStack(spacing: 6) {
                FileIcon(path: path)
                Text(FileTree.name(of: path)).foregroundStyle(Theme.soft)
            }
            .font(.system(size: 13))
            .lineLimit(1)
        }
        .buttonStyle(.plain)
        .tip(path)
        .accessibilityLabel("Open file: \(path)")
        .frame(maxWidth: .infinity, alignment: .trailing)
    }
}

/// The lines that a message is about.
private struct SelectedCode: View {
    var selection: CodeSelection
    var onOpen: () -> Void
    private let maxVisibleLines = 8

    var body: some View {
        let lines = selection.text.components(separatedBy: "\n")
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                Text(FileTree.name(of: selection.path)).fontWeight(.medium)
                Text(selection.place).foregroundStyle(Theme.soft)
                Spacer(minLength: 16)
                TextLink("Open", action: onOpen)
            }
            .font(.system(size: 13))
            .padding(.horizontal, Layout.cardMargin)
            .frame(height: 40)
            HorizontalLine()
            VStack(alignment: .leading, spacing: 5) {
                ForEach(Array(lines.prefix(maxVisibleLines).enumerated()), id: \.offset) { _, line in
                    Text(SyntaxColorer.color(line, fileName: selection.path))
                }
                if lines.count > maxVisibleLines {
                    Text("and \(lines.count - maxVisibleLines) more lines")
                        .font(.system(size: 12.5))
                        .foregroundStyle(Theme.soft)
                        .padding(.top, 4)
                }
            }
            .font(Theme.code(12))
            .padding(.horizontal, Layout.cardMargin)
            .padding(.vertical, 12)
        }
        .lineLimit(1)
        .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: Layout.cardCorner))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
        .frame(maxWidth: 560, alignment: .trailing)
        .frame(maxWidth: .infinity, alignment: .trailing)
    }
}

private struct UserMessage: View {
    var text: String
    var selection: MarkdownText.Selection

    var body: some View {
        MarkdownText(text, isAsNarrowAsText: true, selection: selection)
            .padding(.horizontal, Layout.cardMargin)
            .padding(.vertical, 11)
            .background(Theme.bubble, in: RoundedRectangle(cornerRadius: Layout.cardCorner))
    }
}

/// What the agent did between two messages. Long lists start closed, but while
/// the agent is still adding to one, its latest actions stay visible.
private struct ToolList: View {
    var tools: [ToolUse]
    /// How much a file changed, by the id of the tool that edited it.
    var changedFiles: [String: ChangedFile]
    /// Nil until the files of the project are known.
    var fileLinks: MarkdownText.FileLinks?
    /// True while the agent can still add to this list.
    var isInProgress: Bool
    var isAnimated: Bool
    @State private var isOpen = false
    private let maxVisibleTools = 3

    private var visibleTools: [ToolUse] {
        if isOpen || tools.count <= maxVisibleTools {
            return tools
        }
        return isInProgress ? Array(tools.suffix(maxVisibleTools)) : []
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            if tools.count > maxVisibleTools {
                Button {
                    isOpen.toggle()
                } label: {
                    HStack(spacing: 8) {
                        // Only the digits that change roll over to the new number.
                        Text("\(tools.count) actions")
                            .fontWeight(.medium)
                            .contentTransition(.numericText(value: Double(tools.count)))
                            .animation(.easeOut(duration: 0.25), value: tools.count)
                        Image(systemName: isOpen ? "chevron.down" : "chevron.right")
                            .font(.system(size: 9, weight: .semibold))
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .entrance(isAnimated: isAnimated)
            }
            ForEach(visibleTools) { tool in
                ToolRow(tool: tool, changedFile: changedFiles[tool.id], fileLinks: fileLinks)
                    .entrance(isAnimated: isAnimated)
                    // New rows have their own entrance. Rows that leave fade out.
                    .transition(.asymmetric(insertion: .identity, removal: .opacity))
            }
        }
        .animation(.easeOut(duration: 0.25), value: visibleTools.map { $0.id })
        .font(.system(size: 13))
        .foregroundStyle(Theme.soft)
    }
}

/// One thing that the agent did, such as "Edited client.go +18 -1". A click on an action with
/// one file opens the file, unless there are details to show.
private struct ToolRow: View {
    var tool: ToolUse
    /// Nil when it is not known how much this action changed.
    var changedFile: ChangedFile?
    var fileLinks: MarkdownText.FileLinks?
    @State private var isOpen = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Button {
                if tool.details.isEmpty, let linkedFile {
                    fileLinks?.onOpen(linkedFile.link)
                } else {
                    isOpen.toggle()
                }
            } label: {
                HStack(spacing: 8) {
                    Text(title).lineLimit(1)
                    if let changedFile {
                        ChangeCounts(files: [changedFile])
                    }
                    if tool.status == .failed {
                        Text("Didn't work").foregroundStyle(Theme.bad)
                    }
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .allowsHitTesting(!tool.details.isEmpty || linkedFile != nil)
            if isOpen {
                CodeBlock(text: tool.details)
            }
        }
    }

    /// The file that this action read or edited. Nil when there is none, or more than one.
    private var linkedFile: FileNames.Match? {
        guard tool.kind == .edit || tool.kind == .read, let matches = fileLinks?.names.links(in: tool.title), matches.count == 1 else {
            return nil
        }
        return matches[0]
    }

    /// The first word says what was done, so it is a bit stronger than the rest.
    private var title: AttributedString {
        var title = AttributedString(tool.title)
        title.foregroundColor = Theme.faint
        let firstWordEnd = tool.title.firstIndex(of: " ") ?? tool.title.endIndex
        if let firstWord = Range(tool.title.startIndex..<firstWordEnd, in: title) {
            title[firstWord].foregroundColor = Theme.soft
            title[firstWord].font = .system(size: 13, weight: .medium)
        }
        if let linkedFile, let name = Range(linkedFile.range, in: title) {
            title[name].foregroundColor = Theme.link
        }
        return title
    }
}

/// The files a turn changed. Opens the panel with the changes.
private struct ChangesSummary: View {
    @Environment(AppModel.self) private var model
    var files: [ChangedFile]
    @State private var isHovered = false
    private let maxShownFiles = 6

    var body: some View {
        if files.isEmpty {
            Text("No files changed.")
                .font(.system(size: 13))
                .foregroundStyle(Theme.soft)
        } else {
            Button {
                model.showChanges()
            } label: {
                VStack(alignment: .leading, spacing: 10) {
                    ViewThatFits(in: .horizontal) {
                        header(showsFolder: true, showsCounts: true)
                        header(showsFolder: false, showsCounts: true)
                        header(showsFolder: false, showsCounts: false)
                    }
                    ForEach(listedFiles.prefix(maxShownFiles), id: \.path) { file in
                        HStack {
                            Text(file.path).foregroundStyle(Theme.soft).lineLimit(1).truncationMode(.middle)
                            Spacer()
                            ChangeCounts(files: [file])
                        }
                        .font(Theme.code(12.5))
                    }
                    if files.count > maxShownFiles {
                        Text("and \(files.count - maxShownFiles) more").foregroundStyle(Theme.soft)
                    }
                }
                .padding(.horizontal, Layout.cardMargin)
                .padding(.vertical, 12)
                .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .onHover { isHovered = $0 }
        }
    }

    /// A single file fits in the first line, so it needs no list.
    private var listedFiles: [ChangedFile] { return files.count == 1 ? [] : files }

    private func header(showsFolder: Bool, showsCounts: Bool) -> some View {
        HStack(spacing: 10) {
            Text(files.count == 1 ? "1 file changed" : "\(files.count) files changed")
                .font(.system(size: 13, weight: .medium))
                .layoutPriority(1)
            if files.count == 1 {
                Text(showsFolder ? files[0].path : FileTree.name(of: files[0].path))
                    .font(Theme.code(12.5))
                    .foregroundStyle(Theme.soft)
                    .truncationMode(.middle)
            }
            if showsCounts {
                ChangeCounts(files: files)
            }
            Spacer(minLength: 0)
            // The whole card is the button. This only shows what a click does.
            Text("Review")
                .font(.system(size: 13, weight: .medium))
                .padding(.horizontal, 12)
                .frame(height: 26)
                .background(isHovered ? Theme.selected : Theme.bubble, in: Capsule())
        }
        .lineLimit(1)
    }
}

private struct CheckView: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    var check: CheckResult
    var isLatest: Bool
    @State private var isShowingOutput = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 9) {
                Image(systemName: check.passed ? "checkmark" : "xmark")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundStyle(check.passed ? Theme.good : Theme.bad)
                    .frame(width: 16)
                Text(check.command).font(Theme.code(12.5))
                Text(check.passed ? "passed" : "failed")
                    .foregroundStyle(check.passed ? Theme.good : Theme.bad)
                if !check.output.isEmpty {
                    TextLink(isShowingOutput ? "Hide output" : "Show output") { isShowingOutput.toggle() }
                }
                if !check.passed && isLatest && !model.isWorking(session.id) {
                    TextLink("Ask to fix") { model.askToFix(check, in: session.id) }
                }
            }
            .font(.system(size: 13))
            if isShowingOutput {
                CodeBlock(text: check.output).padding(.leading, 25)
            }
        }
    }
}

/// The steps of a plan, with the buttons for the current one.
private struct PlanView: View {
    @Environment(AppModel.self) private var model
    var session: ChatSession
    var plan: CodingTask
    var isAnimated: Bool
    private let secondsBetweenSteps = 0.08

    /// Older plans stay in the chat, but only the newest one can be worked on.
    private var isInUse: Bool { return session.plans.last?.id == plan.id }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Text(plan.title).font(.system(size: 13.5, weight: .semibold))
                Spacer()
                Text(progress).font(.system(size: 13)).foregroundStyle(Theme.soft)
            }
            .padding(.horizontal, Layout.cardMargin)
            .frame(height: 48)
            ForEach(Array(plan.steps.enumerated()), id: \.element.id) { index, step in
                HorizontalLine()
                stepRow(step, number: index + 1, isCurrent: isInUse && index == plan.currentStepIndex)
                    // The steps come in one after another.
                    .entrance(isAnimated: isAnimated, delaySeconds: Double(index + 1) * secondsBetweenSteps)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: Layout.cardCorner))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.line) }
    }

    private var progress: String {
        let acceptedCount = plan.steps.filter { $0.status == .accepted }.count
        return "\(acceptedCount) of \(plan.steps.count) done"
    }

    private func stepRow(_ step: Step, number: Int, isCurrent: Bool) -> some View {
        HStack(alignment: .top, spacing: 14) {
            StepCircle(number: number, status: step.status, isCurrent: isCurrent)
            VStack(alignment: .leading, spacing: 6) {
                Text(step.title).font(.system(size: 13.5, weight: .medium))
                if step.status != .accepted {
                    Text(step.goal)
                        .font(.system(size: 13))
                        .foregroundStyle(Theme.soft)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if isCurrent && hasButtons(step) {
                    buttons(for: step, number: number).padding(.top, 10)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, Layout.cardMargin)
        .padding(.vertical, 14)
        .background(isCurrent ? Theme.note : Color.clear)
    }

    /// The panel with the changes has its own button to accept the step.
    private func hasButtons(_ step: Step) -> Bool {
        if model.isWorking(session.id) {
            return false
        }
        return step.status != .review || !model.areChangesOnScreen
    }

    @ViewBuilder
    private func buttons(for step: Step, number: Int) -> some View {
        HStack(spacing: 8) {
            switch step.status {
            case .planned:
                Button("Start step \(number)") { model.writeCurrentStep(session.id) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            case .failed:
                Button("Try step \(number) again") { model.writeCurrentStep(session.id) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
            case .review:
                Button("Accept step") { model.acceptStep(session.id) }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                Button("See changes") { model.showChanges() }
                    .buttonStyle(MainButtonStyle())
            case .writing, .accepted:
                EmptyView()
            }
        }
    }
}

private struct StepCircle: View {
    var number: Int
    var status: Step.Status
    var isCurrent: Bool

    var body: some View {
        ZStack {
            if status == .accepted {
                Circle().fill(Theme.ink)
                Image(systemName: "checkmark")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(Theme.onInk)
            } else {
                if isCurrent {
                    Circle().fill(Theme.accent)
                } else {
                    Circle().strokeBorder(Theme.border, lineWidth: 1.5)
                }
                Text("\(number)")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(isCurrent ? Theme.onAccent : Theme.soft)
            }
        }
        .frame(width: 20, height: 20)
    }
}

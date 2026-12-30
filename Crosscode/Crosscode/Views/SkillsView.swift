import AppKit
import CrosscodeCore
import SwiftUI

/// The page with the skills that the user added to each agent. The list is on the left,
/// and the chosen skill is on the right. Opens with the "/skills" command.
struct SkillsView: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.skillListWidth) private var listWidth = Layout.skillListWidth
    var browser: SkillBrowser
    /// The buttons and fields of a skill need this much.
    private let smallestPageWidth = 380.0

    var body: some View {
        GeometryReader { area in
            columns(listRange: listRange(in: area.size.width))
        }
        .font(.system(size: 13.5))
    }

    /// In a small window, the list gets narrower than the user made it.
    private func listRange(in width: Double) -> ClosedRange<Double> {
        let smallest = Layout.skillListRange.lowerBound
        let largest = min(Layout.skillListRange.upperBound, width - smallestPageWidth)
        return smallest...max(smallest, largest)
    }

    private func columns(listRange: ClosedRange<Double>) -> some View {
        HStack(spacing: 0) {
            SkillList(browser: browser)
                .frame(width: min(listWidth, listRange.upperBound))
            ResizableLine(resizedSide: .left, size: $listWidth, range: listRange)
            Group {
                if browser.isShowingNewSkill {
                    NewSkillPage(browser: browser)
                } else if let skill = browser.selectedSkill {
                    SkillPage(browser: browser, skill: skill)
                } else {
                    noSkill
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private var noSkill: some View {
        ZStack {
            WindowDragArea()
            // While the agents answer, it is not known yet if there are skills.
            if !browser.kinds.isEmpty && browser.answers.count == browser.kinds.count {
                VStack(spacing: 14) {
                    Text("Skills tell your agents how to do a certain kind of work.")
                        .foregroundStyle(Theme.soft)
                    Button("New skill", action: browser.startNewSkill)
                        .buttonStyle(MainButtonStyle(isPrimary: true))
                }
            }
        }
    }
}

// MARK: List

private struct SkillList: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var browser: SkillBrowser
    @State private var searchText = ""
    @FocusState private var isSearchFocused: Bool
    private let margin: CGFloat = 14

    var body: some View {
        VStack(spacing: 0) {
            topBar
            BorderedField(label: "Search", example: "Search by name or description", text: $searchText)
                .focused($isSearchFocused)
                .padding(.horizontal, margin)
                .padding(.bottom, 14)
            HorizontalLine()
            ScrollView {
                VStack(alignment: .leading, spacing: 22) {
                    if model.installedAgents.isEmpty {
                        note("Install an agent first. You can do that from the list of models.")
                    }
                    if browser.newSkill != nil {
                        newSkillRow
                    }
                    if !browser.sharedSkills.isEmpty {
                        VStack(alignment: .leading, spacing: 4) {
                            sectionTitle("All agents")
                            rows(browser.sharedSkills)
                        }
                    }
                    ForEach(model.installedAgents) { kind in
                        section(kind)
                    }
                }
                .padding(.horizontal, margin)
                .padding(.vertical, 16)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .onAppear { isSearchFocused = true }
    }

    private var topBar: some View {
        HStack(spacing: 8) {
            Button(action: model.closeSkills) {
                Image(systemName: "chevron.left").font(.system(size: 12, weight: .semibold))
            }
            .buttonStyle(QuietButtonStyle())
            .tip("Back")
            .accessibilityLabel("Back")
            Text("Skills")
                .font(.system(size: 14.5, weight: .semibold))
                .allowsHitTesting(false)
            Spacer()
            Button(action: browser.startNewSkill) {
                Image(systemName: "plus").font(.system(size: 13, weight: .medium))
            }
            .buttonStyle(QuietButtonStyle())
            .disabled(browser.kinds.isEmpty)
            .tip("New skill")
            .accessibilityLabel("New skill")
        }
        .padding(.horizontal, 10)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea())
    }

    /// Lets the user look at other skills while writing a new one.
    private var newSkillRow: some View {
        let typedName = browser.newSkill?.text.name ?? ""
        return SkillRow(
            title: typedName.isEmpty ? "New skill" : typedName, note: "New", details: "Not created yet",
            isSelected: browser.isShowingNewSkill, hasUnsavedEdits: browser.newSkill?.hasEdits == true,
            action: browser.showNewSkill)
    }

    private func section(_ kind: HarnessKind) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            sectionTitle(kind.name)
            switch browser.answers[kind] {
            case nil:
                HStack(spacing: 0) {
                    Spinner().padding(.leading, 10)
                    note("Looking for skills")
                }
            case .failed(let problem):
                note(problem)
            case .found:
                rows(browser.ownSkills(of: kind))
            }
        }
    }

    private func sectionTitle(_ title: String) -> some View {
        Text(title)
            .font(.system(size: 12.5))
            .foregroundStyle(Theme.faint)
            .padding(.horizontal, 10)
            .padding(.bottom, 4)
            .accessibilityAddTraits(.isHeader)
    }

    @ViewBuilder
    private func rows(_ skills: [Skill]) -> some View {
        let shownSkills = skills.filter { matchesSearch($0) }
        if skills.isEmpty {
            note("No skills of its own.")
        } else if shownSkills.isEmpty {
            note("No skill matches.")
        }
        ForEach(shownSkills) { skill in
            SkillRow(
                title: skill.shortName, note: skill.origin.rawValue, details: skill.details,
                isSelected: !browser.isShowingNewSkill && skill.id == browser.selectedSkill?.id,
                hasUnsavedEdits: browser.hasUnsavedEdits(skill)
            ) {
                browser.select(skill)
            }
            .rightClickMenu { SkillMenu(model: model, overlays: overlays, browser: browser).items(for: skill) }
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).foregroundStyle(Theme.soft).padding(.horizontal, 10)
    }

    private func matchesSearch(_ skill: Skill) -> Bool {
        let search = searchText.trimmingCharacters(in: .whitespaces)
        if search.isEmpty {
            return true
        }
        return skill.name.localizedCaseInsensitiveContains(search)
            || skill.details.localizedCaseInsensitiveContains(search)
    }
}

private struct SkillRow: View {
    var title: String
    /// Where the skill comes from.
    var note: String
    var details: String
    var isSelected: Bool
    var hasUnsavedEdits: Bool
    var action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Text(title).fontWeight(.medium)
                    if hasUnsavedEdits {
                        Circle().fill(Theme.accent).frame(width: 7, height: 7)
                            .accessibilityLabel("Has unsaved edits")
                    }
                    Spacer(minLength: 8)
                    Text(note).font(.system(size: 12)).foregroundStyle(Theme.faint)
                }
                if !details.isEmpty {
                    Text(details).font(.system(size: 12.5)).foregroundStyle(Theme.soft)
                }
            }
            .lineLimit(1)
            .padding(.horizontal, 10)
            .frame(height: 50)
            .background(background, in: RoundedRectangle(cornerRadius: 8))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }

    private var background: Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }
}

// MARK: One skill

/// Shows a skill with its formatting, or the fields of it while the user edits it.
private struct SkillPage: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var browser: SkillBrowser
    var skill: Skill

    var body: some View {
        VStack(spacing: 0) {
            SkillTopBar(title: skill.shortName) {
                if browser.isEditing {
                    Button("Cancel", action: cancel)
                        .buttonStyle(MainButtonStyle())
                    Button("Save") { browser.save() }
                        .buttonStyle(MainButtonStyle(isPrimary: true))
                        .disabled(!browser.hasUnsavedEdits(skill) || browser.assistant?.isWorking == true)
                } else {
                    MenuButton(name: "More", alignsRight: true) {
                        return SkillMenu(model: model, overlays: overlays, browser: browser).items(for: skill)
                    } label: {
                        Image(systemName: "ellipsis").font(.system(size: 14))
                    }
                    .tip("More")
                    if browser.document != nil {
                        Button("Edit", action: browser.startEditing)
                            .buttonStyle(MainButtonStyle())
                    }
                    Button("Use") { model.startMessage(with: skill) }
                        .buttonStyle(MainButtonStyle(isPrimary: true))
                        .tip("Start a message with \(skill.typedText)")
                }
            }
            HorizontalLine()
            if browser.isEditing {
                SaveProblemNote(browser: browser)
                if browser.saveProblem == nil, let warning {
                    NoteBar(text: warning) { EmptyView() }
                }
                SkillEditor(browser: browser, text: text, canChangeName: canChangeName)
                    // Otherwise undo would bring back the text of another skill.
                    .id(SkillStorage.realFile(of: skill))
            } else {
                reader
            }
        }
    }

    // MARK: Reading

    private var reader: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                if !skill.details.isEmpty {
                    Text(skill.details)
                        .foregroundStyle(Theme.soft)
                        .lineSpacing(3)
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                }
                facts
                HorizontalLine()
                if let document = browser.document {
                    MarkdownText(document.text.instructions)
                } else if let readProblem = browser.readProblem {
                    Text(readProblem).foregroundStyle(Theme.soft)
                }
            }
            .frame(maxWidth: Layout.columnWidth, alignment: .leading)
            .padding(.horizontal, Layout.sidePanelMargin)
            .padding(.top, 22)
            .padding(.bottom, 48)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        // Another skill starts at its top.
        .id(skill.id)
    }

    private var facts: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let file = skill.file {
                Text((file as NSString).abbreviatingWithTildeInPath)
                    .font(Theme.code(12))
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                Text("Type \(skill.typedText) in a message to use it with any agent.")
            } else {
                Text("Type \(skill.typedText) in a message to use it with \(skill.harness.name).")
            }
        }
        .font(.system(size: 12.5))
        .foregroundStyle(Theme.soft)
    }

    // MARK: Editing

    private var text: Binding<SkillText> {
        return Binding(get: { browser.document?.text ?? SkillText() }, set: { browser.edit($0) })
    }

    private var canChangeName: Bool {
        let isOwn = skill.origin == .personal || skill.origin == .project
        return isOwn && skill.file?.hasSuffix("/SKILL.md") == true
    }

    /// Nil when the file is the user's own.
    private var warning: String? {
        switch skill.origin {
        case .account:
            return "This skill comes from claude.ai. Claude Code can replace your edits when it syncs. "
                + "Duplicate it to keep your own version."
        case .plugin:
            return "This skill is part of a plugin. An update of the plugin can replace your edits. "
                + "Duplicate it to keep your own version."
        case .personal, .project, .other:
            return nil
        }
    }

    private func cancel() {
        if !browser.hasUnsavedEdits(skill) {
            browser.stopEditing()
            return
        }
        overlays.question = Overlays.Question(
            title: "Discard your edits?", message: "The skill \"\(skill.shortName)\" goes back to how it was.",
            confirmTitle: "Discard", isDestructive: true, onConfirm: { _ in browser.stopEditing() })
    }
}

/// The form for a skill that does not exist yet.
private struct NewSkillPage: View {
    @Environment(Overlays.self) private var overlays
    var browser: SkillBrowser

    var body: some View {
        VStack(spacing: 0) {
            SkillTopBar(title: title) {
                Button("Cancel", action: cancel)
                    .buttonStyle(MainButtonStyle())
                Button("Create") { browser.save() }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                    .disabled(browser.assistant?.isWorking == true)
            }
            HorizontalLine()
            SaveProblemNote(browser: browser)
            SkillEditor(browser: browser, text: text, canChangeName: true)
                // A copy of another skill starts with its own undo steps.
                .id(browser.newSkill?.source?.id)
        }
    }

    private var title: String {
        if let source = browser.newSkill?.source {
            return "Copy of \(source.shortName)"
        }
        return "New skill"
    }

    private var text: Binding<SkillText> {
        return Binding(get: { browser.newSkill?.text ?? SkillText() }, set: { browser.edit($0) })
    }

    private func cancel() {
        if browser.newSkill?.hasEdits != true {
            browser.discardNewSkill()
            return
        }
        overlays.question = Overlays.Question(
            title: "Discard this skill?", message: "It was not created yet, so what you typed will be gone.",
            confirmTitle: "Discard", isDestructive: true, onConfirm: { _ in browser.discardNewSkill() })
    }
}

private struct SkillTopBar<Buttons: View>: View {
    var title: String
    @ViewBuilder var buttons: Buttons

    var body: some View {
        HStack(spacing: 10) {
            Text(title)
                .font(.system(size: 14.5, weight: .semibold))
                .truncationMode(.middle)
                .allowsHitTesting(false)
            Spacer(minLength: 12)
            // A long name gets shorter, not the buttons.
            HStack(spacing: 10) { buttons }.fixedSize()
        }
        .lineLimit(1)
        .padding(.leading, Layout.sidePanelMargin)
        .padding(.trailing, 14)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea())
    }
}

/// What the user can do with a skill, for the button on its page and for a right-click in the list.
@MainActor
private struct SkillMenu {
    var model: AppModel
    var overlays: Overlays
    var browser: SkillBrowser

    func items(for skill: Skill) -> [MenuItem] {
        var items = [MenuItem(title: "Use in a message") { model.startMessage(with: skill) }]
        if let file = skill.file {
            items.append(MenuItem(title: "Duplicate...") { duplicate(skill) })
            items.append(MenuItem(title: "Show in Finder") { model.showInFinder(path: file) })
        }
        items.append(.line())
        if let deletion = browser.deletion(of: skill) {
            items.append(MenuItem(title: "Delete...", isDestructive: true) { askToDelete(skill, deletion) })
        } else {
            items.append(MenuItem(title: "Delete...", details: reasonToKeep(skill), isEnabled: false))
        }
        return items
    }

    private func reasonToKeep(_ skill: Skill) -> String {
        switch skill.origin {
        case .account: return "Remove it on claude.ai"
        case .plugin: return "Belongs to a plugin"
        case .personal, .project, .other: return "Its place is not known"
        }
    }

    private func duplicate(_ skill: Skill) {
        guard browser.newSkill?.hasEdits == true else {
            startCopy(of: skill)
            return
        }
        overlays.question = Overlays.Question(
            title: "Discard your new skill?", message: "You have not created it yet, and the copy would replace it.",
            confirmTitle: "Discard", isDestructive: true, onConfirm: { _ in startCopy(of: skill) })
    }

    private func startCopy(of skill: Skill) {
        do {
            try browser.startCopy(of: skill)
        } catch {
            model.errorMessage = error.localizedDescription
        }
    }

    private func askToDelete(_ skill: Skill, _ deletion: SkillStorage.Deletion) {
        var sentences: [String] = []
        if deletion.isLink {
            sentences.append("This removes the link to the skill. The skill itself stays where it is.")
        } else if deletion.otherFileCount == 0 {
            sentences.append("The skill goes to the Trash.")
        } else {
            let files = deletion.otherFileCount == 1 ? "1 other file" : "\(deletion.otherFileCount) other files"
            sentences.append("The skill goes to the Trash, with \(files) in its folder.")
        }
        let otherAgents = browser.otherAgents(with: skill)
        if browser.isShared(skill) {
            sentences.append("No agent will have it any more.")
        } else if !deletion.isLink && !otherAgents.isEmpty {
            let names = otherAgents.map { $0.name }.joined(separator: " and ")
            sentences.append("\(names) will not have it any more either.")
        }
        overlays.question = Overlays.Question(
            title: "Delete \"\(skill.shortName)\"?", message: sentences.joined(separator: " "),
            confirmTitle: "Delete", isDestructive: true, onConfirm: { _ in delete(skill) })
    }

    private func delete(_ skill: Skill) {
        do {
            try browser.delete(skill)
        } catch {
            model.errorMessage = "Crosscode could not delete the skill. \(error.localizedDescription)"
        }
    }
}

/// Says why saving did not work.
private struct SaveProblemNote: View {
    var browser: SkillBrowser

    var body: some View {
        switch browser.saveProblem {
        case nil:
            EmptyView()
        case .message(let message):
            NoteBar(text: message) { EmptyView() }
        case .otherVersion:
            NoteBar(text: "Something else changed this skill while you were editing it.") {
                Button("Discard my edits") { browser.stopEditing() }
                Button("Save my version") { browser.save(replacesOtherVersion: true) }
            }
        }
    }
}

/// A message above the text, with buttons when there is something to choose.
private struct NoteBar<Buttons: View>: View {
    var text: String
    @ViewBuilder var buttons: Buttons

    var body: some View {
        HStack(spacing: 10) {
            Text(text)
                .font(.system(size: 13))
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 12)
            buttons
        }
        .buttonStyle(MainButtonStyle())
        .padding(.leading, Layout.sidePanelMargin)
        .padding(.trailing, 14)
        .padding(.vertical, 9)
        .background(Theme.note)
        .overlay(alignment: .bottom) { HorizontalLine(color: Theme.noteLine) }
    }
}

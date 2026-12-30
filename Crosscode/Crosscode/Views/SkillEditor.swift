import CrosscodeCore
import SwiftUI

/// The fields and the instructions of a skill, for a new one and for one that has a file already.
struct SkillEditor: View {
    @AppStorage(AppSettings.codeTextSize) private var textSize = AppSettings.standardCodeTextSize
    @AppStorage(AppSettings.colorScheme) private var colorScheme = AppColorScheme.crosscode
    var browser: SkillBrowser
    @Binding var text: SkillText
    /// Plugins and accounts choose the names of their own skills, and a command is named after its file.
    var canChangeName: Bool
    @State private var isShowingWholeFile = false
    private let labelWidth: CGFloat = 88
    private var isNew: Bool { return browser.isShowingNewSkill }

    var body: some View {
        VStack(spacing: 0) {
            if isNew {
                // Comes first, because the agent reads the project for a skill that is only for that one.
                row("Available in") { placeMenu }
                    .disabled(isAgentWorking)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, Layout.sidePanelMargin)
                    .padding(.top, 16)
            }
            if let assistant = browser.assistant {
                SkillAssistantBox(browser: browser, assistant: assistant, canChangeName: canChangeName)
                HorizontalLine()
            }
            form.disabled(isAgentWorking)
        }
    }

    /// What the user types now would be gone when the agent is done.
    private var isAgentWorking: Bool { return browser.assistant?.isWorking == true }

    private var form: some View {
        VStack(spacing: 0) {
            if !isShowingWholeFile {
                fields
                HorizontalLine()
            }
            instructionsBar
            Group {
                if isShowingWholeFile {
                    PlainTextEditor(
                        name: "Text of the whole file", text: $text.wholeFile, textSize: textSize,
                        colorScheme: colorScheme, isEditable: !isAgentWorking)
                } else {
                    PlainTextEditor(
                        name: "Instructions", text: $text.instructions, textSize: textSize, colorScheme: colorScheme,
                        takesKeyboard: !isNew && resultCount == 0, isEditable: !isAgentWorking)
                }
            }
            // The steps to undo are about the text from before the agent changed it.
            .id(resultCount)
        }
        .opacity(isAgentWorking ? 0.5 : 1)
    }

    private var resultCount: Int { return browser.assistant?.resultCount ?? 0 }

    // MARK: Fields

    private var fields: some View {
        VStack(alignment: .leading, spacing: 12) {
            if canChangeName {
                row("Name") {
                    BorderedField(label: "Name", example: "release-notes", text: $text.name)
                }
                nameHint
            }
            row("Description") {
                BorderedField(
                    label: "Description", example: "What it does, and when to use it", text: $text.details, maxLines: 4)
            }
        }
        .padding(.horizontal, Layout.sidePanelMargin)
        .padding(.vertical, 18)
    }

    private func row(_ label: String, @ViewBuilder content: () -> some View) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 0) {
            Text(label)
                .fontWeight(.medium)
                .frame(width: labelWidth, alignment: .leading)
                .accessibilityHidden(true)
            content()
        }
    }

    /// Shows what the name turns into, because agents only accept some characters.
    @ViewBuilder
    private var nameHint: some View {
        let cleanName = SkillText.cleanName(text.name)
        if !cleanName.isEmpty {
            Text("Type /\(cleanName) in a message to use it.")
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.soft)
                .lineLimit(1)
                .padding(.leading, labelWidth)
                .padding(.top, -5)
        }
    }

    private var placeMenu: some View {
        MenuButton(name: "Available in", width: 320, hasBorder: true) {
            return [placeItem(.personal), placeItem(.project)]
        } label: {
            MenuLabel(title: placeName(browser.newSkill?.origin ?? .personal))
        }
    }

    private func placeName(_ origin: Skill.Origin) -> String {
        return origin == .project ? "This project" : "All projects"
    }

    private func placeItem(_ origin: Skill.Origin) -> MenuItem {
        let isPossible = origin == .personal || browser.hasProject
        var details = "Open the skills from a project first"
        if isPossible {
            let folder = browser.folderForNewSkill(origin: origin)
            details = (folder as NSString).abbreviatingWithTildeInPath
        }
        return MenuItem(
            title: placeName(origin), details: details, isChosen: origin == browser.newSkill?.origin,
            isEnabled: isPossible
        ) {
            browser.chooseOrigin(origin)
        }
    }

    // MARK: Instructions

    private var instructionsBar: some View {
        HStack(spacing: 12) {
            Text(isShowingWholeFile ? "Whole file" : "Instructions").fontWeight(.medium).fixedSize()
            if isNew && !isShowingWholeFile {
                Text("What the agent has to do, step by step")
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.faint)
            }
            Spacer(minLength: 0)
            Button(isShowingWholeFile ? "Show fields" : "Edit whole file") { isShowingWholeFile.toggle() }
                .buttonStyle(QuietButtonStyle())
                .fixedSize()
                .tip("The file can also have settings that have no field here")
        }
        .lineLimit(1)
        .padding(.leading, Layout.sidePanelMargin)
        .padding(.trailing, 14)
        .padding(.top, 8)
    }
}

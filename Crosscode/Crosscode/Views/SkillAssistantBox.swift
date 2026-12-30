import CrosscodeCore
import SwiftUI

/// Where the user says what they want, and an agent fills in the rest of the form.
struct SkillAssistantBox: View {
    @Environment(AppModel.self) private var model
    var browser: SkillBrowser
    @Bindable var assistant: SkillAssistant
    var canChangeName: Bool
    @FocusState private var isFocused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            requestBox
            if let problem = assistant.problem {
                note(problem)
            } else if assistant.textBefore != nil {
                HStack(spacing: 10) {
                    note("Check the text below before you \(browser.isShowingNewSkill ? "create" : "save") it.")
                    Spacer(minLength: 0)
                    Button("Undo", action: browser.undoWriting).buttonStyle(QuietButtonStyle())
                }
            }
        }
        .padding(.horizontal, Layout.sidePanelMargin)
        .padding(.vertical, 16)
        // An empty form starts here. Otherwise the user most likely wants to edit the text.
        .task { isFocused = browser.isShowingNewSkill }
    }

    private var requestBox: some View {
        VStack(alignment: .leading, spacing: 8) {
            TextField("Request to the agent", text: $assistant.request, prompt: Text(verbatim: ""), axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(1...4)
                .background(alignment: .leading) {
                    // The text field draws its own example text as dark as typed text.
                    if assistant.request.isEmpty {
                        Text(example).foregroundStyle(Theme.faint).lineLimit(1).accessibilityHidden(true)
                    }
                }
                .focused($isFocused)
                .wrapsLinesAtNewWidth()
                .disabled(assistant.isWorking)
                .onSubmit(start)
                .accessibilityHint(example)
                .padding(.horizontal, 12)
                .padding(.top, 11)
            HStack(spacing: 8) {
                if let activity = assistant.activity {
                    Spinner()
                    Text(activity).foregroundStyle(Theme.soft).truncationMode(.middle)
                    Spacer(minLength: 0)
                    Button("Stop", action: assistant.stop).buttonStyle(MainButtonStyle())
                } else {
                    ModelButton(agent: model.skillWritingAgent) { browser.writingAgent = $0 }
                    Spacer(minLength: 0)
                    Button("Write", action: start)
                        .buttonStyle(MainButtonStyle())
                        .disabled(!assistant.canStart || model.skillWritingAgent == nil)
                }
            }
            .lineLimit(1)
            .padding(.leading, assistant.isWorking ? 12 : 4)
            .padding([.trailing, .bottom], 6)
        }
        .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(Theme.border) }
    }

    private var example: String {
        let isEmpty = browser.isShowingNewSkill && browser.newSkill?.text == SkillText()
        return isEmpty ? "Describe the skill, and an agent writes it" : "Ask an agent to change the skill"
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 12.5))
            .foregroundStyle(Theme.soft)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func start() {
        model.writeSkill(canChangeName: canChangeName)
    }
}

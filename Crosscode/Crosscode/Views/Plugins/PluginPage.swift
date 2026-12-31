import CrosscodeCore
import SwiftUI

/// An installed plugin on a page of its own.
struct PluginPage: View {
    @Environment(AppModel.self) private var model
    var pluginID: String
    /// Only for a chat plugin. A UI plugin keeps its project in the run.
    @State private var chatProjectID: UUID?
    private let widestContent: CGFloat = 960

    var body: some View {
        VStack(spacing: 0) {
            topBar
            HorizontalLine()
            ScrollView {
                VStack(alignment: .leading, spacing: 26) {
                    if let run = model.plugins.run {
                        PluginRunView(run: run, fixTitle: "Start again") { _ in
                            model.reopenPlugin(projectID: run.projectID)
                        }
                    } else if let package, package.manifest.kind == .chat {
                        PluginHeading(manifest: package.manifest)
                        PluginForm(package: package, projectID: chatProjectID, buttonTitle: "Start")
                    }
                }
                .frame(maxWidth: package?.manifest.kind == .chat ? Layout.columnWidth : widestContent)
                .padding(.horizontal, Layout.columnMargin)
                .padding(.vertical, 32)
                .frame(maxWidth: .infinity)
            }
        }
        .onAppear { chatProjectID = model.newSession.projectID }
    }

    private var package: PluginPackage? { return model.installedPlugin(pluginID)?.package }

    private var topBar: some View {
        HStack(spacing: 10) {
            Text(package?.manifest.name ?? pluginID)
                .font(.system(size: 14.5, weight: .semibold))
                .allowsHitTesting(false)
            Spacer(minLength: 12)
            PluginProjectMenu(projectID: model.plugins.run?.projectID ?? chatProjectID) { projectID in
                if model.plugins.run == nil {
                    chatProjectID = projectID
                } else {
                    model.reopenPlugin(projectID: projectID)
                }
            }
            Button("Edit") { model.editPlugin(pluginID) }
                .buttonStyle(QuietButtonStyle())
        }
        .lineLimit(1)
        .padding(.leading, Layout.columnMargin)
        .padding(.trailing, 14)
        .frame(height: Layout.topBarHeight)
        .background(WindowDragArea())
    }
}

/// An installed plugin next to a chat, in the place of the changes.
struct PluginPanel: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let run = model.plugins.run {
            VStack(spacing: 0) {
                HStack {
                    Text(run.package.manifest.name).font(.system(size: 14.5, weight: .semibold)).lineLimit(1)
                    Spacer()
                    Button {
                        model.plugins.closePanel()
                    } label: {
                        Image(systemName: "xmark").font(.system(size: 12, weight: .medium))
                    }
                    .buttonStyle(QuietButtonStyle())
                    .tip("Close")
                    .accessibilityLabel("Close the plugin")
                }
                .padding(.leading, Layout.sidePanelMargin)
                .padding(.trailing, 14)
                .frame(height: Layout.topBarHeight)
                .background(WindowDragArea())
                HorizontalLine()
                ScrollView {
                    PluginRunView(run: run, fixTitle: "Start again") { _ in
                        model.openPlugin(run.package.manifest.id)
                    }
                    .padding(Layout.sidePanelMargin)
                }
            }
            .background(Theme.window)
        }
    }
}

/// The name of a plugin and what it does.
struct PluginHeading: View {
    var manifest: PluginManifest

    var body: some View {
        HStack(spacing: 14) {
            PluginIcon(manifest: manifest, size: 42)
            VStack(alignment: .leading, spacing: 5) {
                Text(manifest.name).font(.system(size: 17, weight: .semibold))
                Text(manifest.description)
                    .foregroundStyle(Theme.soft)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// The questions of a chat plugin. The answers become the first message of a new session,
/// or the next message of a chat.
struct PluginForm: View {
    @Environment(AppModel.self) private var model
    var package: PluginPackage
    var projectID: UUID?
    var buttonTitle: String
    /// Sends the answers to a chat. Nil means that they start a new session.
    var onSend: (([String]) -> Void)?
    var canSend = true
    /// Each answer belongs to the question at the same place.
    @State private var answers: [String]
    private let linesOfLongText = 10

    init(package: PluginPackage, projectID: UUID?, buttonTitle: String) {
        self.package = package
        self.projectID = projectID
        self.buttonTitle = buttonTitle
        _answers = State(initialValue: PluginForm.firstAnswers(for: package))
    }

    init(package: PluginPackage, session: ChatSession, canSend: Bool, onSend: @escaping ([String]) -> Void) {
        self.package = package
        self.projectID = session.projectID
        self.buttonTitle = "Send"
        self.canSend = canSend
        self.onSend = onSend
        _answers = State(initialValue: PluginForm.firstAnswers(for: package))
    }

    private static func firstAnswers(for package: PluginPackage) -> [String] {
        return package.manifest.questions.map { $0.options?.first ?? "" }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 22) {
            let questions = package.manifest.questions
            ForEach(questions.indices, id: \.self) { index in
                VStack(alignment: .leading, spacing: 9) {
                    Text(questions[index].label).fontWeight(.medium)
                    field(for: questions[index], answer: $answers[index])
                }
            }
            HStack(spacing: 12) {
                Button(buttonTitle, action: send)
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                    .disabled(!canStart)
                if model.project(projectID) == nil {
                    Text("Choose a project first.").foregroundStyle(Theme.soft)
                }
            }
        }
        .font(.system(size: 13.5))
    }

    private func send() {
        if let onSend {
            onSend(answers)
        } else {
            model.startChat(with: package, answers: answers, projectID: projectID)
        }
    }

    private var canStart: Bool {
        let hasMessage = package.manifest.firstMessage(answers: answers) != nil
        if onSend != nil {
            return hasMessage && canSend
        }
        return hasMessage && model.project(projectID) != nil && model.isAgentReady
    }

    @ViewBuilder
    private func field(for question: PluginManifest.Question, answer: Binding<String>) -> some View {
        switch question.kind {
        case .text:
            BorderedField(label: question.label, example: question.example ?? "", text: answer)
        case .longText:
            BorderedField(
                label: question.label, example: question.example ?? "", text: answer, maxLines: linesOfLongText)
        case .choice:
            ChoiceMenu(name: question.label, choices: question.options ?? [], selection: answer) { $0 }
        }
    }
}

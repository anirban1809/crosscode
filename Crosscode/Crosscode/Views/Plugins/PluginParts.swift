import AppKit
import CrosscodeCore
import SwiftUI

/// Small parts that the pages about plugins share.
enum PluginLook {
    static func color(_ color: PluginBlock.Color) -> Color {
        switch color {
        case .green: return Theme.greenIcon
        case .yellow: return Theme.yellowIcon
        case .orange: return Theme.orangeIcon
        case .red: return Theme.redIcon
        case .blue: return Theme.blueIcon
        case .purple: return Theme.purpleIcon
        case .gray: return Theme.faint
        }
    }

    /// The same plugin always gets the same color.
    static func color(of pluginID: String) -> Color {
        let colors: [PluginBlock.Color] = [.green, .purple, .orange, .blue, .red, .yellow]
        let sum = pluginID.unicodeScalars.reduce(0) { $0 + Int($1.value) }
        return color(colors[sum % colors.count])
    }
}

struct PluginIcon: View {
    /// Nil for a draft that has no plugin.json yet.
    var manifest: PluginManifest?
    var size: CGFloat = 38
    private let standardPicture = "puzzlepiece.extension"

    var body: some View {
        let color = manifest.map { PluginLook.color(of: $0.id) } ?? Theme.faint
        Image(systemName: picture)
            .font(.system(size: size * 0.42, weight: .medium))
            .foregroundStyle(color)
            .frame(width: size, height: size)
            .background(color.opacity(0.15), in: RoundedRectangle(cornerRadius: size * 0.24))
            .accessibilityHidden(true)
    }

    /// Agents sometimes make up a name for a picture.
    private var picture: String {
        guard let name = manifest?.icon, NSImage(systemSymbolName: name, accessibilityDescription: nil) != nil else {
            return standardPicture
        }
        return name
    }
}

struct PluginTag: View {
    var text: String

    var body: some View {
        Text(text)
            .font(.system(size: 12))
            .foregroundStyle(Theme.soft)
            .padding(.horizontal, 8)
            .frame(height: 20)
            .background(Theme.bubble, in: Capsule())
    }
}

/// Chooses the project that a plugin works with.
struct PluginProjectMenu: View {
    @Environment(AppModel.self) private var model
    var projectID: UUID?
    var onChoose: (UUID) -> Void

    var body: some View {
        MenuButton(name: "Project", width: 260, alignsRight: true) {
            model.library.projects.map { project in
                MenuItem(title: project.name, isChosen: project.id == projectID) { onChoose(project.id) }
            }
        } label: {
            MenuLabel(icon: "folder", title: model.project(projectID)?.name ?? "Choose a project")
        }
        .disabled(model.library.projects.isEmpty)
    }
}

/// Shows a running plugin, with anything that needs the user's attention above it.
struct PluginRunView: View {
    var run: PluginRun
    /// What the button below a problem does. Nil for a problem that has no button.
    var fixTitle: String
    var isFixEnabled = true
    var onFix: (PluginProblem) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if let access = run.requestedAccess {
                AccessCard(access: access) { run.answer(access, isAllowed: $0) }
            }
            if let previewedText = run.previewedText {
                PreviewedTextView(previewedText: previewedText)
            }
            if let problem = run.problem {
                PluginProblemView(
                    title: run.view == nil ? "The plugin can't be shown" : "Something went wrong",
                    problem: problem, fixTitle: fixTitle, isFixEnabled: isFixEnabled) { onFix(problem) }
            }
            if let view = run.view {
                PluginBlockView(block: view, run: run)
                    .disabled(run.hasEnded)
                    .opacity(run.hasEnded ? 0.5 : 1)
            } else if run.problem == nil {
                Spinner().frame(maxWidth: .infinity).padding(.top, 40)
            }
        }
        .font(.system(size: 13.5))
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// Asks whether a plugin that is not installed yet may do something.
private struct AccessCard: View {
    var access: PluginAccess
    var onAnswer: (Bool) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(title).fontWeight(.semibold)
            if case .command(let command) = access {
                Text(command)
                    .font(Theme.code(12.5))
                    .textSelection(.enabled)
                    .padding(12)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(Theme.codeBlock, in: RoundedRectangle(cornerRadius: 8))
            } else {
                Text(details).foregroundStyle(Theme.soft)
            }
            HStack(spacing: 10) {
                Spacer()
                Button("Don't allow") { onAnswer(false) }.buttonStyle(MainButtonStyle())
                Button("Allow") { onAnswer(true) }.buttonStyle(MainButtonStyle(isPrimary: true))
            }
        }
        .padding(16)
        .background(Theme.raised, in: RoundedRectangle(cornerRadius: 12))
        .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.border) }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("The preview asks for permission")
    }

    private var title: String {
        switch access {
        case .files: return "Let the preview read this project's files?"
        case .agent: return "Let the preview ask your agent?"
        case .command: return "Let the preview run this command?"
        }
    }

    private var details: String {
        switch access {
        case .files: return "Files that git ignores are left out."
        case .agent: return "This counts toward your agent's usage."
        case .command: return ""
        }
    }
}

private struct PreviewedTextView: View {
    var previewedText: PluginRun.PreviewedText

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(previewedText.explanation).foregroundStyle(Theme.soft)
            CodeBlock(text: previewedText.text)
        }
    }
}

struct PluginProblemView: View {
    var title: String
    var problem: PluginProblem
    var fixTitle: String
    var isFixEnabled = true
    var onFix: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 9) {
                Image(systemName: "exclamationmark.triangle").foregroundStyle(Theme.bad)
                Text(title).fontWeight(.semibold)
                if let line = problem.line {
                    Text("main.js, line \(line)").font(Theme.code(12)).foregroundStyle(Theme.soft)
                }
            }
            Text(problem.message)
                .foregroundStyle(Theme.soft)
                .lineSpacing(3)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
            Button(fixTitle, action: onFix)
                .buttonStyle(MainButtonStyle())
                .disabled(!isFixEnabled)
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.border) }
    }
}

/// Says what a plugin may do. The install dialog and the builder show the same list.
struct PluginPermissionList: View {
    var package: PluginPackage

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Text("This plugin can").fontWeight(.medium)
            switch package.manifest.kind {
            case .ui: abilities
            case .chat: chat
            }
            HorizontalLine()
            line("lock", limits)
        }
        .font(.system(size: 13.5))
    }

    @ViewBuilder
    private var abilities: some View {
        let permissions = package.manifest.allowed
        if !permissions.commandLines.isEmpty {
            line("terminal", "Run these commands in your project", code: permissions.commandLines.joined(separator: "\n"))
            if permissions.commandLines.contains(where: { $0.contains("{") }) {
                line("curlybraces", "Fill in the parts between braces")
            }
        }
        if permissions.canReadFiles {
            line("doc.text", "Read the files of your project", details: "Files that git ignores are left out.")
        }
        if permissions.canAskAgent {
            line("bubble.left", "Ask your agent", details: "This counts toward your agent's usage.")
        }
        line("text.cursor", "Put text in your message box", details: "You decide if it gets sent.")
    }

    @ViewBuilder
    private var chat: some View {
        line("bubble.left", "Start a conversation with your agent, with these instructions", code: package.instructions)
        if package.manifest.canEditFiles == true {
            line("pencil", "Have your agent change files", details: "Your usual permission settings count.")
        }
    }

    private var limits: String {
        if package.manifest.kind == .chat {
            return "Your agent asks for permission as in any other session."
        }
        if package.manifest.allowed.commandLines.isEmpty {
            return "It can't change files or use the internet."
        }
        return "Apart from these commands, it can't change files or use the internet."
    }

    private func line(_ icon: String, _ title: String, details: String = "", code: String = "") -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Image(systemName: icon).frame(width: 20).foregroundStyle(Theme.soft)
            VStack(alignment: .leading, spacing: 6) {
                Text(title).fixedSize(horizontal: false, vertical: true)
                if !details.isEmpty {
                    Text(details).foregroundStyle(Theme.soft)
                }
                if !code.isEmpty {
                    CodeBlock(text: code)
                }
            }
        }
    }
}

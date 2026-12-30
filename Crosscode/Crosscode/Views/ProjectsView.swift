import AppKit
import CrosscodeCore
import SwiftUI

/// All projects, each with its environments.
struct ProjectsView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        PageLayout(title: "Projects") {
            Button("Import") { model.page = .importProjects }
                .buttonStyle(MainButtonStyle())
                .tip("Add projects from Claude, Codex and other agents")
            Button("New project") { model.sheet = .newProject }
                .buttonStyle(MainButtonStyle(isPrimary: true))
        } content: {
            if model.library.projects.isEmpty {
                Text("Add a project, or import the ones you already use with other agents.").foregroundStyle(Theme.soft)
            }
            ForEach(model.library.projects) { project in
                projectSection(project)
            }
        }
    }

    private func projectSection(_ project: Project) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                VStack(alignment: .leading, spacing: 5) {
                    HStack(spacing: 10) {
                        Text(project.name).font(.system(size: 15, weight: .semibold))
                        if !project.usesGit {
                            Text("Without git")
                                .font(.system(size: 12))
                                .foregroundStyle(Theme.soft)
                                .padding(.horizontal, 8)
                                .frame(height: 20)
                                .background(Theme.bubble, in: Capsule())
                                .tip("Agents work in this folder directly. One session at a time can change it.")
                        }
                    }
                    Text((project.folder as NSString).abbreviatingWithTildeInPath)
                        .foregroundStyle(Theme.soft)
                        .textSelection(.enabled)
                }
                Spacer()
                Button("Editor") { model.showCode(of: project.id) }
                    .buttonStyle(MainButtonStyle())
                    .accessibilityLabel("Open \(project.name) in the editor")
                Button("New session") { model.openNewSession(projectID: project.id) }
                    .buttonStyle(MainButtonStyle())
            }
            .padding(.bottom, 18)
            ForEach(project.environments) { environment in
                HorizontalLine()
                EnvironmentRow(projectID: project.id, environment: environment)
            }
            HorizontalLine()
            AddButton(title: "New environment") { model.openEnvironment(nil, in: project.id) }
                .padding(.top, 10)
        }
    }
}

private struct EnvironmentRow: View {
    @Environment(AppModel.self) private var model
    var projectID: UUID
    var environment: WorkEnvironment
    @State private var isHovered = false

    var body: some View {
        Button {
            model.openEnvironment(environment, in: projectID)
        } label: {
            HStack(spacing: 14) {
                Text(environment.name)
                    .fontWeight(.medium)
                    .frame(width: 150, alignment: .leading)
                column("Check", environment.checkCommand)
                Text(variables)
                    .foregroundStyle(Theme.soft)
                    .frame(width: 80, alignment: .trailing)
                Image(systemName: "chevron.right")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(Theme.faint)
            }
            .lineLimit(1)
            .frame(height: 54)
            .background {
                // Reaches past the text, so the text stays in line with the title.
                RoundedRectangle(cornerRadius: 7)
                    .fill(isHovered ? Theme.hover : Color.clear)
                    .padding(.horizontal, -10)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .rightClickMenu {
            [MenuItem(title: "Remove environment") { model.removeEnvironment(environment.id, from: projectID) }]
        }
        .accessibilityHint("Edits this environment")
    }

    private func column(_ label: String, _ command: String) -> some View {
        HStack(spacing: 7) {
            Text(label).foregroundStyle(Theme.faint)
            if command.isEmpty {
                Text("None").foregroundStyle(Theme.faint)
            } else {
                Text(command).font(Theme.code(12.5))
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var variables: String {
        switch environment.variables.count {
        case 0: return ""
        case 1: return "1 variable"
        default: return "\(environment.variables.count) variables"
        }
    }
}

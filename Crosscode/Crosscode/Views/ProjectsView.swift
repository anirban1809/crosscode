import AppKit
import CrosscodeCore
import SwiftUI

/// All projects. A click on one opens its environments.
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
            } else {
                VStack(spacing: 0) {
                    ForEach(model.library.projects) { project in
                        HorizontalLine()
                        ProjectRow(project: project)
                    }
                    HorizontalLine()
                }
            }
        }
    }
}

/// The columns of a row. The environments line up with the name of the project.
private enum ProjectColumns {
    static let iconSize: CGFloat = 38
    static let spacing: CGFloat = 14
}

private struct ProjectRow: View {
    @Environment(AppModel.self) private var model
    var project: Project

    private var isOpen: Bool { return model.openProjectIDs.contains(project.id) }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: ProjectColumns.spacing) {
                Button(action: openOrClose) { information }
                    .buttonStyle(.plain)
                    .accessibilityValue(isOpen ? "Open" : "Closed")
                    .accessibilityHint(isOpen ? "Hides the environments" : "Shows the environments")
                moreMenu
                Button("New session") { model.openNewSession(projectID: project.id) }
                    .buttonStyle(MainButtonStyle())
                    .accessibilityLabel("New session in \(project.name)")
            }
            .frame(height: 74)
            if isOpen {
                environments
            }
        }
    }

    private var information: some View {
        HStack(spacing: ProjectColumns.spacing) {
            icon
            VStack(alignment: .leading, spacing: 5) {
                HStack(spacing: 9) {
                    Text(project.name).fontWeight(.medium)
                    if !project.usesGit {
                        PluginTag(text: "Without git")
                            .fixedSize()
                            .tip("Agents work in this folder directly. One session at a time can change it.")
                    }
                }
                Text((project.folder as NSString).abbreviatingWithTildeInPath)
                    .foregroundStyle(Theme.soft)
                    .truncationMode(.middle)
            }
            Spacer(minLength: 12)
            HStack(spacing: 7) {
                Text(environmentCount)
                Image(systemName: isOpen ? "chevron.down" : "chevron.right")
                    .font(.system(size: 9, weight: .semibold))
                    .frame(width: 10)
            }
            .foregroundStyle(Theme.faint)
            .fixedSize()
        }
        .lineLimit(1)
        .frame(maxHeight: .infinity)
        // The empty space between the texts belongs to the button too.
        .contentShape(Rectangle())
    }

    /// Looks like the icon of a plugin, in the color that folders have in the editor.
    private var icon: some View {
        let size = ProjectColumns.iconSize
        return Image(systemName: "folder.fill")
            .font(.system(size: size * 0.42))
            .foregroundStyle(Theme.folderIcon)
            .frame(width: size, height: size)
            .background(Theme.folderIcon.opacity(0.15), in: RoundedRectangle(cornerRadius: size * 0.24))
            .accessibilityHidden(true)
    }

    private var environmentCount: String {
        switch project.environments.count {
        case 0: return "No environments"
        case 1: return "1 environment"
        default: return "\(project.environments.count) environments"
        }
    }

    private var moreMenu: some View {
        MenuButton(name: "More for \(project.name)", alignsRight: true) {
            [
                MenuItem(title: "Open in editor") { model.showCode(of: project.id) },
                MenuItem(title: "Show in Finder") { model.showInFinder(path: project.folder) },
                MenuItem(title: "New environment", action: addEnvironment)
            ]
        } label: {
            Image(systemName: "ellipsis").font(.system(size: 14))
        }
    }

    private var environments: some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(project.environments) { environment in
                EnvironmentRow(projectID: project.id, environment: environment)
            }
            ProjectSubRow(icon: "plus", height: 40, action: addEnvironment) {
                Text("New environment").foregroundStyle(Theme.soft)
                Spacer()
            }
        }
        .padding(.bottom, 12)
    }

    private func openOrClose() {
        if isOpen {
            model.openProjectIDs.remove(project.id)
        } else {
            model.openProjectIDs.insert(project.id)
        }
    }

    private func addEnvironment() {
        // So that the user sees the new one after saving it.
        model.openProjectIDs.insert(project.id)
        model.openEnvironment(nil, in: project.id)
    }
}

private struct EnvironmentRow: View {
    @Environment(AppModel.self) private var model
    var projectID: UUID
    var environment: WorkEnvironment

    var body: some View {
        ProjectSubRow(icon: "shippingbox", height: 52) {
            model.openEnvironment(environment, in: projectID)
        } content: {
            VStack(alignment: .leading, spacing: 3) {
                Text(environment.name)
                Text(environment.checkCommand.isEmpty ? "No check command" : environment.checkCommand)
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.soft)
                    .tip(environment.checkCommand)
            }
            Spacer(minLength: 12)
            HStack(spacing: 7) {
                if !environment.variables.isEmpty {
                    Text(variables)
                }
                Image(systemName: "chevron.right")
                    .font(.system(size: 9, weight: .semibold))
                    .frame(width: 10)
            }
            .foregroundStyle(Theme.faint)
            .fixedSize()
        }
        .rightClickMenu {
            [MenuItem(title: "Remove environment") { model.removeEnvironment(environment.id, from: projectID) }]
        }
        .accessibilityHint("Edits this environment")
    }

    private var variables: String {
        let count = environment.variables.count
        return count == 1 ? "1 variable" : "\(count) variables"
    }
}

/// A row below a project. Its icon is below the one of the project, and its text below the project's name.
private struct ProjectSubRow<Content: View>: View {
    var icon: String
    var height: CGFloat
    var action: () -> Void
    @ViewBuilder var content: Content
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 0) {
                Image(systemName: icon)
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.soft)
                    .frame(width: ProjectColumns.iconSize)
                    .padding(.trailing, ProjectColumns.spacing)
                    .accessibilityHidden(true)
                content
            }
            .lineLimit(1)
            .padding(.trailing, 12)
            .frame(height: height)
            .background(isHovered ? Theme.hover : Color.clear, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
    }
}

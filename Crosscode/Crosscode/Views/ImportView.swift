import CrosscodeCore
import SwiftUI

/// Lists the projects that other agents on this Mac already know, so the user can add them.
struct ImportView: View {
    @Environment(AppModel.self) private var model
    /// Nil while Crosscode is looking.
    @State private var foundProjects: [FoundProject]?
    @State private var chosenIDs: Set<String> = []
    @State private var searchText = ""
    /// Nil means: show the projects of all agents.
    @State private var shownSource: FoundProject.Source?
    @State private var includesVariables = false

    var body: some View {
        VStack(spacing: 0) {
            PageLayout(title: "Import projects", onBack: { model.page = .projects }) {
                EmptyView()
            } content: {
                VStack(alignment: .leading, spacing: 20) {
                    Text("Projects you already use with other agents. Importing only adds them to Crosscode's list. Nothing in the folders changes.")
                        .foregroundStyle(Theme.soft)
                        .lineSpacing(3)
                        .fixedSize(horizontal: false, vertical: true)
                    if let foundProjects {
                        list(foundProjects)
                    } else {
                        HStack(spacing: 10) {
                            Spinner()
                            Text("Looking for projects").foregroundStyle(Theme.soft)
                        }
                    }
                }
            }
            if foundProjects?.isEmpty == false {
                HorizontalLine()
                footer
            }
        }
        .task { foundProjects = await model.findProjectsToImport() }
    }

    // MARK: List

    @ViewBuilder
    private func list(_ projects: [FoundProject]) -> some View {
        if projects.isEmpty {
            Text("Crosscode found no other projects.")
        } else {
            HStack(spacing: 10) {
                BorderedField(label: "Search", example: "Search by name or folder", text: $searchText)
                sourceMenu(projects)
                Button(areAllShownChosen ? "Select none" : "Select all", action: chooseAllOrNone)
                    .buttonStyle(MainButtonStyle())
                    .disabled(shownProjects.isEmpty)
            }
            VStack(spacing: 0) {
                ForEach(shownProjects) { found in
                    HorizontalLine()
                    FoundProjectRow(found: found, isChosen: chosenIDs.contains(found.id)) {
                        toggle(found)
                    }
                }
                HorizontalLine()
            }
            if shownProjects.isEmpty {
                Text("No project matches.").foregroundStyle(Theme.soft)
            }
        }
    }

    /// Only offers the agents that have projects.
    private func sourceMenu(_ projects: [FoundProject]) -> some View {
        MenuButton(name: "Show projects from", hasBorder: true, alignsRight: true) {
            var items = [MenuItem(title: "All agents", isChosen: shownSource == nil) { shownSource = nil }]
            for source in FoundProject.Source.allCases {
                let count = projects.filter { $0.sources.contains(source) }.count
                if count > 0 {
                    items.append(MenuItem(title: "\(source.rawValue) (\(count))", isChosen: shownSource == source) {
                        shownSource = source
                    })
                }
            }
            return items
        } label: {
            MenuLabel(title: shownSource?.rawValue ?? "All agents")
        }
    }

    private var shownProjects: [FoundProject] {
        let search = searchText.trimmingCharacters(in: .whitespaces)
        return (foundProjects ?? []).filter { found in
            if let shownSource, !found.sources.contains(shownSource) {
                return false
            }
            return search.isEmpty || found.project.folder.localizedCaseInsensitiveContains(search)
        }
    }

    // MARK: Choosing

    private var chosenProjects: [FoundProject] {
        return (foundProjects ?? []).filter { chosenIDs.contains($0.id) }
    }

    private var areAllShownChosen: Bool {
        return !shownProjects.isEmpty && shownProjects.allSatisfy { chosenIDs.contains($0.id) }
    }

    private func toggle(_ found: FoundProject) {
        if chosenIDs.contains(found.id) {
            chosenIDs.remove(found.id)
        } else {
            chosenIDs.insert(found.id)
        }
    }

    private func chooseAllOrNone() {
        let shownIDs = shownProjects.map { $0.id }
        if areAllShownChosen {
            chosenIDs.subtract(shownIDs)
        } else {
            chosenIDs.formUnion(shownIDs)
        }
    }

    // MARK: Footer

    private var chosenVariableCount: Int {
        var count = 0
        for found in chosenProjects {
            count += found.variableCount
        }
        return count
    }

    private var footer: some View {
        HStack(spacing: 14) {
            if chosenVariableCount > 0 {
                SwitchControl(name: "Import variables too", isOn: $includesVariables)
                VStack(alignment: .leading, spacing: 3) {
                    Text("Import \(chosenVariableCount == 1 ? "1 variable" : "\(chosenVariableCount) variables") too")
                    Text("They can hold secrets, such as keys. Crosscode saves them on this Mac.")
                        .font(.system(size: 12.5))
                        .foregroundStyle(Theme.soft)
                }
            }
            Spacer()
            Button(importTitle) {
                model.importProjects(chosenProjects, includesVariables: includesVariables)
            }
            .buttonStyle(MainButtonStyle(isPrimary: true))
            .disabled(chosenProjects.isEmpty)
        }
        .font(.system(size: 13.5))
        .frame(maxWidth: Layout.columnWidth)
        .padding(.horizontal, Layout.columnMargin)
        .frame(maxWidth: .infinity)
        .frame(height: 74)
    }

    private var importTitle: String {
        switch chosenProjects.count {
        case 0: return "Import"
        case 1: return "Import 1 project"
        default: return "Import \(chosenProjects.count) projects"
        }
    }
}

private struct FoundProjectRow: View {
    var found: FoundProject
    var isChosen: Bool
    var action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 14) {
                CheckMark(isOn: isChosen)
                VStack(alignment: .leading, spacing: 4) {
                    Text(found.project.name).fontWeight(.medium)
                    Text((found.project.folder as NSString).abbreviatingWithTildeInPath)
                        .font(.system(size: 12.5))
                        .foregroundStyle(Theme.soft)
                        .truncationMode(.middle)
                }
                Spacer(minLength: 16)
                VStack(alignment: .trailing, spacing: 4) {
                    Text(found.sources.map { $0.rawValue }.joined(separator: ", "))
                    Text(details).foregroundStyle(Theme.soft)
                }
                .font(.system(size: 12.5))
            }
            .lineLimit(1)
            .frame(height: 62)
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
        .accessibilityAddTraits(isChosen ? .isSelected : [])
    }

    /// Example: "Without git, 2 environments, 3 variables, used 2 days ago"
    private var details: String {
        var parts: [String] = []
        if !found.project.usesGit {
            parts.append("without git")
        }
        if found.project.environments.count > 1 {
            parts.append("\(found.project.environments.count) environments")
        }
        if found.variableCount > 0 {
            parts.append(found.variableCount == 1 ? "1 variable" : "\(found.variableCount) variables")
        }
        if let lastUsed = found.lastUsed {
            parts.append("used " + lastUsed.formatted(.relative(presentation: .named)))
        }
        let text = parts.joined(separator: ", ")
        return text.prefix(1).uppercased() + text.dropFirst()
    }
}

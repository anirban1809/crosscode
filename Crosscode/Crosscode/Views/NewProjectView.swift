import AppKit
import CrosscodeCore
import SwiftUI

/// Opens a folder the user already has, or creates an empty project.
struct NewProjectView: View {
    @Environment(AppModel.self) private var model

    private enum Source {
        case existing
        case new
    }

    @State private var source = Source.existing
    /// The project folder itself, for "Open a folder".
    @State private var existingFolder = ""
    /// Nil while there is no folder, or while Crosscode is still looking at it.
    @State private var folderStatus: ProjectMaker.FolderStatus?
    /// The folder that the new project folder goes in.
    @State private var parentFolder = ""
    @State private var name = ""
    @State private var usesGit = true
    @State private var isAdding = false
    @State private var problem: String?
    @FocusState private var isNameFocused: Bool

    var body: some View {
        SheetLayout(title: "New project") {
            HStack(spacing: 12) {
                SourceCard(
                    icon: "folder", title: "Open a folder", details: "Use code you already have",
                    isSelected: source == .existing
                ) {
                    choose(.existing)
                }
                SourceCard(
                    icon: "plus", title: "Start a new one", details: "Make a new, empty folder",
                    isSelected: source == .new
                ) {
                    choose(.new)
                }
            }
            switch source {
            case .existing: existingProject
            case .new: newProject
            }
            if isGitChoiceVisible {
                gitChoice
            }
            if model.developerTools.isMissing(.git) {
                HStack(spacing: 12) {
                    ProblemText("Crosscode needs Git to keep track of changes, and it is not on this Mac.")
                    Spacer(minLength: 0)
                    Button("Install Git") { model.offerInstallation(of: .git) }
                        .buttonStyle(MainButtonStyle())
                }
            } else if let shownProblem {
                ProblemText(shownProblem)
            }
        } buttons: {
            if isAdding {
                Spinner()
                Text("Getting it ready").foregroundStyle(Theme.soft)
            }
            Spacer()
            Button("Cancel") { model.sheet = nil }
                .buttonStyle(MainButtonStyle())
                .keyboardShortcut(.cancelAction)
                .disabled(isAdding)
            Button(source == .new ? "Create project" : "Add project", action: add)
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .keyboardShortcut(.defaultAction)
                .disabled(!canAdd)
        }
        .onAppear(perform: suggestParentFolder)
        .task(id: existingFolder) { await checkExistingFolder() }
        .onChange(of: model.developerTools.isMissing(.git)) {
            // Without git, Crosscode could not tell whether the folder uses it.
            Task { await checkExistingFolder() }
        }
    }

    // MARK: Parts

    private var existingProject: some View {
        VStack(alignment: .leading, spacing: 9) {
            Text("Folder").fontWeight(.medium)
            FolderField(folder: existingFolder, emptyTitle: "Choose a folder, or drop one here") { folder in
                existingFolder = folder
            }
            if case .usesGit(let topFolder) = folderStatus {
                HStack(spacing: 7) {
                    Image(systemName: "checkmark").font(.system(size: 11, weight: .semibold)).foregroundStyle(Theme.good)
                    Text(gitText(topFolder: topFolder))
                }
                .foregroundStyle(Theme.soft)
                .font(.system(size: 13))
                .padding(.top, 3)
            }
        }
    }

    private var newProject: some View {
        VStack(alignment: .leading, spacing: 22) {
            LabeledField(label: "Name", example: "my-project", text: $name)
                .focused($isNameFocused)
            VStack(alignment: .leading, spacing: 9) {
                Text("Create it in").fontWeight(.medium)
                FolderField(folder: parentFolder, emptyTitle: "Choose where to create it") { folder in
                    parentFolder = folder
                }
            }
        }
        .task { isNameFocused = true }
        .onChange(of: name) { problem = nil }
        .onChange(of: parentFolder) { problem = nil }
    }

    private var gitChoice: some View {
        HStack(alignment: .top, spacing: 20) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Use git").fontWeight(.medium)
                Text(gitExplanation)
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.soft)
                    .lineSpacing(3)
                    // Keeps the panel the same height when the switch changes.
                    .frame(maxWidth: .infinity, minHeight: 56, alignment: .topLeading)
                    .fixedSize(horizontal: false, vertical: true)
            }
            SwitchControl(name: "Use git", isOn: $usesGit)
        }
        .padding(16)
        .overlay { RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.line) }
    }

    private var gitExplanation: String {
        if !usesGit {
            return "Agents change the files in this folder directly. You can still review, keep or discard "
                + "each change, but only one session at a time can work here."
        }
        let benefit = "Each session can work in its own copy, on its own branch, so your folder stays as it is."
        if source == .new {
            return benefit
        }
        return benefit + " Crosscode will start a repository here and commit your files."
    }

    private func gitText(topFolder: String) -> String {
        let chosenFolder = URL(fileURLWithPath: existingFolder).resolvingSymlinksInPath().path
        if topFolder == chosenFolder {
            return "This folder already uses git."
        }
        return "Part of the git project \(shorten(topFolder)), which will be added."
    }

    private func shorten(_ path: String) -> String {
        return (path as NSString).abbreviatingWithTildeInPath
    }

    // MARK: What the user can do

    private var isGitChoiceVisible: Bool {
        if source == .new {
            return true
        }
        switch folderStatus {
        case .hasNoCommits, .doesNotUseGit: return true
        case .usesGit, nil: return false
        }
    }

    private var nameProblem: String? {
        if source == .existing || isAdding {
            return nil
        }
        return ProjectMaker.problem(withName: name, inside: parentFolder)
    }

    private var shownProblem: String? { return problem ?? nameProblem }

    private var canAdd: Bool {
        if isAdding || shownProblem != nil || model.developerTools.isMissing(.git) {
            return false
        }
        switch source {
        case .existing:
            return folderStatus != nil
        case .new:
            let hasName = !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            return hasName && !parentFolder.isEmpty
        }
    }

    // MARK: Actions

    private func choose(_ newSource: Source) {
        source = newSource
        problem = nil
        if newSource == .existing {
            // The problem may have been about this folder.
            Task { await checkExistingFolder() }
        }
    }

    /// New projects usually go next to the last one.
    private func suggestParentFolder() {
        if let lastProject = model.library.projects.last {
            parentFolder = URL(fileURLWithPath: lastProject.folder).deletingLastPathComponent().path
        }
    }

    private func checkExistingFolder() async {
        folderStatus = nil
        problem = nil
        let folder = existingFolder
        if folder.isEmpty {
            return
        }
        do {
            let status = try await ProjectMaker.status(of: folder)
            // The user may have chosen another folder in the meantime.
            if folder == existingFolder {
                folderStatus = status
            }
        } catch {
            if folder == existingFolder && source == .existing {
                problem = error.localizedDescription
            }
        }
    }

    private func add() {
        isAdding = true
        problem = nil
        Task {
            do {
                let project: Project
                if source == .new {
                    project = try await ProjectMaker.createNew(name: name, inside: parentFolder, usesGit: usesGit)
                } else {
                    project = try await ProjectMaker.openExisting(folder: existingFolder, usesGit: usesGit)
                }
                model.addProject(project)
                model.sheet = nil
            } catch {
                problem = error.localizedDescription
            }
            isAdding = false
        }
    }
}

/// One of the two ways to add a project.
private struct SourceCard: View {
    var icon: String
    var title: String
    var details: String
    var isSelected: Bool
    var action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                IconTile { Image(systemName: icon).font(.system(size: 14)) }
                VStack(alignment: .leading, spacing: 3) {
                    Text(title).fontWeight(.medium)
                    Text(details).font(.system(size: 12)).foregroundStyle(Theme.soft)
                }
                .lineLimit(1)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 12)
            .frame(maxWidth: .infinity)
            .frame(height: 64)
            .background(isHovered && !isSelected ? Theme.hover : Color.clear, in: RoundedRectangle(cornerRadius: 12))
            .overlay {
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(isSelected ? Theme.ink : Theme.border, lineWidth: isSelected ? 1.5 : 1)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }
}

/// Shows a folder. The user can click it to choose one, or drop one on it from Finder.
private struct FolderField: View {
    var folder: String
    var emptyTitle: String
    var onChoose: (String) -> Void
    @State private var isHovered = false
    @State private var isDropping = false

    var body: some View {
        Button(action: showFolderChooser) {
            HStack(spacing: 12) {
                Image(systemName: "folder").font(.system(size: 14)).foregroundStyle(Theme.soft)
                if folder.isEmpty {
                    Text(emptyTitle).foregroundStyle(Theme.soft)
                } else {
                    Text((folder as NSString).abbreviatingWithTildeInPath)
                        .truncationMode(.middle)
                }
                Spacer(minLength: 8)
                Text(folder.isEmpty ? "Choose" : "Change").fontWeight(.medium)
            }
            .lineLimit(1)
            .padding(.horizontal, 14)
            .frame(height: 46)
            .background(isHovered || isDropping ? Theme.hover : Color.clear, in: RoundedRectangle(cornerRadius: 8))
            .overlay {
                RoundedRectangle(cornerRadius: 8).strokeBorder(isDropping ? Theme.ink : Theme.border)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .dropDestination(for: URL.self) { urls, _ in
            guard let url = urls.first, url.hasDirectoryPath else {
                return false
            }
            onChoose(url.path)
            return true
        } isTargeted: { isDropping = $0 }
        .accessibilityLabel(emptyTitle)
        .accessibilityValue(folder)
    }

    /// This window belongs to macOS. It also gives Crosscode permission to open the folder.
    private func showFolderChooser() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = "Choose"
        if !folder.isEmpty {
            panel.directoryURL = URL(fileURLWithPath: folder)
        }
        if panel.runModal() == .OK, let url = panel.url {
            onChoose(url.path)
        }
    }
}

private struct ProblemText: View {
    var text: String

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Image(systemName: "exclamationmark.circle").font(.system(size: 12))
            Text(text).fixedSize(horizontal: false, vertical: true)
        }
        .foregroundStyle(Theme.bad)
    }
}

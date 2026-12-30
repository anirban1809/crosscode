import CrosscodeCore
import SwiftUI

/// Chooses the branch that a new session starts from. Stands under the message box.
/// Nothing happens to the project folder until the user sends the message.
struct BranchMenu: View {
    static let name = "Branch"

    @Environment(AppModel.self) private var model
    var project: Project?
    var opensAbove = false
    var showsName = true

    private let largestNameWidth: CGFloat = 150

    var body: some View {
        // A project without git has no branches.
        if let project, project.usesGit {
            menu(for: project)
                .task(id: project.id) { await model.reloadBranches(of: project) }
        }
    }

    private func menu(for project: Project) -> some View {
        let branches = model.branches[project.id] ?? []
        let currentBranch = branches.first { $0.isCurrent }?.name
        let chosenBranch = model.startBranch(of: project.id) ?? currentBranch

        return MenuButton(name: Self.name, width: 340, opensAbove: opensAbove, alignsRight: true) {
            [MenuItem.heading(heading)] + branches.map { branch in
                item(for: branch, isChosen: branch.name == chosenBranch, projectID: project.id)
            }
        } label: {
            MenuLabel(icon: "arrow.triangle.branch", title: showsName ? chosenBranch ?? "No branch" : "")
                .truncationMode(.middle)
                .frame(maxWidth: largestNameWidth)
                .fixedSize(horizontal: true, vertical: false)
        }
        .tip(explanation(chosenBranch: chosenBranch, currentBranch: currentBranch))
        .accessibilityValue(chosenBranch ?? "No branch")
        .disabled(branches.isEmpty)
    }

    private func item(for branch: Branch, isChosen: Bool, projectID: UUID) -> MenuItem {
        let canStart = model.canStart(from: branch)
        var details = ""
        if branch.isCurrent {
            details = "Open in your project folder"
        } else if !canStart {
            details = "Already open in a worktree"
        }
        return MenuItem(title: branch.name, details: details, isChosen: isChosen, isEnabled: canStart) {
            model.setStartBranch(branch, of: projectID)
        }
    }

    private var heading: String {
        switch model.newSessionWorkPlace {
        case .separateCopy: return "Start the worktree from"
        case .projectFolder: return "Switch your project folder to"
        }
    }

    private func explanation(chosenBranch: String?, currentBranch: String?) -> String {
        guard let chosenBranch else {
            return "Starts from the last commit in your project folder."
        }
        if model.newSessionWorkPlace == .separateCopy {
            return "The worktree starts from the last commit on \(chosenBranch)."
        }
        if chosenBranch == currentBranch {
            return "Works on \(chosenBranch), which your project folder has open."
        }
        return "Switches your project folder to \(chosenBranch) when you send the message."
    }
}

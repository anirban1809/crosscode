import CrosscodeCore
import SwiftUI

/// The starting page: pick a project and an environment, then write the first message.
struct NewSessionView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model

        VStack(alignment: .leading, spacing: 20) {
            Spacer(minLength: 0)
            Text(heading)
                .font(.system(size: 28, weight: .medium))
                .multilineTextAlignment(.center)
                .lineLimit(2)
                .frame(maxWidth: .infinity)
                .padding(.bottom, 8)
            if let tool = model.developerTools.offeredTool {
                MissingToolNote(tool: tool, projectName: project?.name)
            }
            if model.library.projects.isEmpty {
                noProjects
            } else {
                Composer(
                    message: $model.newSession.message,
                    images: $model.newSession.images,
                    placeholder: placeholder,
                    agent: model.newSessionAgent,
                    permissions: PermissionChoice(
                        sessionMode: model.newSessionMode, mode: model.newSessionPermissionMode,
                        onChoose: { model.newSession.permissionMode = $0 }),
                    attachedText: model.newSession.handoff?.quote,
                    canSend: project != nil && model.isAgentReady,
                    minLines: 3,
                    opensListsAbove: false,
                    onChooseAgent: { model.newSession.agent = $0 },
                    onSend: { model.startNewSession() },
                    onOpenPlugin: { model.startNewSession(with: $0) },
                    onDetachText: { model.discardHandoff() }
                )
                HStack(spacing: 10) {
                    projectMenu
                    environmentMenu
                    Spacer(minLength: 0)
                    BranchMenu(project: project)
                    WorkPlaceMenu(project: project)
                }
                .lineLimit(1)
                .padding(.horizontal, 8)
            }
            Spacer(minLength: 0)
        }
        .task(id: project?.folder) { model.readProjectLanguages() }
        .frame(maxWidth: Layout.columnWidth)
        .padding(.horizontal, Layout.columnMargin)
        .padding(.top, Layout.topBarHeight)
        // The box looks best a bit above the middle.
        .padding(.bottom, Layout.topBarHeight * 2)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .overlay(alignment: .top) {
            HStack {
                Spacer()
                TerminalButton()
            }
            .padding(.trailing, 14)
            .frame(height: Layout.topBarHeight)
            .background(WindowDragArea())
        }
    }

    private var heading: String {
        if let sourceTitle = model.newSession.handoff?.quote.sourceTitle {
            return "New chat from \"\(sourceTitle)\""
        }
        return "What do you want to change?"
    }

    private var placeholder: String {
        if model.newSession.handoff != nil {
            return "Say what to do with the selected text"
        }
        return "Describe a change, or ask about the code"
    }

    private var noProjects: some View {
        VStack(spacing: 14) {
            Text("Add a project first. You can open a folder you already have, or start a new one.")
                .font(.system(size: 14))
                .foregroundStyle(Theme.soft)
            HStack(spacing: 10) {
                Button("Add a project") { model.sheet = .newProject }
                    .buttonStyle(MainButtonStyle(isPrimary: true))
                Button("Import from other agents") { model.page = .importProjects }
                    .buttonStyle(MainButtonStyle())
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var project: Project? { return model.project(model.newSession.projectID) }

    private var environment: WorkEnvironment? {
        return project?.environments.first { $0.id == model.newSession.environmentID }
    }

    private var projectMenu: some View {
        MenuButton(name: "Project", width: 260) {
            var items: [MenuItem] = []
            for option in model.library.projects {
                items.append(MenuItem(title: option.name, isChosen: option.id == project?.id) {
                    model.newSession.projectID = option.id
                    model.newSession.environmentID = option.environments.first?.id
                })
            }
            if !items.isEmpty {
                items.append(.line())
            }
            items.append(MenuItem(title: "New project...") { model.sheet = .newProject })
            return items
        } label: {
            MenuLabel(icon: "folder", title: project?.name ?? "Choose a project")
        }
    }

    private var environmentMenu: some View {
        MenuButton(name: "Environment", width: 260) {
            var items: [MenuItem] = []
            for option in project?.environments ?? [] {
                items.append(MenuItem(title: option.name, isChosen: option.id == environment?.id) {
                    model.newSession.environmentID = option.id
                })
            }
            items.append(MenuItem(title: "No environment", isChosen: environment == nil) {
                model.newSession.environmentID = nil
            })
            items.append(.line())
            items.append(MenuItem(title: "New environment...") {
                if let project {
                    model.openEnvironment(nil, in: project.id)
                }
            })
            return items
        } label: {
            MenuLabel(icon: "shippingbox", title: environment?.name ?? "No environment")
        }
        .disabled(project == nil)
    }
}

/// Offers to install git, or a language that the project uses.
private struct MissingToolNote: View {
    @Environment(AppModel.self) private var model
    var tool: DeveloperTool
    var projectName: String?

    var body: some View {
        HStack(spacing: 10) {
            Text(text)
                .font(.system(size: 13))
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 12)
            if tool != .git {
                Button("Don't ask again") { model.developerTools.hideOffer(of: tool) }
            }
            Button("Install...") { model.offerInstallation(of: tool) }
                .accessibilityLabel("Install \(tool.name)")
        }
        .buttonStyle(MainButtonStyle())
        .padding(.leading, 16)
        .padding(.trailing, 10)
        .padding(.vertical, 10)
        .background(Theme.note, in: RoundedRectangle(cornerRadius: Layout.cardCorner))
        .overlay { RoundedRectangle(cornerRadius: Layout.cardCorner).strokeBorder(Theme.noteLine) }
    }

    private var text: String {
        if tool == .git {
            return "Crosscode needs Git to keep track of changes, and it is not on this Mac."
        }
        return "\(projectName ?? "This project") uses \(tool.name), which is not on this Mac."
    }
}

/// Chooses whether the agent gets its own copy of the project, or changes the project folder itself.
/// This can't change later, because an agent only finds its conversation again in the same folder.
struct WorkPlaceMenu: View {
    static let name = "Where the agent works"

    @Environment(AppModel.self) private var model
    var project: Project?
    var opensAbove = false
    var showsName = true

    var body: some View {
        if project?.usesGit == false {
            // A separate copy needs git, so there is nothing to choose.
            Text("Works in your project folder")
                .font(.system(size: 13))
                .foregroundStyle(Theme.soft)
                .lineLimit(1)
                .padding(.trailing, 8)
        } else {
            menu
        }
    }

    private var menu: some View {
        let chosenPlace = model.newSessionWorkPlace
        return MenuButton(name: Self.name, width: 400, opensAbove: opensAbove, alignsRight: true) {
            WorkPlace.allCases.map { place in
                MenuItem(title: place.label, details: place.explanation, isChosen: place == chosenPlace) {
                    model.setNewSessionWorkPlace(place, projectID: project?.id)
                }
            }
        } label: {
            MenuLabel(icon: icon(for: chosenPlace), title: showsName ? chosenPlace.label : "")
        }
        .tip(chosenPlace.explanation)
        .accessibilityValue(chosenPlace.label)
        .disabled(project == nil)
    }

    private func icon(for place: WorkPlace) -> String {
        switch place {
        case .separateCopy: return "square.on.square"
        case .projectFolder: return "folder"
        }
    }
}

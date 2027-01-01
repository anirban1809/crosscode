import CrosscodeCore
import SwiftUI

struct SidebarView: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    @AppStorage(AppSettings.grouping) private var grouping = SessionGrouping.project
    @AppStorage(Zoom.settingName) private var zoomPercent = Zoom.normalPercent
    @State private var collapsedSections: Set<String> = []

    /// Asks the user for a name, for a new group or to rename something.
    private enum NameRequest {
        case newGroup(sessionID: UUID?)
        case renameGroup(UUID)

        var title: String {
            switch self {
            case .newGroup: return "New group"
            case .renameGroup: return "Rename group"
            }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            topBar
            if model.isShowingSettings {
                settingsNavigation
            } else {
                mainNavigation
            }
        }
        .padding(.horizontal, 14)
        .frame(maxHeight: .infinity, alignment: .top)
        .background(TintedBackground(color: Theme.sidebar, brightCorner: .bottomLeading))
    }

    /// The round window buttons are on the left of this bar.
    private var topBar: some View {
        let barHeight: CGFloat = 30
        // The window buttons don't zoom, so their place in the layout changes with the zoom.
        let middleOfWindowButtons = Layout.middleOfWindowButtons * Zoom.normalPercent / zoomPercent
        return ChoiceBar(
            name: "View", choices: AppModel.MainView.allCases, selection: shownView, height: barHeight
        ) { $0.label }
            .fixedSize()
            .padding(.top, max(middleOfWindowButtons - barHeight / 2, 5))
            .frame(maxWidth: .infinity, alignment: .trailing)
            .frame(height: Layout.topBarHeight, alignment: .top)
            .background(WindowDragArea())
    }

    /// Choosing the view that is already chosen goes back to it, for example from Settings.
    private var shownView: Binding<AppModel.MainView> {
        return Binding(get: { model.view }, set: { model.showView($0) })
    }

    @ViewBuilder
    private var mainNavigation: some View {
        switch model.view {
        case .chat:
            chatNavigation
        case .code:
            CodeList(code: model.code)
        }

        UsageSection()

        SidebarButton(title: "Settings", icon: "gearshape", isSelected: false) {
            model.openSettings()
        }
        .padding(.bottom, 10)
    }

    /// The pages of Settings. They take the place of the sessions or the files.
    @ViewBuilder
    private var settingsNavigation: some View {
        SidebarButton(title: "Back", icon: "chevron.left", isSelected: false) {
            model.closeSettings()
        }

        Text("Settings")
            .font(.system(size: 12.5))
            .foregroundStyle(Theme.faint)
            .padding(.leading, 8)
            .padding(.top, 20)
            .padding(.bottom, 8)

        VStack(spacing: 4) {
            ForEach(AppModel.SettingsPage.allCases, id: \.self) { page in
                SidebarButton(title: page.label, icon: page.icon, isSelected: model.page == .settings(page)) {
                    model.page = .settings(page)
                }
            }
        }
    }

    @ViewBuilder
    private var chatNavigation: some View {
        VStack(spacing: 4) {
            SidebarButton(title: "New session", icon: "square.and.pencil", isSelected: model.page == .newSession) {
                model.openNewSession()
            }
            SidebarButton(title: "Projects", icon: "folder", isSelected: isOnProjects) {
                model.page = .projects
            }
            SidebarButton(title: "Plugins", icon: "puzzlepiece.extension", isSelected: isOnPlugins) {
                model.openPlugins()
            }
        }

        HStack {
            Text("Sessions")
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.faint)
            Spacer()
            groupingMenu
        }
        .padding(.leading, 8)
        .padding(.top, 20)

        sessionList
    }

    private var isOnProjects: Bool {
        switch model.page {
        case .projects, .environment, .importProjects: return true
        case .newSession, .session, .skills, .plugins, .newPlugin, .plugin, .pluginInfo, .pluginDraft,
             .settings:
            return false
        }
    }

    private var isOnPlugins: Bool {
        switch model.page {
        case .plugins, .newPlugin, .plugin, .pluginInfo, .pluginDraft: return true
        case .newSession, .session, .projects, .environment, .importProjects, .skills, .settings: return false
        }
    }

    // MARK: Sessions

    private var groupingMenu: some View {
        MenuButton(name: "Group sessions by", alignsRight: true) {
            var items = [MenuItem.heading("Group by")]
            for option in SessionGrouping.allCases {
                items.append(MenuItem(title: option.label, isChosen: option == grouping) { grouping = option })
            }
            items.append(.line())
            items.append(MenuItem(title: "New group...") {
                ask(.newGroup(sessionID: nil), currentName: "")
            })
            return items
        } label: {
            MenuLabel(title: grouping.label)
        }
        .tip("Choose how sessions are grouped")
    }

    private var sessionList: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 3) {
                let sections = grouping.makeSections(from: model.library) { model.isWorking($0) }
                ForEach(sections) { section in
                    sectionView(section)
                }
                if sections.isEmpty {
                    Text("Your sessions will show up here.")
                        .font(.system(size: 13))
                        .foregroundStyle(Theme.soft)
                        .padding(8)
                }
            }
            .padding(.bottom, 12)
        }
        .frame(maxHeight: .infinity)
    }

    @ViewBuilder
    private func sectionView(_ section: SessionSection) -> some View {
        let isCollapsed = collapsedSections.contains(section.id)
        SectionHeading(
            section: section,
            isCollapsed: isCollapsed,
            onToggle: {
                if isCollapsed {
                    collapsedSections.remove(section.id)
                } else {
                    collapsedSections.insert(section.id)
                }
            },
            onAdd: addAction(for: section)
        )
        .rightClickMenu { groupMenu(section) }
        if !isCollapsed {
            ForEach(section.sessions.withSubSessionsBelowMainSessions()) { listed in
                SessionRow(
                    session: listed.session, isSubSession: listed.isSubSession, isBelowHeading: true,
                    groupItems: groupItems(for: listed.session))
            }
            if section.sessions.isEmpty {
                Text("No sessions yet")
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.faint)
                    .padding(.leading, SidebarColumns.title)
                    .frame(height: 28)
            }
        }
    }

    /// Projects and the user's own groups have a button for a new session in them.
    private func addAction(for section: SessionSection) -> (() -> Void)? {
        switch section.kind {
        case .project(let projectID): return { model.openNewSession(projectID: projectID) }
        case .group(let groupID): return { model.openNewSession(groupID: groupID) }
        case .other: return nil
        }
    }

    /// Only the user's own groups can be changed.
    private func groupMenu(_ section: SessionSection) -> [MenuItem] {
        guard case .group(let groupID) = section.kind else {
            return []
        }
        return [
            MenuItem(title: "Rename group...") { ask(.renameGroup(groupID), currentName: section.title) },
            MenuItem(title: "Remove group") { model.removeGroup(groupID) }
        ]
    }

    /// The part of a session's menu that moves it to another group.
    private func groupItems(for session: ChatSession) -> [MenuItem] {
        var items = [MenuItem.heading("Move to group")]
        for group in model.library.groups {
            items.append(MenuItem(title: group.name, isChosen: session.groupID == group.id) {
                model.move(session.id, toGroup: group.id)
            })
        }
        if session.groupID != nil {
            items.append(MenuItem(title: "No group") { model.move(session.id, toGroup: nil) })
        }
        items.append(MenuItem(title: "New group...") {
            ask(.newGroup(sessionID: session.id), currentName: "")
        })
        return items
    }

    // MARK: Asking for a name

    private func ask(_ request: NameRequest, currentName: String) {
        overlays.question = Overlays.Question(
            title: request.title, fieldLabel: "Name", startText: currentName, confirmTitle: "Save"
        ) { name in
            save(name, for: request)
        }
    }

    private func save(_ name: String, for request: NameRequest) {
        switch request {
        case .newGroup(let sessionID):
            model.addGroup(named: name, containing: sessionID)
            // Otherwise the new group would not be visible.
            grouping = .group
        case .renameGroup(let groupID):
            model.renameGroup(groupID, to: name)
        }
    }
}

/// Where the icons and the titles in the sidebar start, so that they line up below each other.
private enum SidebarColumns {
    static let icon: CGFloat = 8
    static let iconWidth: CGFloat = 18
    static let spacing: CGFloat = 10
    static let title = icon + iconWidth + spacing
}

private struct SidebarButton: View {
    var title: String
    var icon: String
    var isSelected: Bool
    var action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: SidebarColumns.spacing) {
                Image(systemName: icon)
                    .font(.system(size: 13))
                    .frame(width: SidebarColumns.iconWidth)
                    .foregroundStyle(Theme.soft)
                Text(title)
                Spacer()
            }
            .font(.system(size: 13.5))
            .padding(.horizontal, SidebarColumns.icon)
            .frame(height: 32)
            .background(background, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
    }

    private var background: Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }
}

private struct SectionHeading: View {
    var section: SessionSection
    var isCollapsed: Bool
    var onToggle: () -> Void
    var onAdd: (() -> Void)?
    @Environment(\.accessibilityVoiceOverEnabled) private var isVoiceOverOn
    @State private var isHovered = false

    var body: some View {
        HStack(spacing: 0) {
            Button(action: onToggle) {
                HStack(spacing: SidebarColumns.spacing) {
                    icon
                        .foregroundStyle(Theme.soft)
                        .frame(width: SidebarColumns.iconWidth)
                    Text(section.title)
                        .font(.system(size: 13.5))
                        .lineLimit(1)
                    Spacer()
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityValue(isCollapsed ? "Closed" : "Open")
            if let onAdd {
                Button(action: onAdd) {
                    Image(systemName: "plus").font(.system(size: 12))
                }
                .buttonStyle(QuietButtonStyle())
                .tip("New session in \(section.title)")
                .accessibilityLabel("New session in \(section.title)")
                .opacity(isHovered || isVoiceOverOn ? 1 : 0)
            }
        }
        .padding(.leading, SidebarColumns.icon)
        .frame(height: 32)
        .contentShape(Rectangle())
        .onHover { isHovered = $0 }
        .padding(.top, 8)
    }

    /// Projects and groups look like folders. The arrow shows up under the pointer, and stays for a closed one.
    @ViewBuilder
    private var icon: some View {
        if isHovered || isCollapsed || section.kind == .other {
            Image(systemName: isCollapsed ? "chevron.right" : "chevron.down").font(.system(size: 9, weight: .semibold))
        } else {
            Image(systemName: "folder").font(.system(size: 13))
        }
    }
}

struct SessionRow: View {
    @Environment(AppModel.self) private var model
    @Environment(Overlays.self) private var overlays
    var session: ChatSession
    /// Moves the row to the right, below its main session.
    var isSubSession = false
    /// Lines up the title with the one of the heading above.
    var isBelowHeading = false
    /// Extra menu items, for a list that shows the user's groups.
    var groupItems: [MenuItem] = []
    @State private var isHovered = false
    private let subSessionIndent: CGFloat = 20

    private var isSelected: Bool { return model.page == .session(session.id) }

    var body: some View {
        Button {
            model.openSession(session.id)
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 8) {
                    Text(session.title).font(.system(size: 13.5))
                    Spacer(minLength: 0)
                    if hasSummary {
                        StatusMark(status: status)
                    } else {
                        homeViewIcon
                        ageText
                    }
                }
                if hasSummary {
                    HStack(spacing: 8) {
                        Text(summary)
                            .font(.system(size: 12))
                            .foregroundStyle(Theme.soft)
                        Spacer(minLength: 0)
                        homeViewIcon
                        ageText
                    }
                }
            }
            .lineLimit(1)
            .padding(.leading, isBelowHeading ? SidebarColumns.title : 10)
            .padding(.trailing, 10)
            .frame(height: hasSummary ? 48 : 32)
            .background(background, in: RoundedRectangle(cornerRadius: Layout.rowCorner))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(.leading, isSubSession ? subSessionIndent : 0)
        .onHover { isHovered = $0 }
        .tip(session.title)
        .accessibilityLabel(accessibilityLabel)
        .rightClickMenu { menu }
    }

    /// A session that is done only has its title. The others say what is going on, or what they wait for.
    private var hasSummary: Bool { return status != .quiet }

    private var ageText: some View {
        Text(age).font(.system(size: 12)).foregroundStyle(Theme.faint)
    }

    /// The list in the chat view only has chats, so there the icon would say nothing.
    @ViewBuilder
    private var homeViewIcon: some View {
        if model.view == .code {
            Image(systemName: homeView.icon)
                .font(.system(size: 10))
                .foregroundStyle(Theme.faint)
                .tip("Opens in the \(homeView.label.lowercased()) view")
        }
    }

    private var menu: [MenuItem] {
        var items = [MenuItem(title: "Rename...", action: askForName)]
        if let workspace = session.workspace {
            items.append(MenuItem(title: "Show files in Finder") { model.showInFinder(workspace) })
        }
        if !groupItems.isEmpty {
            items.append(.line())
            items += groupItems
        }
        items.append(.line())
        items.append(MenuItem(title: "Remove from list") { model.removeFromList(session.id) })
        return items
    }

    private func askForName() {
        overlays.question = Overlays.Question(
            title: "Rename session", fieldLabel: "Name", startText: session.title, confirmTitle: "Save"
        ) { name in
            model.renameSession(session.id, to: name)
        }
    }

    private var accessibilityLabel: String {
        let kind = isSubSession ? "Sub-session, " : ""
        return "\(kind)\(session.title), \(status.label), \(summary), \(homeView.label.lowercased()) view"
    }

    private var homeView: AppModel.MainView { return model.homeView(of: session) }

    private var summary: String { return session.summary(activity: model.visibleActivity(of: session.id)) }

    private var status: SessionStatus {
        return SessionStatus(session: session, isWorking: model.isWorking(session.id))
    }

    private var background: Color {
        if isSelected {
            return Theme.selected
        }
        return isHovered ? Theme.hover : Color.clear
    }

    private var age: String {
        let minute = 60.0
        let hour = 60 * minute
        let day = 24 * hour
        let seconds = Date().timeIntervalSince(session.updatedAt)
        if seconds < minute {
            return "now"
        }
        if seconds < hour {
            return "\(Int(seconds / minute))m"
        }
        if seconds < day {
            return "\(Int(seconds / hour))h"
        }
        return "\(Int(seconds / day))d"
    }
}

/// A small mark that says whether a session needs the user.
private struct StatusMark: View {
    var status: SessionStatus

    var body: some View {
        Group {
            switch status {
            case .working:
                Spinner(size: 11)
            case .needsReview:
                Circle().fill(Theme.accent).frame(width: 8, height: 8)
            case .stopped:
                Circle().fill(Theme.bad).frame(width: 8, height: 8)
            case .quiet:
                Circle().strokeBorder(Theme.border, lineWidth: 1.5).frame(width: 8, height: 8)
            }
        }
        .frame(width: 12)
        .tip(status.label)
    }
}

/// How much of the agents' limits is used: all together, and for each agent when open.
private struct UsageSection: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.showsEachAgent) private var isOpen = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            overall
            if isOpen {
                ForEach(model.harnesses) { harness in
                    agentRow(harness)
                }
            }
        }
        .padding(.horizontal, SidebarColumns.icon)
        .padding(.top, 8)
        .padding(.bottom, isOpen ? 14 : 0)
    }

    private var overall: some View {
        let usedPercent = HarnessInfo.overallUsedPercent(of: model.harnesses)
        return Button {
            isOpen.toggle()
        } label: {
            HStack(spacing: 12) {
                Text("Usage").font(.system(size: 13.5))
                if let usedPercent {
                    UsageBar(usedPercent: usedPercent)
                    Text("\(Int(usedPercent.rounded()))%")
                        .font(.system(size: 12))
                        .monospacedDigit()
                        .foregroundStyle(Theme.soft)
                        .accessibilityLabel("\(Int(usedPercent.rounded()))% used")
                } else {
                    Spacer()
                }
                Image(systemName: isOpen ? "chevron.down" : "chevron.up")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(Theme.faint)
            }
            .frame(height: 32)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .tip("The average of your agents. Each agent counts with its fullest limit, once it has reported it.")
        .accessibilityHint(isOpen ? "Hides each agent" : "Shows each agent")
    }

    private func agentRow(_ harness: HarnessInfo) -> some View {
        VStack(spacing: 8) {
            HStack {
                Text(harness.kind.name)
                Spacer()
                status(of: harness)
            }
            .font(.system(size: 13))
            if harness.isReady {
                ForEach(harness.limits, id: \.lengthMinutes) { limit in
                    limitRow(limit)
                }
            }
        }
    }

    private func limitRow(_ limit: UsageLimit) -> some View {
        HStack(spacing: 10) {
            Text(limit.name)
                .frame(width: 52, alignment: .leading)
            UsageBar(usedPercent: limit.usedPercent)
            Text("\(Int(limit.usedPercent.rounded()))%")
                .monospacedDigit()
                .frame(width: 36, alignment: .trailing)
        }
        .font(.system(size: 12))
        .foregroundStyle(Theme.soft)
        .tip(resetText(limit))
        .accessibilityElement(children: .combine)
    }

    private func resetText(_ limit: UsageLimit) -> String {
        guard let resetsAt = limit.resetsAt else {
            return ""
        }
        return "Resets \(resetsAt.formatted(date: .abbreviated, time: .shortened))"
    }

    @ViewBuilder
    private func status(of harness: HarnessInfo) -> some View {
        switch harness.status {
        case .loading:
            Text("Checking").foregroundStyle(Theme.soft)
        case .notInstalled:
            TextLink("Install") { model.offerInstallation(of: harness.kind) }
                .accessibilityLabel("Install \(harness.kind.name)")
        case .signInNeeded:
            TextLink(harness.kind.shortSignInTitle) { model.signIn(to: harness.kind) }
                .accessibilityLabel(harness.kind.signInTitle)
        case .unavailable(let reason):
            Text("Not available").foregroundStyle(Theme.soft).tip(reason)
        case .ready:
            // The limits are shown below the name, once the agent has reported them.
            if harness.limits.isEmpty {
                Text("Ready").foregroundStyle(Theme.soft)
            }
        }
    }
}

private struct UsageBar: View {
    var usedPercent: Double

    var body: some View {
        GeometryReader { space in
            let share = min(max(usedPercent / 100, 0), 1)
            ZStack(alignment: .leading) {
                Capsule().fill(Theme.track)
                Capsule().fill(Theme.ink).frame(width: space.size.width * share)
            }
        }
        .frame(height: 4)
        .accessibilityHidden(true)
    }
}

import AppKit
import CrosscodeCore
import SwiftUI

/// Shows one page of Settings. The sidebar has the list of pages.
struct SettingsView: View {
    var page: AppModel.SettingsPage

    var body: some View {
        switch page {
        case .appearance: AppearanceSettings()
        case .sessions: SessionSettings()
        case .editor: EditorSettings()
        case .agents: AgentSettings()
        case .languages: LanguageSettings()
        case .files: FileSettings()
        }
    }
}

// MARK: Pages

private struct AppearanceSettings: View {
    @AppStorage(Appearance.settingName) private var appearance = Appearance.system
    @Bindable private var chosenColorScheme = ChosenColorScheme.shared
    @AppStorage(Zoom.settingName) private var zoomPercent = Zoom.normalPercent
    @AppStorage(AppSettings.chatTextSize) private var chatTextSize = AppSettings.standardChatTextSize
    @AppStorage(AppSettings.codeTextSize) private var codeTextSize = AppSettings.standardCodeTextSize
    @AppStorage(AppSettings.terminalTextSize) private var terminalTextSize = AppSettings.standardTerminalTextSize
    @AppStorage(AppSettings.grouping) private var grouping = SessionGrouping.project

    var body: some View {
        SettingsPageLayout(page: .appearance) {
            SettingsSection {
                SettingsRow(title: "Theme") {
                    ChoiceBar(name: "Theme", choices: Appearance.allCases, selection: $appearance) { $0.label }
                        .fixedSize()
                }
                SettingsRow(title: "Color scheme", details: "Also colors code and the terminal. Each one has a light and a dark version.") {
                    ChoiceMenu(
                        name: "Color scheme", choices: AppColorScheme.allCases, selection: $chosenColorScheme.scheme
                    ) { $0.label }
                }
                SettingsRow(title: "Zoom", details: "Makes everything larger or smaller. You can also press \u{2318}+ and \u{2318}-, or \u{2318}0 for normal size.") {
                    SizeControl(name: "Zoom", size: $zoomPercent, range: Zoom.range, step: Zoom.stepPercent, unit: "%")
                }
                SettingsRow(title: "Chat text size") {
                    SizeControl(name: "Chat text size", size: $chatTextSize, range: 12...20)
                }
                SettingsRow(title: "Code text size") {
                    SizeControl(name: "Code text size", size: $codeTextSize, range: 10...18)
                }
                SettingsRow(title: "Terminal text size") {
                    SizeControl(name: "Terminal text size", size: $terminalTextSize, range: 10...18)
                }
                SettingsRow(title: "Group sessions") {
                    ChoiceMenu(name: "Group sessions", choices: SessionGrouping.allCases, selection: $grouping) { $0.label }
                }
            }
        }
    }
}

private struct SessionSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.defaultMode) private var defaultMode = SessionMode.edit
    @AppStorage(AppSettings.defaultPermissionMode) private var defaultPermissionMode = PermissionMode.standard
    @AppStorage(AppSettings.defaultWorkPlace) private var defaultWorkPlace = AppSettings.standardWorkPlace
    @AppStorage(AppSettings.branchPrefix) private var branchPrefix = AppSettings.standardBranchPrefix
    @AppStorage(AppSettings.runsChecks) private var runsChecks = true
    @AppStorage(AppSettings.opensChanges) private var opensChanges = true
    @AppStorage(AppSettings.suggestsActions) private var suggestsActions = true
    /// Watching these makes the page redraw when the default agent changes.
    @AppStorage(AppSettings.defaultHarness) private var defaultHarness = ""
    @AppStorage(AppSettings.defaultModel) private var defaultModel = ""

    var body: some View {
        SettingsPageLayout(page: .sessions) {
            newSessions
            afterAnswers
            afterChanges
        }
    }

    private var newSessions: some View {
        SettingsSection(title: "New sessions") {
            SettingsRow(title: "Agent and model") {
                ModelButton(agent: model.defaultAgent, hasBorder: true) { model.setDefaultAgent($0) }
            }
            if let agent = model.defaultAgent, !model.effortLevels(of: agent).isEmpty {
                SettingsRow(title: "Effort", details: "More effort is slower and uses more of your plan.") {
                    EffortMenu(agent: agent, hasBorder: true) { model.setDefaultAgent($0) }
                }
            }
            SettingsRow(title: "Mode", details: defaultMode.explanation) {
                ChoiceMenu(
                    name: "Mode", choices: SessionMode.allCases, selection: $defaultMode,
                    title: { $0.label }, details: { $0.explanation }, width: 380)
            }
            SettingsRow(title: "Permissions", details: defaultPermissionMode.explanation(for: .claudeCode)) {
                ChoiceMenu(
                    name: "Permissions", choices: PermissionMode.allCases, selection: $defaultPermissionMode,
                    title: { $0.label }, details: { $0.explanation(for: .claudeCode) }, width: 400)
                .onChange(of: defaultPermissionMode) { model.newSession.permissionMode = nil }
            }
            SettingsRow(title: "Work in", details: workPlaceDetails) {
                ChoiceMenu(
                    name: "Work in", choices: WorkPlace.allCases, selection: $defaultWorkPlace,
                    title: { $0.label }, details: { $0.explanation }, width: 400)
                .onChange(of: defaultWorkPlace) { model.newSession.workPlace = nil }
            }
            SettingsRow(title: "Branch prefix", details: "For worktrees. Example: \(exampleBranch)") {
                BorderedField(label: "Branch prefix", example: "None", text: $branchPrefix, usesCodeFont: true)
                    .frame(width: 200)
            }
        }
    }

    private var workPlaceDetails: String {
        return defaultWorkPlace.explanation + " Projects without git always use the project folder."
    }

    private var exampleBranch: String {
        return Workspace.makeBranchName(prefix: branchPrefix, name: "Fix the login page", shortID: "4f2a91")
    }

    private var afterAnswers: some View {
        SettingsSection(title: "After each answer") {
            SettingsRow(title: "Suggest what to do next", details: "A small model writes them. It uses a little of your plan.") {
                SwitchControl(name: "Suggest what to do next", isOn: $suggestsActions)
            }
        }
    }

    private var afterChanges: some View {
        SettingsSection(title: "After each change") {
            SettingsRow(title: "Run the environment's check", details: "Step by step always runs it.") {
                SwitchControl(name: "Run the environment's check", isOn: $runsChecks)
            }
            SettingsRow(title: "Open the changes panel") {
                SwitchControl(name: "Open the changes panel", isOn: $opensChanges)
            }
        }
    }
}

private struct EditorSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.languageServers) private var usesLanguageServers = true
    /// Nil while Crosscode is still looking for them.
    @State private var installedServers: [InstalledLanguageServer]?

    var body: some View {
        SettingsPageLayout(page: .editor) {
            SettingsSection {
                SettingsRow(
                    title: "Language servers",
                    details: "They find mistakes and suggest names while you type. Some run parts of a project to understand it."
                ) {
                    SwitchControl(name: "Language servers", isOn: $usesLanguageServers)
                        .onChange(of: usesLanguageServers) { model.code.languageServerSettingChanged() }
                }
            }
            SettingsSection(title: "Installed language servers") {
                installedServerRows
            }
        }
        .task { installedServers = await LanguageServerKind.findInstalled() }
    }

    @ViewBuilder private var installedServerRows: some View {
        if let installedServers {
            ForEach(installedServers) { server in
                SettingsRow(title: server.name, details: (server.path as NSString).abbreviatingWithTildeInPath) {
                    Text(server.languageName).foregroundStyle(Theme.soft)
                }
            }
            if installedServers.isEmpty {
                SettingsRow(title: "None found", details: "Open a code file in the editor to install one for its language.") {
                    EmptyView()
                }
            }
        } else {
            SettingsRow(title: "Looking for language servers") {
                EmptyView()
            }
        }
    }
}

private struct AgentSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        SettingsPageLayout(page: .agents) {
            SettingsSection {
                ForEach(model.harnesses.filter { !$0.kind.usesAPIKey }) { harness in
                    SettingsRow(title: harness.kind.name, details: details(of: harness)) {
                        if harness.status == .notInstalled {
                            Button("Install") { model.offerInstallation(of: harness.kind) }
                                .buttonStyle(MainButtonStyle())
                                .accessibilityLabel("Install \(harness.kind.name)")
                        } else {
                            HStack(spacing: 20) {
                                ForEach(harness.limits, id: \.lengthMinutes) { limit in
                                    Text("\(limit.name) \(Int(limit.usedPercent.rounded()))%")
                                        .foregroundStyle(Theme.soft)
                                }
                                if harness.kind.canSignInHere {
                                    Button("Sign in") { model.signIn(to: harness.kind) }
                                        .buttonStyle(MainButtonStyle())
                                        .accessibilityLabel("Sign in to \(harness.kind.name)")
                                }
                            }
                        }
                    }
                }
                SettingsRow(title: "Look for agents and models again") {
                    Button("Refresh") { model.refreshHarnesses() }
                        .buttonStyle(MainButtonStyle())
                }
            }
            if let openRouter = model.harness(.openRouter) {
                OpenRouterSettings(harness: openRouter, modelDetails: details(of: openRouter))
            }
        }
    }

    private func details(of harness: HarnessInfo) -> String {
        switch harness.status {
        case .loading: return "Checking"
        case .notInstalled: return "Not installed"
        case .signInNeeded:
            return harness.kind.usesAPIKey ? "Add a key to use models from many companies" : "Not signed in"
        case .unavailable(let reason): return reason
        case .ready:
            let count = harness.models.count
            if harness.kind.usesAPIKey {
                return "\(count) models that can work as an agent. They run through Claude Code."
            }
            if !harness.kind.canSignInHere {
                let modelCount = count == 1 ? "1 model" : "\(count) models"
                return "\(modelCount). To add your accounts, run \"\(harness.kind.loginCommand)\" in Terminal."
            }
            return count == 1 ? "1 model on your account" : "\(count) models on your account"
        }
    }
}

private struct LanguageSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        SettingsPageLayout(page: .languages) {
            SettingsSection {
                ToolRow(tool: .git)
            }
            SettingsSection(title: "Languages") {
                ForEach(DeveloperTool.all.filter { $0 != .git }) { tool in
                    ToolRow(tool: tool)
                }
                SettingsRow(title: "Look for them again", details: "After you installed something outside Crosscode") {
                    Button("Refresh") { Task { await model.developerTools.lookAgain() } }
                        .buttonStyle(MainButtonStyle())
                        .disabled(model.developerTools.isLooking)
                }
            }
        }
    }
}

/// Git or a language, with its version or a button to install it.
private struct ToolRow: View {
    @Environment(AppModel.self) private var model
    var tool: DeveloperTool

    var body: some View {
        SettingsRow(title: tool.name, details: details) {
            HStack(spacing: 20) {
                if let installedTool {
                    Text(installedTool.version).foregroundStyle(Theme.soft)
                }
                if model.developerTools.isMissing(tool) {
                    Button(installedTool == nil ? "Install" : "Install newer") { model.offerInstallation(of: tool) }
                        .buttonStyle(MainButtonStyle())
                        .accessibilityLabel("Install \(tool.name)")
                }
            }
        }
    }

    private var installedTool: InstalledTool? { return model.developerTools.installed?[tool.name] }

    private var details: String {
        if model.developerTools.installed == nil {
            return "Checking"
        }
        guard let installedTool else {
            return tool.purpose.isEmpty ? "Not installed" : "\(tool.purpose). Not installed."
        }
        if installedTool.isOld {
            return "The old version that comes with macOS"
        }
        return (installedTool.path as NSString).abbreviatingWithTildeInPath
    }
}

private struct FileSettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        SettingsPageLayout(page: .files) {
            SettingsSection {
                SettingsRow(
                    title: "Sessions and project copies",
                    details: (model.storageFolder.path as NSString).abbreviatingWithTildeInPath
                ) {
                    Button("Show in Finder") { model.showStorageInFinder() }
                        .buttonStyle(MainButtonStyle())
                }
            }
        }
    }
}

// MARK: Building blocks

/// A page of Settings, with its name from the sidebar as the title.
private struct SettingsPageLayout<Content: View>: View {
    var page: AppModel.SettingsPage
    @ViewBuilder var content: Content

    var body: some View {
        PageLayout(title: page.label) {
            EmptyView()
        } content: {
            content
        }
    }
}

struct SettingsSection<Rows: View>: View {
    /// Empty when the title of the page says enough.
    var title = ""
    @ViewBuilder var rows: Rows

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if !title.isEmpty {
                Text(title)
                    .font(.system(size: 15, weight: .semibold))
                    .padding(.bottom, 14)
            }
            HorizontalLine()
            rows
        }
    }
}

struct SettingsRow<Control: View>: View {
    var title: String
    var details = ""
    @ViewBuilder var control: Control

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 20) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(title)
                    if !details.isEmpty {
                        Text(details)
                            .font(.system(size: 12.5))
                            .foregroundStyle(Theme.soft)
                            .lineLimit(2)
                            .truncationMode(.middle)
                    }
                }
                Spacer()
                control
            }
            .padding(.vertical, 12)
            .frame(minHeight: 60)
            HorizontalLine()
        }
    }
}

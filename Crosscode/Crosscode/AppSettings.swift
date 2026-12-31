import CrosscodeCore
import Foundation

/// The user's choices from the Settings page. macOS saves them between launches.
/// Views use the names with @AppStorage, and other code reads the values here.
enum AppSettings {
    static let colorScheme = "colorScheme"
    static let grouping = "sidebarGrouping"
    static let defaultHarness = "defaultHarness"
    static let defaultModel = "defaultModel"
    static let defaultEffort = "defaultEffort"
    static let defaultMode = "defaultMode"
    static let defaultPermissionMode = "defaultPermissionMode"
    static let defaultWorkPlace = "defaultWorkPlace"
    static let branchPrefix = "branchPrefix"
    static let runsChecks = "runsChecks"
    static let opensChanges = "opensChanges"
    static let suggestsActions = "suggestsActions"
    static let chatTextSize = "chatTextSize"
    static let codeTextSize = "codeTextSize"
    static let terminalTextSize = "terminalTextSize"
    static let languageServers = "languageServers"
    private static let hiddenServerOffersName = "hiddenServerOffers"
    private static let hiddenToolOffersName = "hiddenToolOffers"
    static let sidebarWidth = "sidebarWidth"
    static let showsEachAgent = "showsEachAgent"
    static let changesWidth = "changesWidth"
    static let skillListWidth = "skillListWidth"
    static let pluginPreviewWidth = "pluginPreviewWidth"
    static let codeChatWidth = "codeChatWidth"
    static let terminalWidth = "terminalWidth"
    static let terminalHeight = "terminalHeight"
    private static let terminalPlaceName = "terminalPlace"
    private static let mainViewName = "mainView"

    static let standardWorkPlace = WorkPlace.projectFolder
    static let standardBranchPrefix = "crosscode"
    static let standardChatTextSize = 14.5
    static let standardCodeTextSize = 12.0
    static let standardTerminalTextSize = 12.0

    /// With a mouse connected, macOS shows wide scroll bars that push the text aside,
    /// so columns no longer line up. Use the thin ones, unless the user asked
    /// macOS to always show scroll bars.
    static func useThinScrollBars() {
        let name = "AppleShowScrollBars"
        UserDefaults.standard.removeObject(forKey: name)
        if UserDefaults.standard.string(forKey: name) != "Always" {
            UserDefaults.standard.set("WhenScrolling", forKey: name)
        }
    }

    /// Nil means: use the first agent that is ready.
    static var agent: AgentChoice? {
        let harnessName = UserDefaults.standard.string(forKey: defaultHarness) ?? ""
        guard let harness = HarnessKind(rawValue: harnessName) else {
            return nil
        }
        var agent = AgentChoice(harness: harness, modelID: UserDefaults.standard.string(forKey: defaultModel))
        if let effortName = UserDefaults.standard.string(forKey: defaultEffort) {
            agent.effort = EffortLevel(effortName)
        }
        return agent
    }

    static func setAgent(_ agent: AgentChoice) {
        UserDefaults.standard.set(agent.harness.rawValue, forKey: defaultHarness)
        UserDefaults.standard.set(agent.modelID, forKey: defaultModel)
        UserDefaults.standard.set(agent.effort?.id, forKey: defaultEffort)
    }

    static var mode: SessionMode {
        let modeName = UserDefaults.standard.string(forKey: defaultMode) ?? ""
        return SessionMode(rawValue: modeName) ?? .edit
    }

    static var permissionMode: PermissionMode {
        let modeName = UserDefaults.standard.string(forKey: defaultPermissionMode) ?? ""
        return PermissionMode(rawValue: modeName) ?? .standard
    }

    static var workPlace: WorkPlace {
        let placeName = UserDefaults.standard.string(forKey: defaultWorkPlace) ?? ""
        return WorkPlace(rawValue: placeName) ?? standardWorkPlace
    }

    static var mainView: AppModel.MainView {
        get {
            let name = UserDefaults.standard.string(forKey: mainViewName) ?? ""
            return AppModel.MainView(rawValue: name) ?? .chat
        }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: mainViewName) }
    }

    static var terminalPlace: TerminalPlace {
        get {
            let name = UserDefaults.standard.string(forKey: terminalPlaceName) ?? ""
            return TerminalPlace(rawValue: name) ?? .below
        }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: terminalPlaceName) }
    }

    static var branchPrefixText: String {
        return UserDefaults.standard.string(forKey: branchPrefix) ?? standardBranchPrefix
    }

    static var shouldRunChecks: Bool { return isOn(runsChecks) }
    static var shouldOpenChanges: Bool { return isOn(opensChanges) }
    static var shouldSuggestActions: Bool { return isOn(suggestsActions) }
    static var usesLanguageServers: Bool { return isOn(languageServers) }

    /// The languages for which the user does not want to be asked again about installing a server.
    static var hiddenServerOffers: [String] {
        get { return UserDefaults.standard.stringArray(forKey: hiddenServerOffersName) ?? [] }
        set { UserDefaults.standard.set(newValue, forKey: hiddenServerOffersName) }
    }

    /// The languages that the user does not want to be asked about again when a project uses them.
    static var hiddenToolOffers: [String] {
        get { return UserDefaults.standard.stringArray(forKey: hiddenToolOffersName) ?? [] }
        set { UserDefaults.standard.set(newValue, forKey: hiddenToolOffersName) }
    }

    /// These settings are on until the user turns them off.
    private static func isOn(_ name: String) -> Bool {
        return UserDefaults.standard.object(forKey: name) as? Bool ?? true
    }
}

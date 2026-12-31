import CrosscodeCore
import Foundation
import Observation

/// Knows whether git and the programming languages are on this Mac.
@MainActor
@Observable
final class DeveloperTools {
    /// By the name of the tool. Nil until Crosscode has looked for them.
    private(set) var installed: [String: InstalledTool]?
    private(set) var isLooking = false
    /// The languages of the project that a new session would be about.
    private(set) var projectLanguages: [DeveloperTool] = []
    /// True after macOS opened its own window to install tools. Nobody tells Crosscode when that is done,
    /// but the user then comes back to this app.
    @ObservationIgnored var looksWhenAppOpens = false
    private var hiddenOffers = AppSettings.hiddenToolOffers
    /// Several places can ask at the same time. Only the newest search counts.
    @ObservationIgnored private var searchCount = 0

    func look() async {
        searchCount += 1
        let number = searchCount
        isLooking = true
        let found = await DeveloperTool.findInstalled()
        if number == searchCount {
            installed = found
            isLooking = false
        }
    }

    /// Also finds what the user installed outside Crosscode since the app opened.
    func lookAgain() async {
        isLooking = true
        await ToolFinder.shared.refresh()
        await look()
    }

    /// False while Crosscode does not know it yet. The old version that comes with macOS does not count as installed.
    func isMissing(_ tool: DeveloperTool) -> Bool {
        guard let installed else {
            return false
        }
        return installed[tool.name]?.isOld ?? true
    }

    func appWasOpened() async {
        if !looksWhenAppOpens {
            return
        }
        await lookAgain()
        if !isMissing(.git) {
            looksWhenAppOpens = false
        }
    }

    /// Nil when there is no project.
    func readProject(at folder: String?) {
        projectLanguages = folder.map { DeveloperTool.languages(ofProjectAt: $0) } ?? []
    }

    /// The first tool that a new session can't do without. Nil when nothing is missing.
    var offeredTool: DeveloperTool? {
        // Crosscode itself needs git, to keep track of what agents change.
        if isMissing(.git) {
            return .git
        }
        guard let installed else {
            return nil
        }
        // An old version may be good enough for the project, so only the Settings page offers a newer one.
        return projectLanguages.first { tool in
            return installed[tool.name] == nil && !hiddenOffers.contains(tool.name)
        }
    }

    /// The Settings page still has the offer.
    func hideOffer(of tool: DeveloperTool) {
        hiddenOffers.append(tool.name)
        AppSettings.hiddenToolOffers = hiddenOffers
    }

    #if DEBUG
    /// Shows these in screenshots, without looking for them.
    func showSamples(_ tools: [String: InstalledTool], projectLanguages: [DeveloperTool] = []) {
        searchCount += 1
        installed = tools
        self.projectLanguages = projectLanguages
    }
    #endif
}

import CrosscodeCore
import SwiftUI

/// The first thing that runs.
@main
enum Program {
    static func main() {
        // The app starts itself a second time for each open plugin. That copy has no window.
        if CommandLine.arguments.contains(PluginHelper.argument) {
            PluginHelper.run()
            return
        }
        CrosscodeApp.main()
    }
}

struct CrosscodeApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @AppStorage(Appearance.settingName) private var appearance = Appearance.system
    @State private var model = AppModel()
    @State private var overlays = Overlays()

    init() {
        AppSettings.useThinScrollBars()
    }

    var body: some Scene {
        Window("Crosscode", id: "main") {
            MainView()
                .environment(model)
                .environment(overlays)
                .preferredColorScheme(appearance.colorScheme)
                .onAppear {
                    appDelegate.model = model
                    #if DEBUG
                    if let screenshot = Screenshot.requested() {
                        screenshot.take(of: model, overlays: overlays)
                        return
                    }
                    #endif
                    model.start()
                }
                .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
                    Task { await model.developerTools.appWasOpened() }
                }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1440, height: 900)
        .commands {
            CommandGroup(replacing: .appSettings) {
                Button("Settings...") { model.openSettings() }
                    .keyboardShortcut(",")
            }
            CommandGroup(replacing: .newItem) {
                Button("New Session") { model.openNewSession() }
                    .keyboardShortcut("n")
                Button("New Project...") { model.sheet = .newProject }
                    .keyboardShortcut("n", modifiers: [.command, .shift])
            }
            // macOS may not refresh these items before it runs their shortcuts. So they always
            // stay the same, and what they do depends on what is on screen at that moment.
            CommandGroup(replacing: .saveItem) {
                Button("Save") { model.saveOpenFile() }
                    .keyboardShortcut("s")
                Button("Close", action: closeFileOrWindow)
                    .keyboardShortcut("w")
                Button("Close Window", action: closeWindow)
                    .keyboardShortcut("w", modifiers: [.command, .shift])
            }
            CommandGroup(after: .textEditing) {
                Button("Search Code") { model.searchCode() }
                    .keyboardShortcut("f", modifiers: [.command, .shift])
                Divider()
                // Always enabled, because macOS can be late to notice that a menu item is enabled again.
                Button("Go to Definition", action: goToDefinition)
                    .keyboardShortcut("j", modifiers: [.command, .control])
                Button("Go Back", action: goBack)
                    .keyboardShortcut(.leftArrow, modifiers: [.command, .control])
            }
            CommandGroup(after: .sidebar) {
                ZoomCommands()
                Button("Chat View") { model.showView(.chat) }
                    .keyboardShortcut("1")
                Button("Editor View") { model.showView(.code) }
                    .keyboardShortcut("2")
                Button("Next File", action: showNextFile)
                    .keyboardShortcut("]", modifiers: [.command, .shift])
                Button("Previous File", action: showPreviousFile)
                    .keyboardShortcut("[", modifiers: [.command, .shift])
                Divider()
                Button("Show or Hide Changes") { model.showOrHideChanges() }
                    .keyboardShortcut("d")
                TerminalCommands(model: model)
                Picker("Appearance", selection: $appearance) {
                    ForEach(Appearance.allCases, id: \.self) { option in
                        Text(option.label).tag(option)
                    }
                }
                ColorSchemeCommands()
            }
        }
    }

    private func goToDefinition() {
        if model.isShowingFile {
            model.code.goToDefinition(at: model.code.cursor)
        }
    }

    private func goBack() {
        if model.isShowingFile {
            model.code.goBack()
        }
    }

    /// Without an open file, this closes the window, as in other Mac apps.
    private func closeFileOrWindow() {
        if model.isShowingFile, let path = model.code.openPath {
            model.code.close(path)
        } else {
            closeWindow()
        }
    }

    private func closeWindow() {
        NSApp.keyWindow?.performClose(nil)
    }

    private func showNextFile() {
        if model.isShowingFile {
            model.code.showNextTab()
        }
    }

    private func showPreviousFile() {
        if model.isShowingFile {
            model.code.showPreviousTab()
        }
    }
}

enum Appearance: String, CaseIterable {
    static let settingName = "appearance"

    case system
    case light
    case dark

    var label: String {
        switch self {
        case .system: return "Match System"
        case .light: return "Light"
        case .dark: return "Dark"
        }
    }

    /// Nil means: do what the rest of the Mac does.
    var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .light: return .light
        case .dark: return .dark
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    var model: AppModel?

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return true
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        // The user may have edited files in another app.
        model?.reloadFiles()
        model?.reloadCode()
        model?.skillBrowser.reloadDocument()
        model?.reloadPluginPreview()
        Task { await model?.reloadBranches() }
    }

    func applicationDidResignActive(_ notification: Notification) {
        // The user may go on with the same file in another app.
        model?.code.save()
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if !canCloseSkills() {
            return .terminateCancel
        }
        guard let code = model?.code, !code.save() else {
            return .terminateNow
        }
        let alert = NSAlert()
        alert.messageText = "Your edits are not saved"
        alert.informativeText = code.saveProblem ?? ""
        alert.addButton(withTitle: "Save My Version")
        alert.addButton(withTitle: "Cancel")
        alert.addButton(withTitle: "Quit Without Saving")
        switch alert.runModal() {
        case .alertFirstButtonReturn:
            return code.save(replacesOtherVersion: true) ? .terminateNow : .terminateCancel
        case .alertSecondButtonReturn:
            return .terminateCancel
        default:
            return .terminateNow
        }
    }

    /// Asks what to do with edits of skills. Returns false when the user wants to stay in the app.
    @MainActor
    private func canCloseSkills() -> Bool {
        guard let model, model.skillBrowser.hasUnsavedEdits else {
            return true
        }
        let alert = NSAlert()
        alert.messageText = "You have unsaved edits in your skills"
        alert.addButton(withTitle: "Save")
        alert.addButton(withTitle: "Cancel")
        alert.addButton(withTitle: "Quit Without Saving")
        switch alert.runModal() {
        case .alertFirstButtonReturn:
            do {
                try model.skillBrowser.saveAll()
                return true
            } catch {
                model.errorMessage = error.localizedDescription
                return false
            }
        case .alertSecondButtonReturn:
            return false
        default:
            return true
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        // Without this, agents would keep working after Crosscode closes.
        model?.stopEverything()
    }
}

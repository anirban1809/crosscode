#if DEBUG
import CrosscodeCore
import Foundation

/// Made-up plugins for screenshots. Their files are in the temporary folder, and their scripts really run.
@MainActor
enum PluginSamples {
    static func show(_ scene: SampleData.Scene, in model: AppModel) {
        let storage = Storage(
            folder: FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-samples/\(UUID().uuidString)"))
        do {
            let releaseNotes = try makePackage(releaseNotesManifest, script: releaseNotesScript, readme: releaseNotesReadme, storage: storage)
            let branches = try makePackage(branchesManifest, script: branchesScript, storage: storage)
            let bugReport = try makePackage(bugReportManifest, instructions: bugReportInstructions, storage: storage)
            let scenesWithInstalledPlugins: [SampleData.Scene] = [
                .plugins, .plugin, .chatPlugin, .pluginPanel, .pluginMentions, .pluginInChat, .pluginFormInChat,
                .pluginInfo, .pluginVersions
            ]
            if scenesWithInstalledPlugins.contains(scene) {
                for package in [releaseNotes, branches, bugReport] {
                    try storage.install(package)
                }
            }
            model.plugins.installed = storage.installedPlugins()

            var draftPackage = releaseNotes
            if scene == .pluginProblem {
                let brokenScript = releaseNotesScript.replacingOccurrences(of: #""version", state.versions)"#, with: #""version")"#)
                draftPackage = try makePackage(releaseNotesManifest, script: brokenScript, storage: storage)
            } else if scene == .pluginPermission || scene == .plugins {
                draftPackage = try makePackage(checksManifest, script: checksScript, storage: storage)
            }
            let draft = try makeDraft(of: draftPackage, storage: storage, model: model)
            open(scene, draft: draft, model: model)
        } catch {
            fatalError("Could not make the sample plugins: \(error.localizedDescription)")
        }
    }

    private static func open(_ scene: SampleData.Scene, draft: PluginDraft, model: AppModel) {
        switch scene {
        case .plugins:
            model.openPlugins()
        case .newPlugin:
            model.page = .newPlugin
        case .plugin:
            model.page = .newSession
            model.openPlugin("branches")
        case .chatPlugin:
            model.page = .newSession
            model.openPlugin("bug-report")
        case .pluginPanel:
            if let session = model.library.sessions.last {
                model.page = .session(session.id)
            }
            model.openPlugin("release-notes")
        case .pluginMentions:
            // The list opens when the message changes, so Screenshot.swift types the "@".
            _ = openChat(in: model)
        case .pluginInChat:
            use("@release-notes only what changed for users", in: model)
        case .pluginFormInChat:
            use("@bug-report", in: model)
        case .pluginInfo:
            model.openPluginInfo("release-notes")
            model.plugins.versions = versions
        case .pluginVersions:
            model.openPluginInfo("release-notes")
            model.plugins.versions = versions
            model.plugins.infoPart = .versions
        default:
            model.openPluginDraft(draft.id)
        }
    }

    private static func openChat(in model: AppModel) -> ChatSession? {
        guard let session = model.library.sessions.first(where: { $0.title == "Upgrade to Go 1.26" }) else {
            return nil
        }
        model.page = .session(session.id)
        return session
    }

    private static func use(_ message: String, in model: AppModel) {
        if let session = openChat(in: model), let mention = model.pluginMention(in: message) {
            model.openInChat(mention, sessionID: session.id)
        }
    }

    private static func makePackage(
        _ manifest: String, script: String = "", instructions: String = "", readme: String = "", storage: Storage
    ) throws -> PluginPackage {
        let folder = storage.folder.appendingPathComponent("source-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let files = ["plugin.json": manifest, "main.js": script, "instructions.md": instructions, "README.md": readme]
        for (name, text) in files where !text.isEmpty {
            try text.write(to: folder.appendingPathComponent(name), atomically: true, encoding: .utf8)
        }
        return try PluginPackage.read(folder)
    }

    private static func makeDraft(of package: PluginPackage, storage: Storage, model: AppModel) throws -> PluginDraft {
        var session = ChatSession(
            title: package.manifest.name, projectID: UUID(), environmentID: nil,
            agent: AgentChoice(harness: .claudeCode, modelID: "opus"), mode: .edit)
        let draft = try storage.makePluginDraft(
            sessionID: session.id, previewProjectID: model.newSession.projectID, copyOf: package)
        session.projectID = draft.project.id
        session.items = [
            ChatItem(.user("Make a plugin that writes release notes from my commits. I want to choose if they are for users or for developers.")),
            ChatItem(.tools([
                ToolUse(id: "1", kind: .read, title: "Read PLUGIN_GUIDE.md", status: .done),
                ToolUse(id: "2", kind: .edit, title: "Wrote plugin.json, 9 lines", status: .done),
                ToolUse(id: "3", kind: .edit, title: "Wrote main.js, 84 lines", status: .done)
            ])),
            ChatItem(.agent("The plugin is ready to try. Choose a version and who the notes are for, then press **Write notes**."))
        ]
        model.library.sessions.insert(session, at: 0)
        model.library.pluginDrafts = [draft]
        return draft
    }

    private static let releaseNotesManifest = """
        {"version": 1, "id": "release-notes", "name": "Release notes", "icon": "doc.text", "kind": "ui",
         "pluginVersion": "1.2.0", "homepage": "https://example.com/release-notes", "license": "MIT",
         "author": {"name": "Mira Lang", "email": "mira@example.com", "website": "https://example.com"},
         "opensIn": "panel", "description": "Writes release notes from the commits since the last version",
         "permissions": {"agent": true, "commands": {
           "versions": ["git", "tag", "--sort=-creatordate"], "changes": ["git", "log", "--oneline", "{version}..HEAD"]}}}
        """

    private static let releaseNotesReadme = """
        Turns the commits since your last version into notes that people can read.

        ## How to use it

        1. Choose the version to start from. The newest one is already chosen.
        2. Choose who the notes are for. **Users** get plain sentences, and **Developers** also see what changed in the code.
        3. Press **Write notes**, and then **Put in message box** to go on with them in the chat.

        ## Good to know

        - It needs versions that are marked with a git tag, such as `v2.4.0`.
        - Each time you write notes, your agent reads the commits. That counts toward your usage.
        """

    private static var versions: [PluginVersion] {
        let day: TimeInterval = 24 * 60 * 60
        return [
            PluginVersion(
                id: "3", number: "1.2.0", note: "Notes can go straight into the message box", date: Date(timeIntervalSinceNow: -2 * day)),
            PluginVersion(
                id: "2", number: "1.1.0", note: "Choose between users and developers", date: Date(timeIntervalSinceNow: -9 * day)),
            PluginVersion(id: "1", number: "1.0.0", note: "First version", date: Date(timeIntervalSinceNow: -23 * day))
        ]
    }

    private static let releaseNotesScript = """
        plugin({
          state: {
            readers: "Users", version: "v2.4.0", versions: ["v2.4.0", "v2.3.1", "v2.3.0", "v2.2.0"],
            notes: "### New\\n\\n- Parcels now show their delivery date in local time.\\n\\n### Fixed\\n\\n- A failed call to a carrier is tried again up to three times."
          },
          view: (state) => column([
            row([
              choice("Changes since", "version", state.versions),
              choice("Written for", "readers", ["Users", "Developers"])
            ]),
            button("Write notes", "write", { isMain: true }),
            card([markdown(state.notes)]),
            button("Put in message box", "share")
          ]),
          actions: {
            async write(state) {
              const changes = await crosscode.run("changes", { version: state.version });
              const answer = await crosscode.ask("Write notes for " + state.readers + ":\\n" + changes, { notes: "string" });
              state.notes = answer.notes;
            },
            async share(state) { await crosscode.chat.draft(state.notes); }
          }
        });
        """

    private static let checksManifest = """
        {"version": 1, "id": "pull-requests", "name": "Pull requests", "icon": "arrow.triangle.pull", "kind": "ui",
         "description": "Shows your open pull requests and their checks",
         "permissions": {"commands": {"list": ["gh", "pr", "list", "--json", "number,title,author"]}}}
        """

    private static let checksScript = """
        plugin({
          state: { requests: [], isLoading: true },
          view: (state) => state.isLoading ? loading("Asking GitHub") : list("", state.requests),
          actions: { async open(state) {
            state.requests = JSON.parse(await crosscode.run("list"));
            state.isLoading = false;
          } }
        });
        """

    private static let branchesManifest = """
        {"version": 1, "id": "branches", "name": "Branches", "icon": "arrow.triangle.branch", "kind": "ui",
         "description": "Shows which branches can be deleted"}
        """

    private static let branchesScript = """
        plugin({
          state: { chosen: "retry", showsMerged: true, days: 30, search: "" },
          view: (state) => split(
            column([
              field("", "search", { example: "Search branches" }),
              list("chosen", [
                { id: "retry", title: "retry-failed-calls", details: "Merged 3 days ago", color: "green", note: "+84" },
                { id: "dates", title: "delivery-dates", details: "Merged 9 days ago", color: "green", note: "+31" },
                { id: "labels", title: "a6-labels", details: "Not merged", color: "orange", note: "+212" }
              ]),
              line(),
              toggle("Show merged branches", "showsMerged"),
              number("Older than days", "days", { smallest: 1, largest: 90 })
            ]),
            column([
              text("retry-failed-calls", "title"),
              text("All of its commits are in main.", "good"),
              table("", ["Commit", "Author", "Age"], [
                { id: "1", cells: ["Retry failed carrier calls", "Mira", "3 days"] },
                { id: "2", cells: ["Add a limit to the retries", "Mira", "4 days"] }
              ]),
              diff("diff --git a/carrier/client.go b/carrier/client.go\\n--- a/carrier/client.go\\n+++ b/carrier/client.go\\n@@ -12,3 +12,4 @@\\n func (c *Client) Track() {\\n-\\treturn c.call()\\n+\\treturn c.retry(c.call)\\n+\\t// Up to three times\\n }\\n"),
              checkbox("Also delete it on GitHub", true, "check"),
              progress(0.6),
              row([button("Delete branch", "check", { isMain: true }), button("Keep", "check"), link("Open on GitHub", "check")]),
              note("Deleting a merged branch loses no work.")
            ])
          ),
          actions: { check() {} }
        });
        """

    private static let bugReportManifest = """
        {"version": 1, "id": "bug-report", "name": "Bug report", "icon": "ladybug", "kind": "chat",
         "description": "Finds the likely cause of a problem and writes the report",
         "form": [
           {"label": "What went wrong?", "kind": "longText", "example": "Tracking a parcel sometimes returns an empty page"},
           {"label": "Where?", "kind": "text", "example": "GET /parcels/{id}"},
           {"label": "How often?", "kind": "choice", "options": ["Sometimes", "Always", "Once"]}
         ]}
        """

    private static let bugReportInstructions = "Look for the cause in the code first. Then write a short bug report.\n"
}
#endif

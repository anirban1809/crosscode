namespace Crosscode;

/// <summary>Made-up plugins for screenshots. Their files are in the temporary folder, and their scripts really run.</summary>
public static class PluginSamples
{
    public static void Show(SampleDataScene scene, AppModel model)
    {
        var storage = new Storage(Path.Combine(Path.GetTempPath(), "crosscode-samples", Guid.NewGuid().ToString()));
        PluginPackage releaseNotes = MakePackage(
            ReleaseNotesManifest, storage, script: ReleaseNotesScript, readme: ReleaseNotesReadme);
        PluginPackage branches = MakePackage(BranchesManifest, storage, script: BranchesScript);
        PluginPackage bugReport = MakePackage(BugReportManifest, storage, instructions: BugReportInstructions);
        bool showsInstalled = scene is SampleDataScene.Plugins or SampleDataScene.Plugin
            or SampleDataScene.ChatPlugin or SampleDataScene.PluginPanel or SampleDataScene.PluginMentions
            or SampleDataScene.PluginInChat or SampleDataScene.PluginFormInChat
            or SampleDataScene.PluginInfo or SampleDataScene.PluginVersions;
        if (showsInstalled)
        {
            storage.Install(releaseNotes);
            storage.Install(branches);
            storage.Install(bugReport);
        }
        model.Plugins.Installed = storage.InstalledPlugins();

        PluginPackage draftPackage = releaseNotes;
        if (scene == SampleDataScene.PluginProblem)
        {
            string brokenScript = ReleaseNotesScript.Replace("\"version\", state.versions)", "\"version\")");
            draftPackage = MakePackage(ReleaseNotesManifest, storage, script: brokenScript);
        }
        else if (scene is SampleDataScene.PluginPermission or SampleDataScene.Plugins)
        {
            draftPackage = MakePackage(ChecksManifest, storage, script: ChecksScript);
        }
        PluginDraft draft = MakeDraft(draftPackage, storage, model);
        Open(scene, draft, model);
    }

    private static void Open(SampleDataScene scene, PluginDraft draft, AppModel model)
    {
        switch (scene)
        {
            case SampleDataScene.Plugins:
                model.OpenPlugins();
                break;
            case SampleDataScene.NewPlugin:
                model.Page = new AppPage.NewPlugin();
                break;
            case SampleDataScene.Plugin:
                model.Page = new AppPage.NewSession();
                model.OpenPlugin("branches");
                break;
            case SampleDataScene.ChatPlugin:
                model.Page = new AppPage.NewSession();
                model.OpenPlugin("bug-report");
                break;
            case SampleDataScene.PluginPanel:
                if (model.Library.Sessions.LastOrDefault() is { } session)
                {
                    model.Page = new AppPage.Session(session.Id);
                }
                model.OpenPlugin("release-notes");
                break;
            case SampleDataScene.PluginMentions:
                // The list opens when the message changes, so Screenshot.cs types the "@".
                OpenChat(model);
                break;
            case SampleDataScene.PluginInChat:
                Use("@release-notes only what changed for users", model);
                break;
            case SampleDataScene.PluginFormInChat:
                Use("@bug-report", model);
                break;
            case SampleDataScene.PluginInfo:
                model.OpenPluginInfo("release-notes");
                model.Plugins.Versions = MakeVersions();
                break;
            case SampleDataScene.PluginVersions:
                model.OpenPluginInfo("release-notes");
                model.Plugins.Versions = MakeVersions();
                model.Plugins.InfoPart = PluginBrowserInfoPart.Versions;
                break;
            default:
                model.OpenPluginDraft(draft.Id);
                break;
        }
    }

    private static ChatSession? OpenChat(AppModel model)
    {
        ChatSession? session = model.Library.Sessions.FirstOrDefault(other => other.Title == "Upgrade to Go 1.26");
        if (session is not null)
        {
            model.Page = new AppPage.Session(session.Id);
        }
        return session;
    }

    private static void Use(string message, AppModel model)
    {
        if (OpenChat(model) is { } session && model.PluginMentionIn(message) is { } mention)
        {
            model.OpenInChat(mention, session.Id);
        }
    }

    private static PluginPackage MakePackage(
        string manifest, Storage storage, string script = "", string instructions = "", string readme = "")
    {
        string folder = Path.Combine(storage.Folder, $"source-{Guid.NewGuid()}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifest);
        if (script.Length > 0)
        {
            File.WriteAllText(Path.Combine(folder, "main.js"), script);
        }
        if (instructions.Length > 0)
        {
            File.WriteAllText(Path.Combine(folder, "instructions.md"), instructions);
        }
        if (readme.Length > 0)
        {
            File.WriteAllText(Path.Combine(folder, "README.md"), readme);
        }
        return PluginPackage.Read(folder);
    }

    private static ValueList<PluginVersion> MakeVersions()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        return
        [
            new PluginVersion("3", "1.2.0", "Notes can go straight into the message box", now.AddDays(-2)),
            new PluginVersion("2", "1.1.0", "Choose between users and developers", now.AddDays(-9)),
            new PluginVersion("1", "1.0.0", "First version", now.AddDays(-23))
        ];
    }

    private static PluginDraft MakeDraft(PluginPackage package, Storage storage, AppModel model)
    {
        Guid sessionId = Guid.NewGuid();
        PluginDraft draft = storage.MakePluginDraft(sessionId, model.NewSession.ProjectId, copyOf: package);
        var agent = new AgentChoice(HarnessKind.ClaudeCode, "opus");
        var session = new ChatSession(package.Manifest.Name, draft.Project.Id, EnvironmentId: null, agent, SessionMode.Edit)
        {
            Id = sessionId,
            Items =
            [
                new ChatItem(new ChatItemContent.User(
                    "Make a plugin that writes release notes from my commits. "
                    + "I want to choose if they are for users or for developers.")),
                new ChatItem(new ChatItemContent.Tools(
                [
                    new ToolUse("1", ToolUseKind.Read, "Read PLUGIN_GUIDE.md", Status: ToolUseStatus.Done),
                    new ToolUse("2", ToolUseKind.Edit, "Wrote plugin.json, 9 lines", Status: ToolUseStatus.Done),
                    new ToolUse("3", ToolUseKind.Edit, "Wrote main.js, 84 lines", Status: ToolUseStatus.Done)
                ])),
                new ChatItem(new ChatItemContent.Agent(
                    "The plugin is ready to try. Choose a version and who the notes are for, then press **Write notes**."))
            ]
        };
        model.Library = model.Library with
        {
            Sessions = model.Library.Sessions.Inserting(0, session),
            PluginDrafts = [draft]
        };
        return draft;
    }

    private const string ReleaseNotesReadme = """
        Turns the commits since your last version into notes that people can read.

        ## How to use it

        1. Choose the version to start from. The newest one is already chosen.
        2. Choose who the notes are for. **Users** get plain sentences, and **Developers** also see what changed in the code.
        3. Press **Write notes**, and then **Put in message box** to go on with them in the chat.

        ## Good to know

        - It needs versions that are marked with a git tag, such as `v2.4.0`.
        - Each time you write notes, your agent reads the commits. That counts toward your usage.
        """;

    private const string ReleaseNotesManifest = """
        {"version": 1, "id": "release-notes", "name": "Release notes", "icon": "doc.text", "kind": "ui",
         "pluginVersion": "1.2.0", "homepage": "https://example.com/release-notes", "license": "MIT",
         "author": {"name": "Mira Lang", "email": "mira@example.com", "website": "https://example.com"},
         "opensIn": "panel", "description": "Writes release notes from the commits since the last version",
         "permissions": {"agent": true, "commands": {
           "versions": ["git", "tag", "--sort=-creatordate"], "changes": ["git", "log", "--oneline", "{version}..HEAD"]}}}
        """;

    private const string ReleaseNotesScript = """
        plugin({
          state: {
            readers: "Users", version: "v2.4.0", versions: ["v2.4.0", "v2.3.1", "v2.3.0", "v2.2.0"],
            notes: "### New\n\n- Parcels now show their delivery date in local time.\n\n### Fixed\n\n- A failed call to a carrier is tried again up to three times."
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
              const answer = await crosscode.ask("Write notes for " + state.readers + ":\n" + changes, { notes: "string" });
              state.notes = answer.notes;
            },
            async share(state) { await crosscode.chat.draft(state.notes); }
          }
        });
        """;

    private const string ChecksManifest = """
        {"version": 1, "id": "pull-requests", "name": "Pull requests", "icon": "arrow.triangle.pull", "kind": "ui",
         "description": "Shows your open pull requests and their checks",
         "permissions": {"commands": {"list": ["gh", "pr", "list", "--json", "number,title,author"]}}}
        """;

    private const string ChecksScript = """
        plugin({
          state: { requests: [], isLoading: true },
          view: (state) => state.isLoading ? loading("Asking GitHub") : list("", state.requests),
          actions: { async open(state) {
            state.requests = JSON.parse(await crosscode.run("list"));
            state.isLoading = false;
          } }
        });
        """;

    private const string BranchesManifest = """
        {"version": 1, "id": "branches", "name": "Branches", "icon": "arrow.triangle.branch", "kind": "ui",
         "description": "Shows which branches can be deleted"}
        """;

    private const string BranchesScript = """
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
              diff("diff --git a/carrier/client.go b/carrier/client.go\n--- a/carrier/client.go\n+++ b/carrier/client.go\n@@ -12,3 +12,4 @@\n func (c *Client) Track() {\n-\treturn c.call()\n+\treturn c.retry(c.call)\n+\t// Up to three times\n }\n"),
              checkbox("Also delete it on GitHub", true, "check"),
              progress(0.6),
              row([button("Delete branch", "check", { isMain: true }), button("Keep", "check"), link("Open on GitHub", "check")]),
              note("Deleting a merged branch loses no work.")
            ])
          ),
          actions: { check() {} }
        });
        """;

    private const string BugReportManifest = """
        {"version": 1, "id": "bug-report", "name": "Bug report", "icon": "ladybug", "kind": "chat",
         "description": "Finds the likely cause of a problem and writes the report",
         "form": [
           {"label": "What went wrong?", "kind": "longText", "example": "Tracking a parcel sometimes returns an empty page"},
           {"label": "Where?", "kind": "text", "example": "GET /parcels/{id}"},
           {"label": "How often?", "kind": "choice", "options": ["Sometimes", "Always", "Once"]}
         ]}
        """;

    private const string BugReportInstructions =
        "Look for the cause in the code first. Then write a short bug report.\n";
}

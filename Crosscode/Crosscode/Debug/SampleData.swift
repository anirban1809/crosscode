#if DEBUG
import CrosscodeCore
import Foundation

/// Made-up projects and sessions, only used for screenshots.
@MainActor
enum SampleData {
    enum Scene: String {
        case chat
        case steps
        case models
        case openRouter
        case workPlace
        case branches
        case context
        case effort
        case permissions
        case addMenu
        case permissionRequest
        case pictures
        case projects
        case settings
        case settingsSessions
        case settingsEditor
        case settingsAgents
        case settingsLanguages
        case settingsFiles
        case missingLanguage
        case installLanguage
        case environment
        case project
        case importing
        case code
        case thread
        case reply
        case handoff
        case signInNeeded
        case signIn
        case rewind
        case commands
        case skills
        case skillEditor
        case newSkill
        case plugins
        case newPlugin
        case pluginBuilder
        case pluginPermission
        case pluginProblem
        case pluginInstall
        case plugin
        case pluginPanel
        case chatPlugin
        case pluginMentions
        case pluginInChat
        case pluginFormInChat
        case pluginInfo
        case pluginVersions
        case checklist
        case shortTurns
    }

    static func fill(_ model: AppModel, scene: Scene) {
        model.usesSampleData = true
        model.harnesses = harnesses

        let parcelAPI = Project(name: "parcel-api", folder: NSHomeDirectory() + "/code/parcel-api", environments: [
            WorkEnvironment(name: "Default", checkCommand: "go test ./..."),
            WorkEnvironment(
                name: "With test database", checkCommand: "go test -tags db ./...",
                variables: [.init(name: "DATABASE_URL", value: "postgres://localhost/parcels"), .init(name: "LOG_LEVEL", value: "debug")])
        ])
        let storefront = Project(name: "storefront", folder: NSHomeDirectory() + "/code/storefront", environments: [
            WorkEnvironment(name: "Default", checkCommand: "npm test"),
            WorkEnvironment(
                name: "Browser tests", checkCommand: "npm run test:browser",
                variables: [.init(name: "BASE_URL", value: "http://localhost:3000")])
        ])
        let labelPrinter = Project(name: "label-printer", folder: NSHomeDirectory() + "/code/label-printer", environments: [
            WorkEnvironment(name: "Default", checkCommand: "cargo test")
        ])
        let release = SessionGroup(name: "Spring release")
        let cleanup = SessionGroup(name: "Cleanup")

        let retries = retriesSession(project: parcelAPI, group: release)
        let webhook = webhookSession(project: parcelAPI, group: release)
        let speed = session("Speed up the order list", storefront, group: release, .claudeCode, minutesAgo: 1)
        var dates = session("Show delivery dates in local time", storefront, group: release, .codex, minutesAgo: 190)
        var upgrade = session("Upgrade to Go 1.26", parcelAPI, group: cleanup, .codex, minutesAgo: 1_500)
        var unused = session("Remove unused CSS", storefront, group: cleanup, .claudeCode, minutesAgo: 1_900)
        unused.hasChanges = true
        var addresses = session("Why do some addresses fail?", parcelAPI, group: nil, .claudeCode, minutesAgo: 3_100)
        var paper = session("Support A6 label paper", labelPrinter, group: nil, .codex, minutesAgo: 4_600)
        dates.items = [ChatItem(.notice("Changes committed to crosscode/show-delivery-dates-7c1e02."))]
        upgrade.items = [ChatItem(.agent("The project builds with Go 1.26."))]
        addresses.items = [ChatItem(.agent("The addresses have no house number."))]
        paper.items = [ChatItem(.problem("Codex stopped."))]

        model.library = Library(
            projects: [parcelAPI, storefront, labelPrinter],
            groups: [release, cleanup],
            sessions: [retries, webhook, speed, dates, upgrade, unused, addresses, paper])
        model.activity[speed.id] = "Reading OrderList.tsx"
        model.newSession.projectID = parcelAPI.id
        model.branches[parcelAPI.id] = [
            Branch(name: "main", isCurrent: true),
            Branch(name: "crosscode/retry-failed-carrier-calls-4f2a91", isOpenElsewhere: true),
            Branch(name: "address-checks"),
            Branch(name: "release/2026-spring")
        ]
        model.newSession.environmentID = parcelAPI.environments[0].id
        model.newSession.agent = AgentChoice(harness: .claudeCode, modelID: "opus")

        model.view = .chat
        switch scene {
        case .chat:
            model.page = .session(retries.id)
            model.files = DiffParser.parse(retriesDiff)
            model.isShowingChanges = true
        case .context, .rewind, .addMenu:
            model.page = .session(retries.id)
        case .signInNeeded, .signIn:
            showSignIn(in: addresses, isOpen: scene == .signIn, model: model)
        case .steps:
            model.page = .session(webhook.id)
            model.files = DiffParser.parse(webhookDiff)
            model.isShowingChanges = true
        case .permissionRequest:
            model.page = .session(retries.id)
            model.activity[retries.id] = "Thinking"
            model.permissionRequests[retries.id] = [
                PermissionRequest(
                    id: "1", kind: .command, title: "Run this command?", note: "Run the tests of the carrier package",
                    details: "go test ./carrier/... -run TestRetry -count 1\nls .."),
                PermissionRequest(id: "2", kind: .other, title: "Read go.mod?")
            ]
        case .models, .openRouter, .workPlace, .branches, .effort, .permissions:
            model.page = .newSession
            model.newSession.message = "Add a health check endpoint that also tests the database connection"
            if scene == .openRouter {
                // The other agents would fill the visible part of the list.
                model.harnesses = [openRouter]
                model.newSession.agent = AgentChoice(harness: .openRouter, modelID: "moonshotai/kimi-k3.2-flash")
            }
        case .checklist:
            showChecklist(in: retries, model: model)
        case .shortTurns:
            showShortTurns(in: retries, model: model)
        case .pictures:
            showPictures(in: retries, model: model)
        case .projects:
            model.openProjectIDs = [parcelAPI.id]
            model.page = .projects
        case .settings:
            model.page = .settings(.appearance)
        case .settingsSessions:
            model.page = .settings(.sessions)
        case .settingsEditor:
            model.page = .settings(.editor)
        case .settingsAgents:
            model.page = .settings(.agents)
        case .settingsLanguages:
            model.developerTools.showSamples(installedTools)
            model.page = .settings(.languages)
        case .missingLanguage, .installLanguage:
            let languages = DeveloperTool.all.filter { $0.name == "Go" }
            model.developerTools.showSamples(["Git": installedTools["Git"]].compactMapValues { $0 }, projectLanguages: languages)
            model.page = .newSession
            if scene == .installLanguage, let go = languages.first {
                model.offerInstallation(of: go)
            }
        case .settingsFiles:
            model.page = .settings(.files)
        case .environment:
            model.page = .projects
            model.openEnvironment(parcelAPI.environments[1], in: parcelAPI.id)
        case .project:
            model.page = .projects
            model.sheet = .newProject
        case .importing:
            model.foundSampleProjects = foundProjects
            model.page = .importProjects
        case .code:
            model.library.sessions.insert(codeQuestion(project: parcelAPI), at: 0)
            model.page = .newSession
            showCode(model)
        case .thread:
            let question = codeQuestion(project: parcelAPI)
            model.library.sessions.insert(question, at: 0)
            model.page = .session(question.id)
            showCode(model, selectsLines: false)
        case .reply:
            let question = longReply(project: parcelAPI)
            model.library.sessions.insert(question, at: 0)
            model.page = .session(question.id)
            selectPart(of: question, in: model)
            model.suggestions[question.id] = [
                "Show me how the retries work", "Add webhooks to the carrier client", "Run the server and test it"
            ]
        case .handoff:
            let question = longReply(project: parcelAPI)
            var subSession = session("Explain the import queue", parcelAPI, group: nil, .claudeCode, minutesAgo: 1)
            subSession.parentID = question.id
            subSession.items = [ChatItem(.agent("Imports have their own queue."))]
            model.library.sessions.insert(contentsOf: [question, subSession], at: 0)
            selectPart(of: question, in: model)
            model.handOffSelectedText(in: question.id)
        case .commands:
            // The list opens when the message changes, so Screenshot.swift types the "/".
            model.sampleSkills = skills
            model.page = .session(retries.id)
        case .skills, .skillEditor, .newSkill:
            model.sampleSkills = skills
            model.page = .session(retries.id)
            model.openSkills()
            if scene == .skillEditor {
                model.skillBrowser.startEditing()
                var text = model.skillBrowser.document?.text ?? SkillText()
                text.instructions += "\nAsk before you change the retries of another carrier.\n"
                model.skillBrowser.edit(text)
            } else if scene == .newSkill {
                model.skillBrowser.startNewSkill()
                var text = SkillText()
                text.name = "Review Checklist"
                model.skillBrowser.assistant?.request = "Review a change before I merge it, and look for missing tests"
                model.skillBrowser.edit(text)
                // Shows what is missing.
                model.skillBrowser.save()
            }
        case .plugins, .newPlugin, .pluginBuilder, .pluginPermission, .pluginProblem, .pluginInstall, .plugin,
             .pluginPanel, .chatPlugin, .pluginMentions, .pluginInChat, .pluginFormInChat, .pluginInfo, .pluginVersions:
            PluginSamples.show(scene, in: model)
        }
        for session in model.library.sessions {
            model.fileNames[session.id] = FileNames(folder: parcelAPI.folder, files: files)
        }
    }

    private static let installedTools: [String: InstalledTool] = [
        "Git": InstalledTool(version: "2.50.1", path: "/usr/bin/git"),
        "C and C++": InstalledTool(version: "17.0.0", path: "/usr/bin/cc"),
        "Go": InstalledTool(version: "1.27.5", path: DeveloperTool.ownFolder + "/go/bin/go"),
        "Node.js": InstalledTool(version: "26.15.1", path: "/opt/homebrew/bin/node"),
        "Python": InstalledTool(version: "3.9.6", path: "/usr/bin/python3", isOld: true),
        "Swift": InstalledTool(version: "6.2.3", path: "/usr/bin/swift")
    ]

    private static let skills: [Skill] = [
        skill("carrier-api", "How to add a new carrier to the parcel API, with its retries and its tests.", .project, .claudeCode),
        skill("grill-me", "Asks one question at a time about a plan, until every decision is clear. Use it before building something large.", .account, .claudeCode),
        skill("release-notes", "Writes the release notes from the commits since the last release.", .personal, .claudeCode),
        skill("frontend-design", "Designs web pages and app screens that fit the product.", .personal, .codex),
        skill("pdf:pdf", "Reads, makes and checks PDF files.", .plugin, .codex)
    ]

    /// Skills are files, so this makes one in the temporary folder.
    private static func skill(
        _ name: String, _ details: String, _ origin: Skill.Origin, _ harness: HarnessKind
    ) -> Skill {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-samples/\(name)")
        let file = folder.appendingPathComponent("SKILL.md")
        let text = """
            ---
            name: \(name)
            description: \(details)
            ---

            # Adding a carrier

            Every carrier has its own folder in `carrier/`. Start from the one that looks most like the new one.

            ## Steps

            1. Copy the folder and rename the package.
            2. Fill in the address of the API in `client.go`.
            3. Map the carrier's codes to `StatusError`.

            Then run the tests:

            ```bash
            go test ./carrier/...
            ```

            - Codes of 500 and above are tried again, others are not.
            - Never put a real key in a test.

            """
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try text.write(to: file, atomically: true, encoding: .utf8)
        } catch {
            fatalError("Could not make the sample skill: \(error.localizedDescription)")
        }
        return Skill(name: name, details: details, origin: origin, harness: harness, file: file.path)
    }

    /// A message with pictures in the chat, and one that is not sent yet.
    private static func showSignIn(in session: ChatSession, isOpen: Bool, model: AppModel) {
        let message = "Claude Code stopped: Failed to authenticate: this login reached its time limit and cannot be renewed."
        if let index = model.library.sessions.firstIndex(where: { $0.id == session.id }) {
            model.library.sessions[index].items = [
                ChatItem(.user("Why do some addresses fail?")), ChatItem(.signInNeeded(.claudeCode, message))
            ]
        }
        model.page = .session(session.id)
        if isOpen, let page = URL(string: "https://claude.ai/oauth/authorize") {
            model.agentSignIn.showSample(.claudeCode, page: page)
        }
    }

    private static func showPictures(in session: ChatSession, model: AppModel) {
        do {
            let folder = FileManager.default.temporaryDirectory.appendingPathComponent("crosscode-sample-pictures")
            let file = Bundle.main.url(forResource: "AppIcon", withExtension: "icns")
            guard let file else {
                throw CrosscodeError("The app has no icon.")
            }
            let picture = try DraftImage(name: "login page.png", data: Data(contentsOf: file))
            var secondPicture = picture
            secondPicture.id = UUID()
            let sentImages = try Storage(folder: folder).saveImages([picture, secondPicture])
            model.library.sessions[0].items = [
                ChatItem(.images(sentImages)), ChatItem(.user("Which of these looks better?")),
                ChatItem(.images([sentImages[0]])), ChatItem(.user("And what about this one?")),
                ChatItem(.agent("They are the same picture."))
            ]
            model.draftImages[session.id] = [picture, secondPicture]
            model.drafts[session.id] = "Make it look like these"
            model.page = .session(session.id)
        } catch {
            model.errorMessage = error.localizedDescription
        }
    }

    static func rewindQuestion(_ model: AppModel) -> Overlays.Question? {
        guard let session = model.selectedSession, let message = session.items.first else {
            return nil
        }
        return RewindQuestion.make(
            for: message.id, in: session, files: ["carrier/client.go", "carrier/client_test.go"], aboutFiles: "", model: model)
    }

    /// A long answer with every kind of formatting.
    private static func longReply(project: Project) -> ChatSession {
        var result = session("What does this project do?", project, group: nil, .claudeCode, minutesAgo: 2)
        result.items = [
            ChatItem(.quote(QuotedText("The wait doubles each time, starting at 200 ms."))),
            ChatItem(.user("Why does it double? And what does this project do?")),
            ChatItem(.agent("""
                # Parcel API

                It looks up parcels at **several carriers** and gives them *one* shape. See [the guide](https://example.com).

                ### Key design rules

                - **Lookups are protected.** They have their own queue, limits and settings, so a slow import \
                can't delay them, even when `carrier/client.go` has to try again.
                - **Imports wait.**
                  - They run at night.
                  - [the schedule](https://example.com) is in `jobs/`
                - [x] Retries
                - [ ] Webhooks

                ### How it's built

                | Folder | Contents | Files |
                |---|---|--:|
                | `carrier/` | One client for each carrier, with retries and time limits | 14 |
                | `server/` | HTTP API | 9 |
                | `jobs/` | | 121 |

                9. Start the database.
                10. Run the server:

                    ```bash
                    # Starts everything
                    make run && curl "http://localhost:8080/parcels/1Z999AA10123456784?carrier=ups&details=full&language=en"
                    ```

                > The first start takes a minute.
                >
                > - Later starts are faster.

                ---

                ```go
                func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
                    return c.trackOnce(ctx, id) // no retry
                }
                ```

                Do you want to know more?
                """))
        ]
        return result
    }

    /// Selects from the middle of one list item to the middle of another.
    private static func selectPart(of session: ChatSession, in model: AppModel) {
        guard let item = session.items.last, case .agent(let text) = item.content else {
            return
        }
        let shownText = MarkdownFormatter.format(text, textSize: AppSettings.standardChatTextSize).string as NSString
        let start = shownText.range(of: "They have their own").location
        let end = shownText.range(of: "They run at night.").location
        let range = NSRange(location: start, length: end - start)
        model.selectText(shownText.substring(with: range), ranges: [range], itemID: item.id, in: session.id)
    }

    /// What a real shell and `go test` print, with their color codes.
    static let terminalOutput = [
        "\u{1B}[32m\u{1B}[1mparcel-api\u{1B}[0m \u{1B}[34mmain\u{1B}[0m % go test ./...",
        "ok      parcel-api/carriers     0.412s",
        "ok      parcel-api/orders       1.038s",
        "\u{1B}[31m--- FAIL: TestRetriesAfterTimeout (0.02s)\u{1B}[0m",
        "    client_test.go:48: got 1 try, want 3",
        "\u{1B}[31mFAIL\u{1B}[0m    parcel-api/webhooks     0.227s",
        "\u{1B}[32m\u{1B}[1mparcel-api\u{1B}[0m \u{1B}[34mmain\u{1B}[0m % git status --short",
        " \u{1B}[31mM\u{1B}[0m webhooks/client.go",
        "\u{1B}[32m??\u{1B}[0m webhooks/client_test.go",
        "\u{1B}[32m\u{1B}[1mparcel-api\u{1B}[0m \u{1B}[34mmain\u{1B}[0m % "
    ].joined(separator: "\r\n")

    private static var foundProjects: [FoundProject] {
        let day = 86_400.0
        let shopKey = WorkEnvironment.Variable(name: "SHOP_URL", value: "http://localhost:3000")
        let testDatabase = WorkEnvironment.Variable(name: "DATABASE_URL", value: "postgres://localhost/test")
        let rows: [(name: String, usesGit: Bool, check: String, variables: [WorkEnvironment.Variable], sources: [FoundProject.Source], days: Double)] = [
            ("billing-service", true, "go test ./...", [testDatabase, shopKey], [.claudeCode, .claudeDesktop], 0.1),
            ("mobile-app", true, "npm test", [], [.codex], 1),
            ("design-notes", false, "", [], [.claudeDesktop], 3),
            ("route-planner", true, "cargo test", [], [.claudeCode, .codex], 8),
            ("old-website", true, "", [], [.cursor], 40)
        ]
        return rows.map { row in
            let environment = WorkEnvironment(
                name: "Default", checkCommand: row.check, variables: row.variables)
            let folder = NSHomeDirectory() + "/code/" + row.name
            return FoundProject(
                project: Project(name: row.name, folder: folder, usesGit: row.usesGit, environments: [environment]),
                sources: row.sources, lastUsed: Date().addingTimeInterval(-row.days * day))
        }
    }

    private static let harnesses: [HarnessInfo] = [
        HarnessInfo(kind: .claudeCode, status: .ready, models: [
            makeModel("default", "Default (recommended)", "Opus 5.6 \u{00B7} For complex work and everyday tasks", short: "Opus 5.6", isDefault: true),
            makeModel("opus", "Opus 5.6", "For complex work and everyday tasks"),
            makeModel("fable", "Fable 5.2", "For your toughest challenges"),
            makeModel("sonnet", "Sonnet 5.6", "Most efficient for simpler tasks"),
            makeModel("haiku", "Haiku 5.5", "Fastest for quick answers"),
            makeModel("claude-opus-5-5", "Opus 5.5", "", isOlder: true),
            makeModel("claude-sonnet-5-5", "Sonnet 5.5", "", isOlder: true)
        ], limits: makeLimits(fiveHours: 34, weekly: 21)),
        HarnessInfo(kind: .codex, status: .ready, models: [
            makeModel("gpt-5.6-luna", "GPT-5.6-Luna", "Fast model for simpler tasks", isDefault: true)
        ], limits: makeLimits(fiveHours: 12, weekly: 8)),
        HarnessInfo(kind: .antigravity, status: .notInstalled),
        HarnessInfo(kind: .openCode, status: .ready, models: [
            makeModel("opencode/big-pickle", "big-pickle", "From opencode", isDefault: true)
        ]),
        HarnessInfo(kind: .grokBuild, status: .signInNeeded),
        HarnessInfo(kind: .museCode, status: .notInstalled),
        HarnessInfo(kind: .kiro, status: .notInstalled),
        HarnessInfo(kind: .openRouter, status: .signInNeeded)
    ]

    private static let openRouter = HarnessInfo(kind: .openRouter, status: .ready, models: [
        makeRouterModel("openrouter/auto", "Auto Router", "OpenRouter", "2M context \u{00B7} price varies"),
        makeRouterModel("moonshotai/kimi-k3.2-flash", "Kimi K3.2 Flash", "MoonshotAI", "1M context \u{00B7} $0.30 in, $1.20 out"),
        makeRouterModel("anthropic/claude-opus-5.6", "Claude Opus 5.6", "Anthropic", "1M context \u{00B7} $4.00 in, $20.00 out"),
        makeRouterModel("openai/gpt-5.6-luna", "GPT-5.6 Luna", "OpenAI", "400K context \u{00B7} $0.25 in, $2.00 out"),
        makeRouterModel("google/gemini-helium", "Gemini Helium", "Google", "1M context \u{00B7} $0.50 in, $3.00 out"),
        makeRouterModel("deepseek/deepseek-chat", "DeepSeek Chat", "DeepSeek", "128K context \u{00B7} $0.28 in, $0.42 out"),
        makeRouterModel("qwen/qwen3-coder", "Qwen3 Coder", "Qwen", "262K context \u{00B7} free"),
        makeRouterModel("mistralai/devstral", "Devstral", "Mistral", "262K context \u{00B7} $0.40 in, $2.00 out"),
        makeRouterModel("amazon/nova-pro", "Nova Pro", "Amazon", "300K context \u{00B7} $0.80 in, $3.20 out"),
        makeRouterModel("x-ai/grok-code", "Grok Code", "xAI", "256K context \u{00B7} $0.20 in, $1.50 out"),
        makeRouterModel("reflection/reflection", "Reflection", "Reflection", "128K context \u{00B7} $0.60 in, $2.40 out"),
        makeRouterModel("elorian/elorian", "Elorian", "Elorian", "128K context \u{00B7} $0.10 in, $0.40 out")
    ])

    private static func makeRouterModel(
        _ id: String, _ name: String, _ companyName: String, _ details: String
    ) -> AgentModel {
        let companyID = id.components(separatedBy: "/")[0]
        return AgentModel(
            id: id, name: name, shortName: name, details: companyName + " \u{00B7} " + details,
            isDefault: false, isOlder: false, company: ModelCompany(id: companyID, name: companyName))
    }

    private static func makeLimits(fiveHours: Double, weekly: Double) -> [UsageLimit] {
        return [
            UsageLimit(lengthMinutes: 300, usedPercent: fiveHours, resetsAt: Date().addingTimeInterval(7_200)),
            UsageLimit(lengthMinutes: 10_080, usedPercent: weekly, resetsAt: Date().addingTimeInterval(259_200))
        ]
    }

    private static func makeModel(
        _ id: String, _ name: String, _ details: String, short: String? = nil, isDefault: Bool = false, isOlder: Bool = false
    ) -> AgentModel {
        return AgentModel(
            id: id, name: name, shortName: short ?? name, details: details, isDefault: isDefault, isOlder: isOlder,
            effortLevels: ["low", "medium", "high", "xhigh", "max"].map { EffortLevel($0) })
    }

    private static func session(
        _ title: String, _ project: Project, group: SessionGroup?, _ harness: HarnessKind, minutesAgo: Double
    ) -> ChatSession {
        var session = ChatSession(
            title: title, projectID: project.id, environmentID: project.environments.first?.id,
            agent: AgentChoice(harness: harness), mode: .edit)
        session.groupID = group?.id
        session.updatedAt = Date().addingTimeInterval(-minutesAgo * 60)
        return session
    }

    // MARK: Code

    private static let files = [
        "api/parcels.go", "api/parcels_test.go", "api/server.go", "carrier/address.go", "carrier/client.go",
        "carrier/client_test.go", "carrier/errors.go", "config/config.go", "notify/send.go", "go.mod", "main.go", "README.md"
    ]

    private static func showCode(_ model: AppModel, selectsLines: Bool = true) {
        let results = [
            FileMatches(path: "api/parcels.go", matches: [
                .init(lineNumber: 41, text: "parcel, err := s.carrier.Track(r.Context(), id)"),
                .init(lineNumber: 58, text: "// Track shows where a parcel is.")
            ]),
            FileMatches(path: "carrier/client.go", matches: [
                .init(lineNumber: 25, text: "// Track asks the carrier where a parcel is."),
                .init(lineNumber: 26, text: "func (c *Client) Track(ctx context.Context, id string)"),
                .init(lineNumber: 43, text: "func (c *Client) trackOnce(ctx context.Context, id")
            ]),
            FileMatches(path: "carrier/client_test.go", matches: [
                .init(lineNumber: 19, text: "func TestTrackRetries(t *testing.T) {"),
                .init(lineNumber: 27, text: "parcel, err := client.Track(ctx, \"P-1042\")")
            ])
        ]
        let changes = FileChanges([
            "api/parcels.go": .edited, "carrier/client.go": .edited, "carrier/client_test.go": .added,
            "carrier/errors.go": .deleted, "notify/send.go": .added, "go.mod": .conflicted
        ])
        model.code.showSample(
            files: files, changes: changes, openPaths: ["api/parcels.go", "carrier/client.go", "README.md"],
            file: CodeFile(path: "carrier/client.go", text: clientCode),
            selectedLines: selectsLines ? 43...49 : nil, searchText: selectsLines ? "" : "track", results: selectsLines ? nil : results)
        model.newSession.message = "Can this fail without telling the caller why?"
        model.view = .code
    }

    private static func codeQuestion(project: Project) -> ChatSession {
        var result = session("What happens when the carrier is slow?", project, group: nil, .claudeCode, minutesAgo: 1)
        result.agent.modelID = "opus"
        result.mode = .ask
        result.workspace = Workspace(folder: "/sample", branchName: "sample")
        let selection = CodeFile(path: "carrier/client.go", text: clientCode).selection(26...40)
        result.items = [
            ChatItem(.code(selection)),
            ChatItem(.user("What happens here when the carrier is slow instead of down?")),
            ChatItem(.tools([
                ToolUse(id: "1", kind: .read, title: "Read client.go", status: .done),
                ToolUse(id: "2", kind: .search, title: "Searched for http.Client", details: "main.go", status: .done)
            ])),
            ChatItem(.agent("""
                Nothing stops a slow call here. The loop only reacts to errors, and a slow answer is not an error.

                - `trackOnce` uses the client from `main.go`, which has no time limit.
                - So one slow call can take up the whole request, and the second and third attempt never start.

                A limit per attempt would fix this, for example two seconds inside the loop. Do you want me to add it?
                """))
        ]
        return result
    }

    private static let clientCode = """
        package carrier

        import (
        \t"context"
        \t"encoding/json"
        \t"fmt"
        \t"net/http"
        \t"time"
        )

        const (
        \tmaxAttempts = 3
        \tfirstWait   = 200 * time.Millisecond
        )

        /*
        Client talks to the carrier's service.
        It is safe to use from several requests at once.
        */
        type Client struct {
        \taddress string
        \thttp    *http.Client
        }

        // Track asks the carrier where a parcel is.
        func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
        \twait := firstWait
        \tfor attempt := 1; ; attempt++ {
        \t\tparcel, err := c.trackOnce(ctx, id)
        \t\tif err == nil || !isRetryable(err) || attempt == maxAttempts {
        \t\t\treturn parcel, err
        \t\t}
        \t\tselect {
        \t\tcase <-ctx.Done():
        \t\t\treturn nil, ctx.Err()
        \t\tcase <-time.After(wait):
        \t\t\twait = wait * 2
        \t\t}
        \t}
        }

        // trackOnce makes a single call.
        func (c *Client) trackOnce(ctx context.Context, id string) (*Parcel, error) {
        \turl := fmt.Sprintf("%s/parcels/%s", c.address, id)
        \trequest, err := http.NewRequestWithContext(ctx, "GET", url, nil)
        \tif err != nil {
        \t\treturn nil, err
        \t}
        \tresponse, err := c.http.Do(request)
        \tif err != nil {
        \t\treturn nil, err
        \t}
        \tdefer response.Body.Close()
        \tif response.StatusCode != http.StatusOK {
        \t\treturn nil, StatusError{Code: response.StatusCode}
        \t}
        \tvar parcel Parcel
        \treturn &parcel, json.NewDecoder(response.Body).Decode(&parcel)
        }
        """

    // MARK: A session that makes a whole change at once

    private static func retriesSession(project: Project, group: SessionGroup) -> ChatSession {
        var result = session("Retry failed carrier calls", project, group: group, .claudeCode, minutesAgo: 4)
        result.agent.modelID = "opus"
        result.workspace = Workspace(folder: "/sample", branchName: "crosscode/retry-failed-carrier-calls-4f2a91")
        result.contextUsage = ContextUsage(usedTokens: 174_800, maxTokens: 400_000, parts: [
            .init(id: "messages", name: "Messages", tokens: 109_500, kind: .used),
            .init(id: "mcp_tools", name: "MCP tools", tokens: 22_700, kind: .used),
            .init(id: "system_tools", name: "System tools", tokens: 16_500, kind: .used),
            .init(id: "system_prompt", name: "System prompt", tokens: 11_800, kind: .used),
            .init(id: "skills", name: "Skills", tokens: 8_500, kind: .used),
            .init(id: "mcp_instructions", name: "MCP server instructions", tokens: 5_800, kind: .used),
            .init(id: "autocompact_buffer", name: "Autocompact buffer", tokens: 33_000, kind: .buffer),
            .init(id: "mcp_tools_deferred", name: "MCP tools (deferred)", tokens: 136_100, kind: .deferred),
            .init(id: "system_tools_deferred", name: "System tools (deferred)", tokens: 23_100, kind: .deferred)
        ], compactsAtTokens: 367_000)
        result.hasChanges = true
        result.items = [
            ChatItem(.user("Looking up a parcel fails whenever the carrier has a bad minute. Can you make it try again?")),
            ChatItem(.agent("I'll look at how the client handles errors today.")),
            ChatItem(.tools([
                ToolUse(id: "1", kind: .read, title: "Read client.go", status: .done),
                ToolUse(id: "2", kind: .search, title: "Searched for StatusError", details: "carrier/client.go", status: .done),
                ToolUse(id: "3", kind: .edit, title: "Changed Track in client.go: wait := firstWait", status: .done)
            ])),
            ChatItem(.agent("""
                `Track` now tries up to three times when the carrier is down.

                - It only retries codes of 500 and above. A 404 means the parcel doesn't exist, so asking again can't help.
                - The wait doubles each time, starting at 200 ms.
                - If the caller cancels, it stops at once.

                Do you want the number of attempts to be a setting?
                """)),
            ChatItem(.changes(DiffParser.parse(retriesDiff).map { ChangedFile($0) })),
            ChatItem(.check(CheckResult(command: "go test ./...", passed: true, output: "ok  \tparcel-api/carrier\t0.31s", seconds: 2)))
        ]
        return result
    }

    private static let retriesDiff = """
        diff --git a/carrier/client.go b/carrier/client.go
        --- a/carrier/client.go
        +++ b/carrier/client.go
        @@ -8,2 +8,7 @@
         )
         
        +const (
        +\tmaxAttempts = 3
        +\tfirstWait   = 200 * time.Millisecond
        +)
        +
        @@ -30,3 +35,17 @@
         func (c *Client) Track(ctx context.Context, id string) (*Parcel, error) {
        -\treturn c.trackOnce(ctx, id)
        +\twait := firstWait
        +\tfor attempt := 1; ; attempt++ {
        +\t\tparcel, err := c.trackOnce(ctx, id)
        +\t\tif err == nil || !isRetryable(err) || attempt == maxAttempts {
        +\t\t\treturn parcel, err
        +\t\t}
        +\t\tselect {
        +\t\tcase <-ctx.Done():
        +\t\t\treturn nil, ctx.Err()
        +\t\tcase <-time.After(wait):
        +\t\t\twait = wait * 2
        +\t\t}
        +\t}
         }
        """

    // MARK: A session with a long task

    /// The agent is halfway, and its checklist has moved up in the chat.
    private static func showChecklist(in session: ChatSession, model: AppModel) {
        guard let index = model.library.sessions.firstIndex(where: { $0.id == session.id }) else {
            return
        }
        model.library.sessions[index].items = [
            ChatItem(.user("Retry failed carrier calls everywhere, make the number of attempts a setting, and document it.")),
            ChatItem(.agent("This touches several packages, so I'll work through a checklist.")),
            ChatItem(.checklist(Checklist(items: [
                .init(title: "Find every place that calls a carrier", status: .done),
                .init(title: "Retry in the carrier client", status: .done),
                .init(title: "Add a setting for the number of attempts", status: .inProgress),
                .init(title: "Test slow, broken and canceled calls"),
                .init(title: "Describe the setting in the README")
            ]))),
            ChatItem(.tools([
                ToolUse(id: "1", kind: .search, title: "Searched for carrier.Client", status: .done),
                ToolUse(id: "2", kind: .edit, title: "Changed Track in client.go: wait := firstWait", status: .done)
            ])),
            ChatItem(.agent("The client now tries again when a carrier is down. Next is the setting.")),
            ChatItem(.tools([ToolUse(id: "3", kind: .read, title: "Read config.go")]))
        ]
        model.page = .session(session.id)
        model.activity[session.id] = "Read config.go"
    }

    // MARK: A session with several short questions

    /// Has most kinds of entries close together, to see whether they fit with each other.
    private static func showShortTurns(in session: ChatSession, model: AppModel) {
        guard let index = model.library.sessions.firstIndex(where: { $0.id == session.id }) else {
            return
        }
        let file = ChangedFile(path: "carrier/errors.go", addedCount: 4, removedCount: 0)
        model.library.sessions[index].items = [
            ChatItem(.user("Add a type for carrier errors")),
            ChatItem(.tools([
                ToolUse(id: "1", kind: .edit, title: "Edited errors.go", status: .failed),
                ToolUse(id: "2", kind: .edit, title: "Edited errors.go", status: .done)
            ])),
            ChatItem(.agent("Done. The type is in `carrier/errors.go`.")),
            ChatItem(.changes([file])),
            ChatItem(.quote(QuotedText("The type is in carrier/errors.go."))),
            ChatItem(.user("Show me what you added")),
            ChatItem(.tools([ToolUse(id: "3", kind: .read, title: "Read errors.go", status: .done)])),
            ChatItem(.agent("""
                Here's the content of `errors.go`:

                ```go
                // StatusError says which code the carrier answered with.
                type StatusError struct {
                    Code int
                }
                ```
                """))
        ]
        model.page = .session(session.id)
    }

    // MARK: A session that works step by step

    private static func webhookSession(project: Project, group: SessionGroup) -> ChatSession {
        var result = session("Tell shops about deliveries", project, group: group, .claudeCode, minutesAgo: 26)
        result.agent.modelID = "opus"
        result.mode = .steps
        result.workspace = Workspace(folder: "/sample", branchName: "crosscode/tell-shops-when-a-8c03de")
        result.hasChanges = true

        var plan = CodingTask(
            title: "Delivery messages for shops", request: "", worktreePath: "/sample", branchName: "sample",
            agent: result.agent, checkCommand: "go test ./...")
        plan.steps = [
            Step(title: "Store each shop's web address", goal: "Add a field for the address that receives messages."),
            Step(title: "Send a signed message", goal: "Send the parcel's status to the shop, signed so the shop can trust it."),
            Step(title: "Try again when a shop is offline", goal: "Keep unsent messages and send them later, for up to a day.")
        ]
        plan.steps[0].status = .accepted
        plan.steps[1].status = .review
        plan.steps[1].explanations = [
            Explanation(
                file: "notify/send.go", line: 14, title: "Sign the message with the shop's own key",
                why: "Anyone can send a request to a public address. The signature lets the shop check that it came from us.",
                notChosen: "one key for all shops. If it leaked, every shop would be affected."),
        ]
        plan.steps[1].reviewedBy = HarnessKind.codex.name
        plan.steps[1].reviewNotes = [
            ReviewNote(
                file: "notify/send.go", line: 24, title: "No time limit",
                detail: "The default client waits forever, so one slow shop could block all the others.",
                reviewer: HarnessKind.codex.name)
        ]
        result.plans = [plan]
        result.items = [
            ChatItem(.user("Shops want to know as soon as a parcel is delivered. Send them a message when that happens.")),
            ChatItem(.plan(plan.id)),
            ChatItem(.notice("Step 1 accepted and committed.")),
            ChatItem(.agent("**Step 2: Send a signed message.** Shops now get the parcel's status as signed JSON. Nothing calls it yet. Step 3 connects it to deliveries.")),
            ChatItem(.changes(DiffParser.parse(webhookDiff).map { ChangedFile($0) })),
            ChatItem(.check(CheckResult(command: "go test ./...", passed: true, output: "ok", seconds: 2)))
        ]
        return result
    }

    private static let webhookDiff = """
        diff --git a/notify/send.go b/notify/send.go
        new file mode 100644
        --- /dev/null
        +++ b/notify/send.go
        @@ -0,0 +1,21 @@
        +// Send tells a shop about a change to one of its parcels.
        +func Send(ctx context.Context, shop Shop, parcel Parcel) error {
        +\tbody, err := json.Marshal(parcel)
        +\tif err != nil {
        +\t\treturn err
        +\t}
        +\trequest, err := http.NewRequestWithContext(ctx, "POST", shop.Address, bytes.NewReader(body))
        +\tif err != nil {
        +\t\treturn err
        +\t}
        +\trequest.Header.Set("X-Signature", sign(body, shop.Key))
        +\tresponse, err := http.DefaultClient.Do(request)
        +\tif err != nil {
        +\t\treturn err
        +\t}
        +\tdefer response.Body.Close()
        +\tif response.StatusCode >= 300 {
        +\t\treturn fmt.Errorf("shop answered %d", response.StatusCode)
        +\t}
        +\treturn nil
        +}
        diff --git a/config/config.go b/config/config.go
        --- a/config/config.go
        +++ b/config/config.go
        @@ -12,2 +12,2 @@
         \tBaseURL: "https://api.carrier.test",
        -\tTimeout: 10 * time.Second,
        +\tTimeout: 4 * time.Second,
        """
}
#endif

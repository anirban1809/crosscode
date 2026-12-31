namespace Crosscode;

/// <summary>The sample agents with their models, and what they find: skills and other projects.</summary>
public static partial class SampleData
{
    /// <summary>
    /// For the few samples that only work as files. Several screenshots are taken at the same time,
    /// so each running app has a folder of its own.
    /// </summary>
    private static string SampleFolder =>
        Path.Combine(Path.GetTempPath(), "crosscode-samples", $"app-{Environment.ProcessId}");

    /// <summary>Called when the picture is done.</summary>
    public static void RemoveFiles()
    {
        try
        {
            if (Directory.Exists(SampleFolder))
            {
                Directory.Delete(SampleFolder, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The window may still show one of the files. They are small, and Windows cleans up this folder.
        }
    }

    // MARK: Agents

    private static ValueList<HarnessInfo> Harnesses =>
    [
        new HarnessInfo(HarnessKind.ClaudeCode, new HarnessInfoStatus.Ready())
        {
            Models =
            [
                MakeModel(
                    "default", "Default (recommended)", "Opus 5.6 \u00B7 For complex work and everyday tasks",
                    shortName: "Opus 5.6", isDefault: true),
                MakeModel("opus", "Opus 5.6", "For complex work and everyday tasks"),
                MakeModel("fable", "Fable 5.2", "For your toughest challenges"),
                MakeModel("sonnet", "Sonnet 5.6", "Most efficient for simpler tasks"),
                MakeModel("haiku", "Haiku 5.5", "Fastest for quick answers"),
                MakeModel("claude-opus-5-5", "Opus 5.5", "", isOlder: true),
                MakeModel("claude-sonnet-5-5", "Sonnet 5.5", "", isOlder: true)
            ],
            Limits = MakeLimits(fiveHours: 34, weekly: 21)
        },
        new HarnessInfo(HarnessKind.Codex, new HarnessInfoStatus.Ready())
        {
            Models = [MakeModel("gpt-5.6-luna", "GPT-5.6-Luna", "Fast model for simpler tasks", isDefault: true)],
            Limits = MakeLimits(fiveHours: 12, weekly: 8)
        },
        new HarnessInfo(HarnessKind.Antigravity, new HarnessInfoStatus.NotInstalled()),
        new HarnessInfo(HarnessKind.OpenCode, new HarnessInfoStatus.Ready())
        {
            Models = [MakeModel("opencode/big-pickle", "big-pickle", "From opencode", isDefault: true)]
        },
        new HarnessInfo(HarnessKind.GrokBuild, new HarnessInfoStatus.SignInNeeded()),
        new HarnessInfo(HarnessKind.MuseCode, new HarnessInfoStatus.NotInstalled()),
        new HarnessInfo(HarnessKind.Kiro, new HarnessInfoStatus.NotInstalled()),
        new HarnessInfo(HarnessKind.OpenRouter, new HarnessInfoStatus.SignInNeeded())
    ];

    private static HarnessInfo OpenRouter => new(HarnessKind.OpenRouter, new HarnessInfoStatus.Ready())
    {
        Models =
        [
            MakeRouterModel("openrouter/auto", "Auto Router", "OpenRouter", "2M context \u00B7 price varies"),
            MakeRouterModel(
                "moonshotai/kimi-k3.2-flash", "Kimi K3.2 Flash", "MoonshotAI",
                "1M context \u00B7 $0.30 in, $1.20 out"),
            MakeRouterModel(
                "anthropic/claude-opus-5.6", "Claude Opus 5.6", "Anthropic",
                "1M context \u00B7 $4.00 in, $20.00 out"),
            MakeRouterModel(
                "openai/gpt-5.6-luna", "GPT-5.6 Luna", "OpenAI", "400K context \u00B7 $0.25 in, $2.00 out"),
            MakeRouterModel(
                "google/gemini-helium", "Gemini Helium", "Google", "1M context \u00B7 $0.50 in, $3.00 out"),
            MakeRouterModel(
                "deepseek/deepseek-chat", "DeepSeek Chat", "DeepSeek", "128K context \u00B7 $0.28 in, $0.42 out"),
            MakeRouterModel("qwen/qwen3-coder", "Qwen3 Coder", "Qwen", "262K context \u00B7 free"),
            MakeRouterModel(
                "mistralai/devstral", "Devstral", "Mistral", "262K context \u00B7 $0.40 in, $2.00 out"),
            MakeRouterModel("amazon/nova-pro", "Nova Pro", "Amazon", "300K context \u00B7 $0.80 in, $3.20 out"),
            MakeRouterModel("x-ai/grok-code", "Grok Code", "xAI", "256K context \u00B7 $0.20 in, $1.50 out"),
            MakeRouterModel(
                "reflection/reflection", "Reflection", "Reflection", "128K context \u00B7 $0.60 in, $2.40 out"),
            MakeRouterModel("elorian/elorian", "Elorian", "Elorian", "128K context \u00B7 $0.10 in, $0.40 out")
        ]
    };

    private static AgentModel MakeRouterModel(string id, string name, string companyName, string details)
    {
        string companyId = id.Split('/')[0];
        return new AgentModel(
            id, name, ShortName: name, $"{companyName} \u00B7 {details}", IsDefault: false, IsOlder: false)
        {
            Company = new ModelCompany(companyId, companyName)
        };
    }

    private static AgentModel MakeModel(
        string id, string name, string details, string? shortName = null, bool isDefault = false,
        bool isOlder = false)
    {
        return new AgentModel(id, name, shortName ?? name, details, isDefault, isOlder)
        {
            EffortLevels =
            [
                new EffortLevel("low"), new EffortLevel("medium"), new EffortLevel("high"), new EffortLevel("xhigh"),
                new EffortLevel("max")
            ]
        };
    }

    private static ValueList<UsageLimit> MakeLimits(double fiveHours, double weekly)
    {
        const int minutesPerHour = 60;
        const int hoursPerWeek = 7 * 24;
        return
        [
            new UsageLimit(5 * minutesPerHour, fiveHours, DateTimeOffset.Now.AddHours(2)),
            new UsageLimit(hoursPerWeek * minutesPerHour, weekly, DateTimeOffset.Now.AddDays(3))
        ];
    }

    // MARK: Skills

    private static void ShowSkills(AppModel model, SampleDataScene scene, Guid sessionId)
    {
        model.SampleSkills = MakeSkills();
        model.Page = new AppPage.Session(sessionId);
        model.OpenSkills();
        SkillBrowser browser = model.SkillBrowser;
        if (scene == SampleDataScene.SkillEditor)
        {
            browser.StartEditing();
            SkillText text = browser.Document?.Text ?? new SkillText();
            browser.Edit(text with
            {
                Instructions = text.Instructions + "\nAsk before you change the retries of another carrier.\n"
            });
        }
        else if (scene == SampleDataScene.NewSkill)
        {
            browser.StartNewSkill();
            if (browser.Assistant is { } assistant)
            {
                assistant.Request = "Review a change before I merge it, and look for missing tests";
            }
            browser.Edit(new SkillText { Name = "Review Checklist" });
            // Shows what is missing.
            browser.Save();
        }
    }

    private static ValueList<Skill> MakeSkills() =>
    [
        MakeSkill(
            "carrier-api", "How to add a new carrier to the parcel API, with its retries and its tests.",
            SkillOrigin.Project, HarnessKind.ClaudeCode),
        MakeSkill(
            "grill-me",
            "Asks one question at a time about a plan, until every decision is clear. "
            + "Use it before building something large.",
            SkillOrigin.Account, HarnessKind.ClaudeCode),
        MakeSkill(
            "release-notes", "Writes the release notes from the commits since the last release.",
            SkillOrigin.Personal, HarnessKind.ClaudeCode),
        MakeSkill(
            "frontend-design", "Designs web pages and app screens that fit the product.",
            SkillOrigin.Personal, HarnessKind.Codex),
        MakeSkill("pdf:pdf", "Reads, makes and checks PDF files.", SkillOrigin.Plugin, HarnessKind.Codex)
    ];

    /// <summary>Skills are files, so this makes one in the temporary folder.</summary>
    private static Skill MakeSkill(string name, string details, SkillOrigin origin, HarnessKind harness)
    {
        // Windows does not allow a ":" in the name of a folder.
        string folder = Path.Combine(SampleFolder, "skills", name.Replace(':', '-'));
        string file = Path.Combine(folder, "SKILL.md");
        string text = $"""
            ---
            name: {name}
            description: {details}
            ---

            {SkillInstructions}

            """;
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, text);
        return new Skill(name, details, origin, harness, file);
    }

    private const string SkillInstructions = """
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
        """;

    // MARK: Projects of other agents

    private static ValueList<FoundProject> FoundProjects
    {
        get
        {
            var shopAddress = new WorkEnvironmentVariable("SHOP_URL", "http://localhost:3000");
            var testDatabase = new WorkEnvironmentVariable("DATABASE_URL", "postgres://localhost/test");
            return
            [
                MakeFoundProject(
                    "billing-service", "go test ./...", daysAgo: 0.1,
                    [FoundProjectSource.ClaudeCode, FoundProjectSource.ClaudeDesktop], [testDatabase, shopAddress]),
                MakeFoundProject("mobile-app", "npm test", daysAgo: 1, [FoundProjectSource.Codex], []),
                MakeFoundProject(
                    "design-notes", "", daysAgo: 3, [FoundProjectSource.ClaudeDesktop], [], usesGit: false),
                MakeFoundProject(
                    "route-planner", "cargo test", daysAgo: 8,
                    [FoundProjectSource.ClaudeCode, FoundProjectSource.Codex], []),
                MakeFoundProject("old-website", "", daysAgo: 40, [FoundProjectSource.Cursor], [])
            ];
        }
    }

    private static FoundProject MakeFoundProject(
        string name, string checkCommand, double daysAgo, ValueList<FoundProjectSource> sources,
        ValueList<WorkEnvironmentVariable> variables, bool usesGit = true)
    {
        var environment = new WorkEnvironment("Default", checkCommand) { Variables = variables };
        Project project = MakeProject(name, [environment]) with { UsesGit = usesGit };
        return new FoundProject(project, sources, DateTimeOffset.Now.AddDays(-daysAgo));
    }
}

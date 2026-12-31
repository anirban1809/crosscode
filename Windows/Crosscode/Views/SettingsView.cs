namespace Crosscode;

/// <summary>Shows one page of Settings. The sidebar has the list of pages.</summary>
public sealed class SettingsView : View
{
    private static AppModel Model => App.Model;

    public SettingsView(SettingsPage page)
    {
        Stack sections = page switch
        {
            SettingsPage.Appearance => MakeAppearance(),
            SettingsPage.Sessions => MakeSessions(),
            SettingsPage.Editor => MakeEditor(),
            SettingsPage.Agents => MakeAgents(),
            SettingsPage.Languages => MakeLanguages(),
            _ => MakeFiles()
        };
        Child = Pages.Page(page.Label(), sections);
    }

    // MARK: Appearance

    private static Stack MakeAppearance()
    {
        const double smallestChatText = 12;
        const double largestChatText = 20;
        const double smallestCodeText = 10;
        const double largestCodeText = 18;
        var appearance = new Bound<Appearance>(() => AppSettings.Appearance, value => AppSettings.Appearance = value);
        var scheme = new Bound<AppColorScheme>(() => AppSettings.ColorScheme, value => AppSettings.ColorScheme = value);
        var zoom = new Bound<double>(() => AppSettings.ZoomPercent, value => AppSettings.ZoomPercent = value);
        var chatSize = new Bound<double>(() => AppSettings.ChatTextSize, value => AppSettings.ChatTextSize = value);
        var codeSize = new Bound<double>(() => AppSettings.CodeTextSize, value => AppSettings.CodeTextSize = value);
        var terminalSize = new Bound<double>(
            () => AppSettings.TerminalTextSize, value => AppSettings.TerminalTextSize = value);
        var grouping = new Bound<SessionGrouping>(() => AppSettings.Grouping, value => AppSettings.Grouping = value);

        return Ui.Column(48, new SettingsSection("",
            new SettingsRow("Theme", Inputs.ChoiceBar("Theme", Appearances.All, appearance, choice => choice.Label())),
            new SettingsRow(
                "Color scheme",
                Menus.ChoiceMenu("Color scheme", AppColorSchemes.All, scheme, choice => choice.Label()),
                "Also colors code and the terminal. Each one has a light and a dark version."),
            new SettingsRow(
                "Zoom",
                Inputs.SizeControl(
                    "Zoom", zoom, Zoom.SmallestUsablePercent, Zoom.LargestUsablePercent, Zoom.StepPercent, "%"),
                "Makes everything larger or smaller. You can also press Ctrl++ and Ctrl+-, or Ctrl+0 for normal size."),
            new SettingsRow(
                "Chat text size",
                Inputs.SizeControl("Chat text size", chatSize, smallestChatText, largestChatText)),
            new SettingsRow(
                "Code text size",
                Inputs.SizeControl("Code text size", codeSize, smallestCodeText, largestCodeText)),
            new SettingsRow(
                "Terminal text size",
                Inputs.SizeControl("Terminal text size", terminalSize, smallestCodeText, largestCodeText)),
            MakeShellRow(),
            new SettingsRow(
                "Group sessions",
                Menus.ChoiceMenu("Group sessions", SessionGroupings.All, grouping, choice => choice.Label()))));
    }

    /// <summary>Only Windows needs this. A Mac has one shell that the user has set for all apps.</summary>
    private static SettingsRow MakeShellRow()
    {
        var shells = new State<ValueList<ShellProgram>>([]);
        if (!Model.UsesSampleData)
        {
            // Looks in several folders, so it must not hold up the window.
            WindowThread.Start(async () => shells.Value = await Task.Run(ShellConnection.AvailableShells));
        }

        string ChosenName()
        {
            string path = AppSettings.TerminalShell;
            if (path.Length == 0)
            {
                return "Automatic";
            }
            // A shell that was removed is not in the list, but its file name still says which one it was.
            ShellProgram? shell = shells.Value.FirstOrDefault(shell => shell.Path == path);
            return shell?.Name ?? Path.GetFileNameWithoutExtension(path);
        }
        List<MenuItem> MakeItems()
        {
            List<MenuItem> items =
            [
                new MenuItem("Automatic", () => AppSettings.TerminalShell = "")
                {
                    Details = shells.Value.FirstOrDefault()?.Name ?? "",
                    IsChosen = AppSettings.TerminalShell.Length == 0
                }
            ];
            foreach (ShellProgram shell in shells.Value)
            {
                items.Add(new MenuItem(shell.Name, () => AppSettings.TerminalShell = shell.Path)
                {
                    Details = shell.Path, IsChosen = AppSettings.TerminalShell == shell.Path
                });
            }
            return items;
        }
        Button menu = Menus.MenuButton(
            "Terminal shell", Menus.Label(() => null, ChosenName), MakeItems, width: 400, hasBorder: true,
            alignsRight: true);
        return new SettingsRow("Terminal shell", menu, "For new terminals. Open ones keep their shell.");
    }

    // MARK: Sessions

    private static Stack MakeSessions()
    {
        return Ui.Column(48, MakeNewSessions(), MakeAfterAnswers(), MakeAfterChanges());
    }

    private static SettingsSection MakeNewSessions()
    {
        const double menuWidth = 400;
        var mode = new Bound<SessionMode>(() => AppSettings.Mode, value => AppSettings.Mode = value);
        var permissions = new Bound<PermissionMode>(() => AppSettings.PermissionMode, value =>
        {
            AppSettings.PermissionMode = value;
            Model.NewSession = Model.NewSession with { PermissionMode = null };
        });
        var workPlace = new Bound<WorkPlace>(() => AppSettings.WorkPlace, value =>
        {
            AppSettings.WorkPlace = value;
            Model.NewSession = Model.NewSession with { WorkPlace = null };
        });
        var branchPrefix = new Bound<string>(() => AppSettings.BranchPrefix, value => AppSettings.BranchPrefix = value);

        Dynamic effortRow = Dynamic.When(CanChooseEffort, () => new SettingsRow(
            "Effort", new EffortMenu(() => Model.DefaultAgent, Model.SetDefaultAgent, hasBorder: true),
            "More effort is slower and uses more of your plan."));
        return new SettingsSection("New sessions",
            new SettingsRow(
                "Agent and model", new ModelButton(() => Model.DefaultAgent, Model.SetDefaultAgent, hasBorder: true)),
            effortRow,
            new SettingsRow(
                "Mode",
                Menus.ChoiceMenu(
                    "Mode", SessionModes.All, mode, choice => choice.Label(), choice => choice.Explanation(), 380),
                () => AppSettings.Mode.Explanation()),
            new SettingsRow(
                "Permissions",
                Menus.ChoiceMenu(
                    "Permissions", PermissionModes.All, permissions, choice => choice.Label(),
                    choice => choice.Explanation(HarnessKind.ClaudeCode), menuWidth),
                () => AppSettings.PermissionMode.Explanation(HarnessKind.ClaudeCode)),
            new SettingsRow(
                "Work in",
                Menus.ChoiceMenu(
                    "Work in", WorkPlaces.All, workPlace, choice => choice.Label(), choice => choice.Explanation(),
                    menuWidth),
                () => AppSettings.WorkPlace.Explanation() + " Projects without git always use the project folder."),
            new SettingsRow(
                "Branch prefix",
                Inputs.Field("Branch prefix", "None", branchPrefix, usesCodeFont: true).Sized(width: 200),
                () => $"For worktrees. Example: {ExampleBranch()}"));
    }

    private static bool CanChooseEffort()
    {
        return Model.DefaultAgent is { } agent && !Model.EffortLevelsOf(agent).IsEmpty;
    }

    private static string ExampleBranch()
    {
        return Workspace.MakeBranchName(AppSettings.BranchPrefix, "Fix the login page", "4f2a91");
    }

    private static SettingsSection MakeAfterAnswers()
    {
        var suggestsActions = new Bound<bool>(
            () => AppSettings.SuggestsActions, value => AppSettings.SuggestsActions = value);
        return new SettingsSection("After each answer",
            MakeSwitchRow(
                "Suggest what to do next", suggestsActions,
                "A small model writes them. It uses a little of your plan."));
    }

    private static SettingsSection MakeAfterChanges()
    {
        var runsChecks = new Bound<bool>(() => AppSettings.RunsChecks, value => AppSettings.RunsChecks = value);
        var opensChanges = new Bound<bool>(() => AppSettings.OpensChanges, value => AppSettings.OpensChanges = value);
        return new SettingsSection("After each change",
            MakeSwitchRow("Run the environment's check", runsChecks, "Step by step always runs it."),
            MakeSwitchRow("Open the changes panel", opensChanges));
    }

    private static SettingsRow MakeSwitchRow(string title, Bound<bool> isOn, string details = "")
    {
        return new SettingsRow(title, Inputs.Switch(title, isOn), details);
    }

    // MARK: Editor

    private static Stack MakeEditor()
    {
        // Null while Crosscode is still looking for them.
        var installedServers = new State<ValueList<InstalledLanguageServer>?>(null);
        if (!Model.UsesSampleData)
        {
            WindowThread.Start(async () => installedServers.Value =
                await Task.Run(() => LanguageServerKind.FindInstalled()));
        }
        var usesLanguageServers = new Bound<bool>(() => AppSettings.UsesLanguageServers, value =>
        {
            AppSettings.UsesLanguageServers = value;
            Model.Code.LanguageServerSettingChanged();
        });
        return Ui.Column(48,
            new SettingsSection("",
                MakeSwitchRow(
                    "Language servers", usesLanguageServers,
                    "They find mistakes and suggest names while you type. "
                    + "Some run parts of a project to understand it.")),
            new SettingsSection(
                "Installed language servers", Dynamic.Show(() => installedServers.Value, MakeInstalledServers)));
    }

    private static UIElement MakeInstalledServers(ValueList<InstalledLanguageServer>? servers)
    {
        if (servers is null)
        {
            return new SettingsRow("Looking for language servers", Ui.Text(""));
        }
        if (servers.IsEmpty)
        {
            return new SettingsRow(
                "None found", Ui.Text(""), "Open a code file in the editor to install one for its language.");
        }
        Stack rows = Ui.Column(0);
        foreach (InstalledLanguageServer server in servers)
        {
            TextBlock language = Ui.Text(server.LanguageName, color: Theme.Soft);
            rows.Children.Add(new SettingsRow(server.Name, language, server.Path));
        }
        return rows;
    }

    // MARK: Agents

    private static Stack MakeAgents()
    {
        Stack agents = Ui.Column(0).ForEach(
            () => Model.Harnesses.Where(harness => !harness.Kind.UsesApiKey()), harness => harness.Kind, MakeAgentRow);
        Dynamic openRouter = Dynamic.When(() => Model.Harness(HarnessKind.OpenRouter) is not null, () =>
        {
            HarnessInfo Harness() => Model.Harness(HarnessKind.OpenRouter)!;
            return new OpenRouterSettings(Harness, () => DetailsOf(Harness()));
        });
        return Ui.Column(48,
            new SettingsSection("",
                agents,
                new SettingsRow(
                    "Look for agents and models again", Buttons.Main("Refresh", Model.RefreshHarnesses))),
            openRouter);
    }

    private static UIElement MakeAgentRow(State<HarnessInfo> harness)
    {
        HarnessKind kind = harness.Value.Kind;
        Dynamic control = Dynamic.Show(
            () => harness.Value.Status is HarnessInfoStatus.NotInstalled,
            isMissing => isMissing ? MakeInstallButton(kind) : MakeLimitsAndSignIn(harness));
        return new SettingsRow(kind.Name(), control, () => DetailsOf(harness.Value));
    }

    private static Button MakeInstallButton(HarnessKind kind)
    {
        return Buttons.Main("Install", () => Model.OfferInstallation(kind)).Named($"Install {kind.Name()}");
    }

    private static Stack MakeLimitsAndSignIn(State<HarnessInfo> harness)
    {
        const double spacing = 20;
        HarnessKind kind = harness.Value.Kind;
        Stack limits = new Stack { IsRow = true, Spacing = spacing }
            .ForEach(() => harness.Value.Limits, limit => limit.LengthMinutes, MakeLimit)
            .ShownWhen(() => !harness.Value.Limits.IsEmpty);
        Button? signInButton = null;
        if (kind.CanSignInHere())
        {
            signInButton = Buttons.Main("Sign in", () => Model.SignIn(kind)).Named($"Sign in to {kind.Name()}");
        }
        return Ui.Row(spacing, limits, signInButton);
    }

    private static UIElement MakeLimit(State<UsageLimit> limit)
    {
        TextBlock text = Ui.Text("", color: Theme.Soft).Align(vertical: VerticalAlignment.Center);
        return text.Watch(shown =>
        {
            double percent = Math.Round(limit.Value.UsedPercent, MidpointRounding.AwayFromZero);
            shown.Text = $"{limit.Value.Name} {percent}%";
        });
    }

    private static string DetailsOf(HarnessInfo harness)
    {
        bool usesKey = harness.Kind.UsesApiKey();
        switch (harness.Status)
        {
            case HarnessInfoStatus.Loading:
                return "Checking";
            case HarnessInfoStatus.NotInstalled:
                return "Not installed";
            case HarnessInfoStatus.SignInNeeded:
                return usesKey ? "Add a key to use models from many companies" : "Not signed in";
            case HarnessInfoStatus.Unavailable unavailable:
                return unavailable.Reason;
        }

        int count = harness.Models.Count;
        if (usesKey)
        {
            return $"{count} models that can work as an agent. They run through Claude Code.";
        }
        string modelCount = count == 1 ? "1 model" : $"{count} models";
        if (!harness.Kind.CanSignInHere())
        {
            return $"{modelCount}. To add your accounts, run \"{harness.Kind.LoginCommand()}\" in a terminal.";
        }
        return $"{modelCount} on your account";
    }

    // MARK: Git and languages

    private static Stack MakeLanguages()
    {
        IEnumerable<DeveloperTool> languages = DeveloperTool.All.Where(tool => tool != DeveloperTool.Git);
        Button refreshButton = Buttons.Main("Refresh", () => WindowThread.Start(Model.DeveloperTools.LookAgain))
            .EnabledWhen(() => !Model.DeveloperTools.IsLooking);
        return Ui.Column(48,
            new SettingsSection("", MakeToolRow(DeveloperTool.Git)),
            new SettingsSection("Languages",
            [
                .. languages.Select(MakeToolRow),
                new SettingsRow(
                    "Look for them again", refreshButton, "After you installed something outside Crosscode")
            ]));
    }

    /// <summary>Git or a language, with its version or a button to install it.</summary>
    private static SettingsRow MakeToolRow(DeveloperTool tool)
    {
        TextBlock version = Ui.Text("", color: Theme.Soft);
        version.Watch(text => text.Text = Model.DeveloperTools.Find(tool)?.Version ?? "");
        Dynamic control = Dynamic.Show<bool>(
            () => Model.DeveloperTools.IsMissing(tool),
            isMissing => isMissing
                ? Buttons.Main("Install", () => Model.OfferInstallation(tool)).Named($"Install {tool.Name}")
                : version);
        return new SettingsRow(tool.Name, control, () => DetailsOf(tool));
    }

    private static string DetailsOf(DeveloperTool tool)
    {
        if (Model.DeveloperTools.Installed is null)
        {
            return "Checking";
        }
        if (Model.DeveloperTools.Find(tool) is { } installed)
        {
            return installed.Path;
        }
        return tool.Purpose.Length == 0 ? "Not installed" : $"{tool.Purpose}. Not installed.";
    }

    // MARK: Files

    private static Stack MakeFiles()
    {
        return Ui.Column(48, new SettingsSection("",
            new SettingsRow(
                "Sessions and project copies",
                Buttons.Main("Show in File Explorer", Model.ShowStorageInExplorer),
                Model.StorageFolder)));
    }
}

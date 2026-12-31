using System.Windows.Documents;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace Crosscode;

/// <summary>
/// The page with the skills that the user added to each agent. The list is on the left,
/// and the chosen skill is on the right. Opens with the "/skills" command.
/// </summary>
public sealed class SkillsView : View
{
    /// <summary>The buttons and fields of a skill need this much.</summary>
    private const double SmallestPageWidth = 380;

    /// <summary>Zero until the page is on screen.</summary>
    private readonly State<double> availableWidth = new(0);

    public SkillsView()
    {
        var listWidth = new Bound<double>(
            () => AppSettings.SkillListWidth, newWidth => AppSettings.SkillListWidth = newWidth);
        SkillList list = new SkillList()
            .Watch(shown => shown.Width = Math.Min(listWidth.Value, ListRange().Largest));
        Stack columns = Ui.Row(0,
            list.Align(vertical: VerticalAlignment.Stretch),
            new ResizableLine(ResizedSide.Left, listWidth, ListRange).Align(vertical: VerticalAlignment.Stretch),
            Dynamic.Show(FindPage, MakePage).Align(vertical: VerticalAlignment.Stretch).Grows());
        columns.SizeChanged += (_, change) => availableWidth.Value = change.NewSize.Width;
        Child = columns;
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    /// <summary>In a small window, the list gets narrower than the user made it.</summary>
    private (double Smallest, double Largest) ListRange()
    {
        double smallest = Layout.SmallestSkillListWidth;
        double largest = Layout.LargestSkillListWidth;
        if (availableWidth.Value > 0)
        {
            largest = Math.Min(largest, availableWidth.Value - SmallestPageWidth);
        }
        return (smallest, Math.Max(smallest, largest));
    }

    private enum Page
    {
        NewSkill,
        Skill,
        NoSkill
    }

    private static Page FindPage()
    {
        if (Browser.IsShowingNewSkill)
        {
            return Page.NewSkill;
        }
        return Browser.SelectedSkill is null ? Page.NoSkill : Page.Skill;
    }

    private static UIElement MakePage(Page page) => page switch
    {
        Page.NewSkill => new NewSkillPage(),
        Page.Skill => new SkillPage(),
        _ => MakeEmptyPage()
    };

    private static Grid MakeEmptyPage()
    {
        Border moveArea = Ui.Box(null).Background(Theme.Clear);
        WindowFrame.SetMovesWindow(moveArea, true);
        Stack invitation = Ui.Column(14,
            Ui.Paragraph("Skills tell your agents how to do a certain kind of work.", color: Theme.Soft),
            Buttons.Main("New skill", Browser.StartNewSkill, isPrimary: true).Align(HorizontalAlignment.Center))
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center)
            // While the agents answer, it is not known yet if there are skills.
            .ShownWhen(() => Browser.Kinds.Count > 0 && Browser.Answers.Keys.Count == Browser.Kinds.Count);
        return Ui.Layers(moveArea, invitation);
    }
}

// MARK: List

file sealed class SkillList : View
{
    private const double Margins = 14;
    private readonly State<string> searchText = new("");

    public SkillList()
    {
        FrameworkElement searchField = Inputs.Field("Search", "Search by name or description", searchText.Bind())
            .FocusedAtStart();
        Child = Ui.Column(0,
            MakeTopBar(),
            Ui.Box(searchField).Padding(Margins, 0, Margins, 14),
            Ui.HorizontalLine(),
            Ui.Scroll(Ui.Box(MakeSections()).Padding(Margins, 16)).Grows());
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    private static TopBar MakeTopBar()
    {
        Stack content = Ui.Row(8,
            Buttons.QuietIcon("chevron.left", "Back", App.Model.CloseSkills, 13, 2),
            Ui.Text("Skills", 14.5).Weight(FontWeights.SemiBold).IgnoringClicks(),
            Ui.Spacer(),
            Buttons.QuietIcon("plus", "New skill", Browser.StartNewSkill, 13, 1.7)
                .EnabledWhen(() => Browser.Kinds.Count > 0));
        return new TopBar(content, 10, 10);
    }

    private Stack MakeSections()
    {
        Stack sharedSection = Ui.Column(4, MakeSectionTitle("All agents"), MakeRows(() => Browser.SharedSkills))
            .ShownWhen(() => Browser.SharedSkills.Count > 0);
        return Ui.Column(22,
            MakeNote("Install an agent first. You can do that from the list of models.")
                .ShownWhen(() => App.Model.InstalledAgents.Count == 0),
            Dynamic.When(() => Browser.NewSkill is not null, MakeNewSkillRow),
            sharedSection,
            Ui.Column(22).ForEach(() => App.Model.InstalledAgents, kind => kind, kind => MakeSection(kind.Value)));
    }

    /// <summary>Lets the user look at other skills while writing a new one.</summary>
    private static SkillRow MakeNewSkillRow()
    {
        string FindTitle()
        {
            string typedName = Browser.NewSkill?.Text.Name ?? "";
            return typedName.Length == 0 ? "New skill" : typedName;
        }
        return new SkillRow(
            FindTitle, () => "New", () => "Not created yet", () => Browser.IsShowingNewSkill,
            () => Browser.NewSkill?.HasEdits == true, Browser.ShowNewSkill);
    }

    private Stack MakeSection(HarnessKind kind)
    {
        Dynamic answer = Dynamic.Show(
            // The rows follow the list themselves, so a new list does not need new rows.
            () => (IsAnswered: Browser.Answers[kind] is not null,
                Problem: (Browser.Answers[kind] as SkillBrowserAnswer.Failed)?.Message),
            shown =>
            {
                if (shown.Problem is not null)
                {
                    return MakeNote(shown.Problem);
                }
                return shown.IsAnswered ? MakeRows(() => Browser.OwnSkillsOf(kind)) : MakeWaitingNote();
            });
        return Ui.Column(4, MakeSectionTitle(kind.Name()), answer);
    }

    private static Stack MakeWaitingNote()
    {
        return Ui.Row(0, Inputs.Spinner().Margin(10, 0, 0, 0), MakeNote("Looking for skills"));
    }

    private static TextBlock MakeSectionTitle(string title)
    {
        TextBlock text = Ui.Text(title, 12.5, Theme.Faint).Margin(10, 0, 10, 4);
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(
            text, System.Windows.Automation.AutomationHeadingLevel.Level2);
        return text;
    }

    private Stack MakeRows(Func<ValueList<Skill>> skills)
    {
        List<Skill> FindShownSkills() => skills().Where(MatchesSearch).ToList();

        TextBlock note = MakeNote("").Watch(shown =>
        {
            shown.Text = skills().Count == 0 ? "No skills of its own." : "No skill matches.";
            shown.Visibility = FindShownSkills().Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        });
        return Ui.Column(4,
            note,
            Ui.Column(4).ForEach(FindShownSkills, skill => skill.Id, MakeSkillRow));
    }

    private static SkillRow MakeSkillRow(State<Skill> skill)
    {
        return new SkillRow(
            () => skill.Value.ShortName, () => skill.Value.Origin.RawValue(), () => skill.Value.Details,
            () => !Browser.IsShowingNewSkill && skill.Value.Id == Browser.SelectedSkill?.Id,
            () => Browser.SkillHasUnsavedEdits(skill.Value), () => Browser.Select(skill.Value))
            .RightClickMenu(() => SkillMenu.ItemsFor(skill.Value));
    }

    private static TextBlock MakeNote(string text) => Ui.Paragraph(text, color: Theme.Soft).Margin(10, 0);

    private bool MatchesSearch(Skill skill)
    {
        string search = searchText.Value.Trim();
        return skill.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || skill.Details.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }
}

/// <summary>One skill in the list. The note says where the skill comes from.</summary>
file sealed class SkillRow : View
{
    public SkillRow(
        Func<string> title, Func<string> note, Func<string> details, Func<bool> isSelected,
        Func<bool> hasUnsavedEdits, Action action)
    {
        var isHovered = new State<bool>(false);
        Ellipse editsMark = new Ellipse { Width = 7, Height = 7 }
            .Fill(Theme.Accent).Named("Has unsaved edits").ShownWhen(hasUnsavedEdits);
        Stack firstLine = Ui.Row(6,
            Ui.Text("").Weight(FontWeights.Medium).Shrinks().Watch(shown => shown.Text = title()),
            editsMark,
            Ui.Spacer(),
            Ui.Text("", 12, Theme.Faint).Margin(8, 0, 0, 0).Watch(shown => shown.Text = note()));
        TextBlock secondLine = Ui.Text("", 12.5, Theme.Soft).Watch(shown =>
        {
            shown.Text = details();
            shown.Visibility = shown.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        Stack lines = Ui.Column(3, firstLine, secondLine).Align(vertical: VerticalAlignment.Center);
        Border row = Ui.Box(lines, 8).Padding(10, 0).Sized(height: 50)
            .TrackHover(isHovered)
            .Watch(shown => shown.Background(BackgroundFor(isSelected(), isHovered.Value)));
        Child = Buttons.Plain(row, action)
            .Watch(button => button.Named(isSelected() ? $"{title()}, selected" : title()));
    }

    private static ThemeColor BackgroundFor(bool isSelected, bool isHovered)
    {
        if (isSelected)
        {
            return Theme.Selected;
        }
        return isHovered ? Theme.Hover : Theme.Clear;
    }
}

// MARK: One skill

/// <summary>Shows a skill with its formatting, or the fields of it while the user edits it.</summary>
file sealed class SkillPage : View
{
    public SkillPage()
    {
        Dynamic buttons = Dynamic.Show(
            () => Browser.IsEditing, isEditing => isEditing ? MakeEditingButtons() : MakeReadingButtons());
        Child = Ui.Column(0,
            new SkillTopBar(() => Skill.ShortName, buttons),
            Ui.HorizontalLine(),
            Dynamic.Show(FindContent, content => content.IsEditing ? MakeForm() : MakeReader()).Grows());
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    /// <summary>The page is only on screen while a skill is chosen.</summary>
    private static Skill Skill => Browser.SelectedSkill!;

    private static (bool IsEditing, string? Id) FindContent()
    {
        if (Browser.IsEditing)
        {
            // Another file gets a new form, or undo would bring back the text of another skill. The id of
            // the skill can change while the user types, because agents can report another name later.
            return (true, SkillBrowser.FileKeyOf(Skill));
        }
        // Another skill starts at its top.
        return (false, Skill.Id);
    }

    private static Stack MakeEditingButtons()
    {
        return Ui.Row(10,
            Buttons.Main("Cancel", Cancel),
            Buttons.Main("Save", () => Browser.Save(), isPrimary: true)
                .EnabledWhen(() => Browser.SkillHasUnsavedEdits(Skill) && Browser.Assistant?.IsWorking != true));
    }

    private static Stack MakeReadingButtons()
    {
        return Ui.Row(10,
            Menus.MenuButton("More", Ui.Icon("ellipsis", 14), () => SkillMenu.ItemsFor(Skill), alignsRight: true)
                .Tip("More"),
            Buttons.Main("Edit", Browser.StartEditing).ShownWhen(() => Browser.Document is not null),
            Buttons.Main("Use", () => App.Model.StartMessage(Skill), isPrimary: true)
                .Tip(() => $"Start a message with {Skill.TypedText}"));
    }

    // MARK: Reading

    private static ScrollViewer MakeReader()
    {
        TextBlock details = Ui.Paragraph(Skill.Details, color: Theme.Soft).Selectable().Watch(shown =>
        {
            shown.Text = Skill.Details;
            shown.Visibility = shown.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        Dynamic instructions = Dynamic.Show(
            () => (HasDocument: Browser.Document is not null, Browser.ReadProblem),
            shown => MakeInstructions(shown.HasDocument, shown.ReadProblem));

        // As wide as the page, but not wider than a chat, and always at the left.
        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = Layout.ColumnWidth });
        column.Children.Add(Ui.Column(20, details, MakeFacts(), Ui.HorizontalLine(), instructions));
        return Ui.Scroll(Ui.Box(column).Padding(Layout.SidePanelMargin, 22, Layout.SidePanelMargin, 48));
    }

    private static UIElement? MakeInstructions(bool hasDocument, string? readProblem)
    {
        if (hasDocument)
        {
            return new MarkdownText(() => Browser.Document?.Text.Instructions ?? "");
        }
        return readProblem is null ? null : Ui.Paragraph(readProblem, color: Theme.Soft);
    }

    private static Stack MakeFacts()
    {
        TextBlock path = Ui.CodeText("", 12, Theme.Soft).Selectable().Watch(shown =>
        {
            shown.Text = Skill.File is { } file ? SkillPaths.Shorten(file) : "";
            shown.Visibility = Skill.File is null ? Visibility.Collapsed : Visibility.Visible;
        });
        path.TextWrapping = TextWrapping.Wrap;
        TextBlock usage = Ui.Paragraph("", 12.5, Theme.Soft).Watch(shown =>
        {
            string agents = Skill.File is null ? Skill.Harness.Name() : "any agent";
            shown.Text = $"Type {Skill.TypedText} in a message to use it with {agents}.";
        });
        return Ui.Column(6, path, usage);
    }

    // MARK: Editing

    private static Stack MakeForm()
    {
        var text = new Bound<SkillText>(() => Browser.Document?.Text ?? new SkillText(), Browser.Edit);
        FrameworkElement warning = NoteBar.Make(() => FindWarning() ?? "")
            .ShownWhen(() => Browser.SaveProblem is null && FindWarning() is not null);
        return Ui.Column(0, NoteBar.MakeForSaveProblem(), warning, new SkillEditor(text, CanChangeName()).Grows());
    }

    private static bool CanChangeName()
    {
        bool isOwn = Skill.Origin is SkillOrigin.Personal or SkillOrigin.Project;
        string? fileName = Path.GetFileName(Skill.File);
        return isOwn && string.Equals(fileName, "SKILL.md", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null when the file is the user's own.</summary>
    private static string? FindWarning() => Skill.Origin switch
    {
        SkillOrigin.Account => "This skill comes from claude.ai. Claude Code can replace your edits when it syncs. "
            + "Duplicate it to keep your own version.",
        SkillOrigin.Plugin => "This skill is part of a plugin. An update of the plugin can replace your edits. "
            + "Duplicate it to keep your own version.",
        _ => null
    };

    private static void Cancel()
    {
        if (!Browser.SkillHasUnsavedEdits(Skill))
        {
            Browser.StopEditing();
            return;
        }
        App.Overlays.Question = new Question
        {
            Title = "Discard your edits?",
            Message = $"The skill \"{Skill.ShortName}\" goes back to how it was.",
            ConfirmTitle = "Discard",
            IsDestructive = true,
            OnConfirm = _ => Browser.StopEditing()
        };
    }
}

/// <summary>The form for a skill that does not exist yet.</summary>
file sealed class NewSkillPage : View
{
    public NewSkillPage()
    {
        Stack buttons = Ui.Row(10,
            Buttons.Main("Cancel", Cancel),
            Buttons.Main("Create", () => Browser.Save(), isPrimary: true)
                .EnabledWhen(() => Browser.Assistant?.IsWorking != true));
        var text = new Bound<SkillText>(() => Browser.NewSkill?.Text ?? new SkillText(), Browser.Edit);
        Child = Ui.Column(0,
            new SkillTopBar(FindTitle, buttons),
            Ui.HorizontalLine(),
            NoteBar.MakeForSaveProblem(),
            // Each new skill has its own assistant. A copy of another skill then starts with its own undo steps.
            Dynamic.Show(() => Browser.NewSkill?.Assistant, _ => new SkillEditor(text, canChangeName: true)).Grows());
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    private static string FindTitle()
    {
        return Browser.NewSkill?.Source is { } source ? $"Copy of {source.ShortName}" : "New skill";
    }

    private static void Cancel()
    {
        if (Browser.NewSkill?.HasEdits != true)
        {
            Browser.DiscardNewSkill();
            return;
        }
        App.Overlays.Question = new Question
        {
            Title = "Discard this skill?",
            Message = "It was not created yet, so what you typed will be gone.",
            ConfirmTitle = "Discard",
            IsDestructive = true,
            OnConfirm = _ => Browser.DiscardNewSkill()
        };
    }
}

file sealed class SkillTopBar : View
{
    public SkillTopBar(Func<string> title, UIElement buttons)
    {
        // A long name gets shorter, not the buttons.
        MiddleTrimmedText titleText = new MiddleTrimmedText(title, 14.5).IgnoringClicks();
        TextElement.SetFontWeight(titleText, FontWeights.SemiBold);
        Child = new TopBar(Ui.Row(22, titleText.Grows(), buttons), Layout.SidePanelMargin, 14);
    }
}

/// <summary>What the user can do with a skill, for the button on its page and for a right-click in the list.</summary>
file static class SkillMenu
{
    private static SkillBrowser Browser => App.Model.SkillBrowser;

    public static List<MenuItem> ItemsFor(Skill skill)
    {
        List<MenuItem> items = [new MenuItem("Use in a message", () => App.Model.StartMessage(skill))];
        if (skill.File is { } file)
        {
            items.Add(new MenuItem("Duplicate...", () => Duplicate(skill)));
            items.Add(new MenuItem("Show in File Explorer", () => App.Model.ShowInExplorer(file)));
        }
        items.Add(MenuItem.Line());
        if (Browser.DeletionOf(skill) is { } deletion)
        {
            items.Add(new MenuItem("Delete...", () => AskToDelete(skill, deletion)) { IsDestructive = true });
        }
        else
        {
            items.Add(new MenuItem { Title = "Delete...", Details = ReasonToKeep(skill), IsEnabled = false });
        }
        return items;
    }

    private static string ReasonToKeep(Skill skill) => skill.Origin switch
    {
        SkillOrigin.Account => "Remove it on claude.ai",
        SkillOrigin.Plugin => "Belongs to a plugin",
        _ => "Its place is not known"
    };

    private static void Duplicate(Skill skill)
    {
        if (Browser.NewSkill?.HasEdits != true)
        {
            StartCopy(skill);
            return;
        }
        App.Overlays.Question = new Question
        {
            Title = "Discard your new skill?",
            Message = "You have not created it yet, and the copy would replace it.",
            ConfirmTitle = "Discard",
            IsDestructive = true,
            OnConfirm = _ => StartCopy(skill)
        };
    }

    private static void StartCopy(Skill skill)
    {
        try
        {
            Browser.StartCopy(skill);
        }
        catch (CrosscodeError error)
        {
            App.Model.ErrorMessage = error.Message;
        }
    }

    private static void AskToDelete(Skill skill, SkillStorageDeletion deletion)
    {
        App.Overlays.Question = new Question
        {
            Title = $"Delete \"{skill.ShortName}\"?",
            Message = ExplainDeletion(skill, deletion),
            ConfirmTitle = "Delete",
            IsDestructive = true,
            OnConfirm = _ => Delete(skill)
        };
    }

    private static string ExplainDeletion(Skill skill, SkillStorageDeletion deletion)
    {
        List<string> sentences = [];
        if (deletion.IsLink)
        {
            sentences.Add("This removes the link to the skill. The skill itself stays where it is.");
        }
        else if (deletion.OtherFileCount == 0)
        {
            sentences.Add("The skill goes to the Recycle Bin.");
        }
        else
        {
            string files = deletion.OtherFileCount == 1 ? "1 other file" : $"{deletion.OtherFileCount} other files";
            sentences.Add($"The skill goes to the Recycle Bin, with {files} in its folder.");
        }

        List<HarnessKind> otherAgents = Browser.OtherAgentsWith(skill);
        if (Browser.IsShared(skill))
        {
            sentences.Add("No agent will have it any more.");
        }
        else if (!deletion.IsLink && otherAgents.Count > 0)
        {
            string names = string.Join(" and ", otherAgents.Select(agent => agent.Name()));
            sentences.Add($"{names} will not have it any more either.");
        }
        return string.Join(" ", sentences);
    }

    private static void Delete(Skill skill)
    {
        try
        {
            Browser.Delete(skill);
        }
        catch (Exception error) when (error is CrosscodeError or IOException or UnauthorizedAccessException)
        {
            App.Model.ErrorMessage = $"Crosscode could not delete the skill. {error.Message}";
        }
    }
}

/// <summary>A message above the text, with buttons when there is something to choose.</summary>
file static class NoteBar
{
    private static SkillBrowser Browser => App.Model.SkillBrowser;

    public static Grid Make(Func<string> text, params UIElement[] buttons)
    {
        Stack row = Ui.Row(10,
            Ui.Paragraph("", 13).Margin(0, 0, 12, 0).Grows().Watch(shown => shown.Text = text()));
        foreach (UIElement button in buttons)
        {
            row.Children.Add(button);
        }
        return Ui.Layers(
            Ui.Box(row).Background(Theme.Note).Padding(Layout.SidePanelMargin, 9, 14, 9),
            Ui.HorizontalLine(Theme.NoteLine).Align(vertical: VerticalAlignment.Bottom));
    }

    /// <summary>Says why saving did not work. Takes no space when all is well.</summary>
    public static Dynamic MakeForSaveProblem()
    {
        return Dynamic.Show(() => Browser.SaveProblem, UIElement? (problem) => problem switch
        {
            SkillBrowserSaveProblem.Message message => Make(() => message.Text),
            SkillBrowserSaveProblem.OtherVersion => Make(
                () => "Something else changed this skill while you were editing it.",
                Buttons.Main("Discard my edits", Browser.StopEditing),
                Buttons.Main("Save my version", () => Browser.Save(replacesOtherVersion: true))),
            _ => null
        });
    }
}

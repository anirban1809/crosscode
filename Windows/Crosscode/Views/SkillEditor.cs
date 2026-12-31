namespace Crosscode;

/// <summary>The fields and the instructions of a skill, for a new one and for one that has a file already.</summary>
public sealed class SkillEditor : View
{
    private const double LabelWidth = 88;
    /// <summary>The space in a field above its first line. A label next to it starts at the same height.</summary>
    private const double SpaceAboveFirstLine = 11;

    private readonly Bound<SkillText> text;
    /// <summary>
    /// Plugins and accounts choose the names of their own skills, and a command is named after its file.
    /// </summary>
    private readonly bool canChangeName;
    private readonly bool isNew = Browser.IsShowingNewSkill;
    private readonly State<bool> isShowingWholeFile = new(false);

    public SkillEditor(Bound<SkillText> text, bool canChangeName)
    {
        this.text = text;
        this.canChangeName = canChangeName;
        Child = Ui.Column(0,
            // Comes first, because the agent reads the project for a skill that is only for that one.
            isNew ? MakePlaceRow() : null,
            Dynamic.Show(() => Browser.Assistant, MakeAssistantBox),
            MakeForm().Grows());
    }

    private static SkillBrowser Browser => App.Model.SkillBrowser;

    /// <summary>What the user types now would be gone when the agent is done.</summary>
    private static bool IsAgentWorking => Browser.Assistant?.IsWorking == true;

    private static int ResultCount => Browser.Assistant?.ResultCount ?? 0;

    private UIElement? MakeAssistantBox(SkillAssistant? assistant)
    {
        if (assistant is null)
        {
            return null;
        }
        return Ui.Column(0, new SkillAssistantBox(assistant, canChangeName), Ui.HorizontalLine());
    }

    private Stack MakeForm()
    {
        // The text itself stays enabled, so that the user can scroll through it while the agent works.
        Stack fields = Ui.Column(0, MakeFields(), Ui.HorizontalLine())
            .ShownWhen(() => !isShowingWholeFile.Value)
            .EnabledWhen(() => !IsAgentWorking);
        FrameworkElement instructionsBar = MakeInstructionsBar().EnabledWhen(() => !IsAgentWorking);
        // The steps to undo are about the text from before the agent changed it, so each result gets a new editor.
        Dynamic editor = Dynamic.Show(
            () => (IsWholeFile: isShowingWholeFile.Value, ResultCount),
            shown => shown.IsWholeFile ? MakeWholeFileEditor() : MakeInstructionsEditor(shown.ResultCount));
        return Ui.Column(0, fields, instructionsBar, editor.Grows())
            .Watch(form => form.Opacity = IsAgentWorking ? 0.5 : 1);
    }

    private PlainTextEditor MakeWholeFileEditor()
    {
        var wholeFile = new Bound<string>(
            () => text.Value.WholeFile,
            newText => text.Value = text.Value with { WholeFile = newText });
        return new PlainTextEditor(
            "Text of the whole file", KeepingTypedText(wholeFile), () => AppSettings.CodeTextSize,
            isEditable: () => !IsAgentWorking);
    }

    private PlainTextEditor MakeInstructionsEditor(int resultCount)
    {
        var instructions = new Bound<string>(
            () => text.Value.Instructions,
            newText => text.Value = text.Value with { Instructions = newText });
        return new PlainTextEditor(
            "Instructions", KeepingTypedText(instructions), () => AppSettings.CodeTextSize,
            takesKeyboard: !isNew && resultCount == 0, isEditable: () => !IsAgentWorking);
    }

    /// <summary>
    /// A skill stores some text in another way than it was typed, such as with other line endings.
    /// Showing the stored text while the user types would move the cursor, so this gives back what
    /// was typed until something else changes the text.
    /// </summary>
    private static Bound<string> KeepingTypedText(Bound<string> storedText)
    {
        // Null until the user types.
        string? typedText = null;
        string? storedTextAfterTyping = null;
        return new Bound<string>(
            () =>
            {
                string currentText = storedText.Value;
                bool isStillTypedText = typedText is not null && currentText == storedTextAfterTyping;
                return isStillTypedText ? typedText! : currentText;
            },
            newText =>
            {
                storedText.Value = newText;
                typedText = newText;
                storedTextAfterTyping = storedText.Value;
            });
    }

    // MARK: Fields

    private Border MakeFields()
    {
        var details = new Bound<string>(
            () => text.Value.Details,
            newText => text.Value = text.Value with { Details = newText });
        FrameworkElement detailsField = Inputs.Field(
            "Description", "What it does, and when to use it", KeepingTypedText(details), maxLines: 4);
        DataObject.AddPastingHandler(detailsField, JoinPastedLines);

        Stack fields = Ui.Column(12);
        if (canChangeName)
        {
            fields.Children.Add(MakeNameRow());
            fields.Children.Add(MakeNameHint());
        }
        fields.Children.Add(MakeRow("Description", detailsField.Grows(), hasManyLines: true));
        return Ui.Box(fields).Padding(Layout.SidePanelMargin, 18);
    }

    private Stack MakeNameRow()
    {
        var name = new Bound<string>(
            () => text.Value.Name,
            newText => text.Value = text.Value with { Name = newText });
        return MakeRow("Name", Inputs.Field("Name", "release-notes", KeepingTypedText(name)).Grows());
    }

    private static Stack MakeRow(string label, FrameworkElement content, bool hasManyLines = false)
    {
        TextBlock labelText = Ui.Text(label).Weight(FontWeights.Medium).Sized(width: LabelWidth);
        if (hasManyLines)
        {
            labelText.Align(vertical: VerticalAlignment.Top).Margin(0, SpaceAboveFirstLine, 0, 0);
        }
        return Ui.Row(0, labelText, content);
    }

    /// <summary>
    /// A description is one paragraph. Without this, WPF would only paste the first line of a longer text.
    /// </summary>
    private static void JoinPastedLines(object sender, DataObjectPastingEventArgs pasting)
    {
        if (pasting.SourceDataObject.GetData(DataFormats.UnicodeText) is not string pastedText)
        {
            return;
        }
        string[] lines = pastedText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        pasting.DataObject = new DataObject(DataFormats.UnicodeText, string.Join(" ", lines));
    }

    /// <summary>Shows what the name turns into, because agents only accept some characters.</summary>
    private TextBlock MakeNameHint()
    {
        return Ui.Text("", 12.5, Theme.Soft)
            .Margin(LabelWidth, -5, 0, 0)
            .Watch(hint =>
            {
                string cleanName = SkillText.CleanName(text.Value.Name);
                hint.Text = $"Type /{cleanName} in a message to use it.";
                hint.Visibility = cleanName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            });
    }

    // MARK: Place

    private static Border MakePlaceRow()
    {
        Stack label = Menus.Label(() => null, () => PlaceName(Browser.NewSkill?.Origin ?? SkillOrigin.Personal));
        Button placeMenu = Menus.MenuButton(
            "Available in", label, () => [MakePlaceItem(SkillOrigin.Personal), MakePlaceItem(SkillOrigin.Project)],
            width: 320, hasBorder: true);
        return Ui.Box(MakeRow("Available in", placeMenu))
            .Padding(Layout.SidePanelMargin, 16, Layout.SidePanelMargin, 0)
            .EnabledWhen(() => !IsAgentWorking);
    }

    private static string PlaceName(SkillOrigin origin)
    {
        return origin == SkillOrigin.Project ? "This project" : "All projects";
    }

    private static MenuItem MakePlaceItem(SkillOrigin origin)
    {
        bool isPossible = origin == SkillOrigin.Personal || Browser.HasProject;
        string details = "Open the skills from a project first";
        if (isPossible)
        {
            details = SkillPaths.Shorten(Browser.FolderForNewSkill(origin));
        }
        return new MenuItem(PlaceName(origin), () => Browser.ChooseOrigin(origin))
        {
            Details = details,
            IsChosen = origin == Browser.NewSkill?.Origin,
            IsEnabled = isPossible
        };
    }

    // MARK: Instructions

    private Border MakeInstructionsBar()
    {
        TextBlock title = Ui.Text("").Weight(FontWeights.Medium)
            .Watch(shown => shown.Text = isShowingWholeFile.Value ? "Whole file" : "Instructions");
        TextBlock hint = Ui.Text("What the agent has to do, step by step", 12.5, Theme.Faint).Shrinks()
            .ShownWhen(() => isNew && !isShowingWholeFile.Value);
        var buttonTitle = new TextBlock();
        Button button = Buttons.Quiet(buttonTitle, () => isShowingWholeFile.Value = !isShowingWholeFile.Value)
            .Tip("The file can also have settings that have no field here")
            .Watch(shown =>
            {
                buttonTitle.Text = isShowingWholeFile.Value ? "Show fields" : "Edit whole file";
                shown.Named(buttonTitle.Text);
            });
        return Ui.Box(Ui.Row(12, title, hint, Ui.Spacer(), button))
            .Padding(Layout.SidePanelMargin, 8, 14, 0);
    }
}

internal static class SkillPaths
{
    /// <summary>Example: "C:\Users\sam\.agents\skills" becomes "~\.agents\skills".</summary>
    public static string Shorten(string path)
    {
        string homeFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string start = homeFolder + Path.DirectorySeparatorChar;
        bool isInHomeFolder = path.StartsWith(start, StringComparison.OrdinalIgnoreCase);
        return isInHomeFolder ? "~" + path[homeFolder.Length..] : path;
    }
}

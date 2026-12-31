using System.Windows.Documents;

namespace Crosscode;

/// <summary>
/// The changes that are not committed yet, with the reasons for them when the
/// session works step by step.
/// </summary>
public sealed class ChangesPanel : View
{
    private static AppModel Model => App.Model;

    private readonly Func<ChatSession> session;
    private readonly Guid sessionId;
    /// <summary>The parts of files that show all of their lines.</summary>
    private readonly State<ValueList<string>> openHunkIds = new([]);

    public ChangesPanel(Func<ChatSession> session)
    {
        this.session = session;
        sessionId = session().Id;
        Dynamic content = Dynamic.Show(() => Model.Files.IsEmpty, isEmpty => isEmpty ? MakeEmptyNote() : MakeContent());
        // No green glow here, because green means "added" in this panel.
        Child = Ui.Box(Ui.Column(0, MakeHeader(), Ui.HorizontalLine(), content.Grows())).Background(Theme.Window);
    }

    private bool IsWorking() => Model.IsWorking(sessionId);

    /// <summary>The step waiting for review, if there is one.</summary>
    private Step? StepInReview()
    {
        if (session().ActivePlan is not { CurrentStepIndex: { } stepIndex } plan)
        {
            return null;
        }
        Step step = plan.Steps[stepIndex];
        return step.Status == StepStatus.Review ? step : null;
    }

    private TopBar MakeHeader()
    {
        Stack titles = Ui.Row(12,
            Ui.Text("Changes", 14.5).Weight(FontWeights.SemiBold),
            new ChangeCounts(() => ChangedFilesList.From(Model.Files)));
        Button closeButton = Buttons.Quiet(Ui.Icon("xmark", 13, 1.8), () => Model.HideChanges())
            .Named("Close the changes").Tip("Close");
        // Lets a drag that starts on the text move the window.
        Stack content = Ui.Row(12, titles.IgnoringClicks(), Ui.Spacer(), closeButton);
        return new TopBar(content, Layout.SidePanelMargin, 14);
    }

    private TextBlock MakeEmptyNote()
    {
        TextBlock note = Ui.Paragraph("", 13.5, Theme.Soft)
            .Align(HorizontalAlignment.Center, VerticalAlignment.Center).Margin(Layout.SidePanelMargin, 0);
        note.TextAlignment = TextAlignment.Center;
        return note.Watch(text => text.Text = IsWorking()
            ? "Changes show up here when the agent is done."
            : "Nothing to review. New changes show up here.");
    }

    private Stack MakeContent()
    {
        var list = new LazyList<ChangesRow>(MakeRow);
        list.Shows(() => (Model.Files, Step: StepInReview(), OpenHunks: openHunkIds.Value), shown =>
            list.Show(MakeRows(shown.Files, shown.Step, shown.OpenHunks)));
        return Ui.Column(0, list.Grows(), Ui.HorizontalLine(), MakeFooter());
    }

    // MARK: Rows

    private static List<ChangesRow> MakeRows(ValueList<FileDiff> files, Step? step, ValueList<string> openHunkIds)
    {
        ValueMap<string, HunkNotes> notes = step is null
            ? ValueMap<string, HunkNotes>.Empty
            : NoteMatcher.Match(step, files);
        List<ChangesRow> rows = [];
        foreach (FileDiff file in files)
        {
            rows.Add(new ChangesRow.File(file));
            foreach (Hunk hunk in file.Hunks)
            {
                AddRows(rows, file, hunk, openHunkIds.Contains(hunk.Id));
                if (notes.TryGetValue(hunk.Id, out HunkNotes? hunkNotes))
                {
                    rows.Add(new ChangesRow.Notes(hunk.Id, hunkNotes));
                }
                rows.Add(new ChangesRow.Line(hunk.Id));
            }
        }
        if (step is not null)
        {
            rows.Add(new ChangesRow.SecondOpinion());
        }
        return rows;
    }

    private static void AddRows(List<ChangesRow> rows, FileDiff file, Hunk hunk, bool showsAllLines)
    {
        int shownCount = showsAllLines ? hunk.Lines.Count : Math.Min(hunk.Lines.Count, HunkView.MaxLines);
        rows.Add(new ChangesRow.Space(hunk.Id, IsAbove: true));
        for (int i = 0; i < shownCount; i++)
        {
            rows.Add(new ChangesRow.Code(hunk.Id, file.Path, hunk.Lines[i]));
        }
        if (shownCount < hunk.Lines.Count)
        {
            rows.Add(new ChangesRow.MoreLines(hunk.Id, hunk.Lines.Count));
        }
        rows.Add(new ChangesRow.Space(hunk.Id, IsAbove: false));
    }

    private UIElement MakeRow(ChangesRow row)
    {
        return row switch
        {
            ChangesRow.File file => new FileHeader(file.Diff),
            ChangesRow.Space => new Border { Height = HunkView.VerticalMargin },
            ChangesRow.Code code => new CodeRow(code.DiffLine, code.FileName),
            ChangesRow.MoreLines more => HunkView.MakeMoreLinesLink(
                more.LineCount, () => openHunkIds.Value = openHunkIds.Value.Adding(more.HunkId)),
            ChangesRow.Notes notes => new HunkNotesView(sessionId, notes.HunkNotes),
            ChangesRow.Line => Ui.HorizontalLine(),
            ChangesRow.SecondOpinion => Ui.Box(MakeSecondOpinion())
                .Padding(Layout.SidePanelMargin, Layout.SidePanelMargin),
            _ => throw new InvalidOperationException("There is no other kind of row.")
        };
    }

    private Dynamic MakeSecondOpinion()
    {
        return Dynamic.Show(FindReviewers, reviewers =>
        {
            if (reviewers.Earlier is not null)
            {
                return Ui.Text($"Checked by {reviewers.Earlier}.", 13, Theme.Soft);
            }
            if (reviewers.Next is not null)
            {
                return Buttons.TextLink(
                    $"Get a second opinion from {reviewers.Next}", () => Model.AskForSecondOpinion(sessionId), 13);
            }
            return null;
        });
    }

    /// <summary>The names of the agent that has checked this step, and of the one that could do it.</summary>
    private (string? Earlier, string? Next) FindReviewers()
    {
        string? earlierReviewer = StepInReview()?.ReviewedBy;
        bool canAsk = earlierReviewer is null && !IsWorking();
        string? nextReviewer = canAsk ? Model.ReviewerFor(session())?.Kind.Name() : null;
        return (earlierReviewer, nextReviewer);
    }

    // MARK: Buttons

    private Stack MakeFooter()
    {
        Button discardButton = Buttons.Main("Discard", AskToDiscard);
        Button folderButton = Buttons.Main("Open folder", OpenFolder).ShownWhen(() => session().Workspace is not null);
        Dynamic mainButton = Dynamic.Show(FindMainAction, action =>
            Buttons.Main(action.Title, action.IsForStep
                ? () => Model.AcceptStep(sessionId)
                : () => Model.CommitChanges(sessionId), isPrimary: true));
        return Ui.Row(10, discardButton, folderButton, Ui.Spacer(), mainButton)
            .Sized(height: 74)
            .Margin(Layout.SidePanelMargin, 0)
            .EnabledWhen(() => !IsWorking());
    }

    private (string Title, bool IsForStep) FindMainAction()
    {
        if (StepInReview() is not null)
        {
            return ("Accept step", true);
        }
        return (Model.IsInProjectFolder(session()) ? "Keep changes" : "Commit", false);
    }

    private void OpenFolder()
    {
        if (session().Workspace is { } workspace)
        {
            Model.ShowInExplorer(workspace);
        }
    }

    private void AskToDiscard()
    {
        App.Overlays.Question = new Question
        {
            Title = "Discard these changes?",
            Message = DiscardExplanation(),
            ConfirmTitle = "Discard",
            IsDestructive = true,
            OnConfirm = _ => Model.DiscardChanges(sessionId)
        };
    }

    private string DiscardExplanation()
    {
        if (Model.IsInProjectFolder(session()))
        {
            return "This puts your project folder back to how it was before these changes. "
                + "Edits you made there yourself since then are lost too.";
        }
        return "This deletes everything in this session that is not committed. Your project folder is not touched.";
    }
}

/// <summary>One row of the list. The ids make each row different from all others.</summary>
internal abstract record ChangesRow
{
    public sealed record File(FileDiff Diff) : ChangesRow;
    /// <summary>The space above or below the lines of code.</summary>
    public sealed record Space(string HunkId, bool IsAbove) : ChangesRow;
    public sealed record Code(string HunkId, string FileName, DiffLine DiffLine) : ChangesRow;
    /// <summary>The link that shows all lines of a long part.</summary>
    public sealed record MoreLines(string HunkId, int LineCount) : ChangesRow;
    public sealed record Notes(string HunkId, HunkNotes HunkNotes) : ChangesRow;
    public sealed record Line(string HunkId) : ChangesRow;
    public sealed record SecondOpinion : ChangesRow;
}

public sealed class FileHeader : View
{
    public FileHeader(FileDiff file)
    {
        const double textSize = 12.5;
        var path = new MiddleTrimmedText(() => file.Path, textSize);
        var pathText = (TextBlock)path.Child;
        pathText.UsingCodeFont().Weight(FontWeights.Medium).Selectable();

        Stack row = Ui.Row(10,
            path.Shrinks(),
            new ChangeCounts(() => [new ChangedFile(file)]),
            file.IsBinary
                ? Ui.CodeText("Not a text file", textSize, Theme.Soft).Weight(FontWeights.Medium)
                : null)
            .Margin(Layout.SidePanelMargin, 0);
        Child = Ui.Layers(
            Ui.Box(row).Background(Theme.CodeBlock),
            Ui.HorizontalLine().Align(vertical: VerticalAlignment.Bottom)).Sized(height: 46);
    }
}

/// <summary>One changed part of a file. ChangesPanel shows the same rows in its own list.</summary>
public sealed class HunkView : View
{
    /// <summary>Drawing thousands of lines at once would make the window freeze.</summary>
    internal const int MaxLines = 300;
    internal const double VerticalMargin = 12;

    public HunkView(string fileName, Hunk hunk)
    {
        Stack rows = Ui.Column(0);
        Child = Ui.Box(rows).Padding(0, VerticalMargin);
        AddLines(rows, fileName, hunk.Lines.Take(MaxLines));
        if (hunk.Lines.Count <= MaxLines)
        {
            return;
        }
        Button moreLines = null!;
        moreLines = MakeMoreLinesLink(hunk.Lines.Count, () =>
        {
            rows.Children.Remove(moreLines);
            AddLines(rows, fileName, hunk.Lines.Skip(MaxLines));
        });
        rows.Children.Add(moreLines);
    }

    private static void AddLines(Stack rows, string fileName, IEnumerable<DiffLine> lines)
    {
        foreach (DiffLine line in lines)
        {
            rows.Children.Add(new CodeRow(line, fileName));
        }
    }

    internal static Button MakeMoreLinesLink(int lineCount, Action action)
    {
        return Buttons.TextLink($"Show all {lineCount} lines", action, 13).Margin(Layout.SidePanelMargin, 8);
    }
}

/// <summary>One line of code with its number, and a sign when it was added or removed.</summary>
internal sealed class CodeRow : View
{
    private const double SignWidth = 24;
    private const double SpaceBetweenLines = 10;
    private const double NumberWidthPerTextSize = 3.6;

    public CodeRow(DiffLine line, string fileName)
    {
        TextBlock number = MakeText(line.Number.ToString(), Theme.LineNumber);
        number.HorizontalAlignment = HorizontalAlignment.Right;
        TextBlock sign = MakeText(SignOf(line.Kind), line.Kind == DiffLineKind.Removed ? Theme.Bad : Theme.Good);
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock code = MakeText("", Theme.Ink);
        code.TextWrapping = TextWrapping.Wrap;
        AddColoredText(code, line.Text, fileName);
        code.Selectable();

        // The number and the sign stay next to the first line when the code needs more than one.
        Border numberPlace = Ui.Box(number).Align(vertical: VerticalAlignment.Top);
        Border signPlace = Ui.Box(sign).Sized(width: SignWidth).Align(vertical: VerticalAlignment.Top);
        Border codePlace = Ui.Box(code);
        Stack row = Ui.Row(0, numberPlace, signPlace, codePlace.Grows());
        Child = Ui.Box(row).Padding(0, 0, 16, 0).Background(BackgroundOf(line.Kind));

        this.Watch(_ =>
        {
            double textSize = AppSettings.CodeTextSize;
            double rowHeight = textSize + SpaceBetweenLines;
            number.FontSize = textSize;
            sign.FontSize = textSize;
            code.FontSize = textSize;
            numberPlace.Width = textSize * NumberWidthPerTextSize;
            numberPlace.Height = rowHeight;
            signPlace.Height = rowHeight;
            codePlace.MinHeight = rowHeight;
        });
    }

    private static TextBlock MakeText(string text, ThemeColor color)
    {
        return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }
            .UsingCodeFont().Foreground(color);
    }

    private static void AddColoredText(TextBlock view, string text, string fileName)
    {
        foreach (SyntaxPiece piece in SyntaxColorer.Color(text, fileName))
        {
            var run = new Run(piece.Text);
            run.SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(piece.Color));
            view.Inlines.Add(run);
        }
    }

    private static string SignOf(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "-",
        _ => ""
    };

    private static ThemeColor BackgroundOf(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => Theme.AddedRow,
        DiffLineKind.Removed => Theme.RemovedRow,
        _ => Theme.Clear
    };
}

/// <summary>Why a change was made, and what a second agent thinks of it.</summary>
internal sealed class HunkNotesView : View
{
    private const double TextSize = 13;

    private readonly Guid sessionId;

    public HunkNotesView(Guid sessionId, HunkNotes notes)
    {
        this.sessionId = sessionId;
        bool isExplained = !notes.Explanations.IsEmpty;
        Stack parts = Ui.Column(16);
        foreach (Explanation explanation in notes.Explanations)
        {
            parts.Children.Add(MakeExplanation(explanation));
        }
        if (!isExplained)
        {
            parts.Children.Add(Ui.Row(6,
                MakeParagraph("The agent didn't explain this change.").Shrinks(),
                Buttons.TextLink("Ask why", () => App.Model.AskWhy(sessionId), TextSize).ShownWhen(CanAct)));
        }
        foreach (ReviewNote note in notes.ReviewNotes)
        {
            parts.Children.Add(Ui.HorizontalLine(isExplained ? Theme.NoteLine : Theme.Line));
            parts.Children.Add(MakeReviewNote(note));
        }
        Child = Ui.Box(parts)
            .Padding(Layout.SidePanelMargin, 20)
            .Background(isExplained ? Theme.Note : Theme.Clear);
    }

    private bool CanAct() => !App.Model.IsWorking(sessionId);

    private static TextBlock MakeParagraph(string text) => Ui.Paragraph(text, TextSize, Theme.Ink).Selectable();

    private static Stack MakeExplanation(Explanation explanation)
    {
        TextBlock? notChosen = null;
        if (explanation.NotChosen.Length > 0)
        {
            var label = new Run("Not chosen:");
            label.SetResourceReference(TextElement.ForegroundProperty, Theme.ResourceKey(Theme.Soft));
            notChosen = Ui.Paragraph("", TextSize, Theme.Ink).Margin(0, 3, 0, 0);
            notChosen.Inlines.Add(label);
            notChosen.Inlines.Add(new Run(" " + explanation.NotChosen));
            notChosen.Selectable();
        }
        return Ui.Column(6,
            MakeParagraph(explanation.Title).Weight(FontWeights.SemiBold), MakeParagraph(explanation.Why), notChosen);
    }

    private Stack MakeReviewNote(ReviewNote note)
    {
        Button fixLink = Buttons.TextLink("Fix this", () => App.Model.Send(
            $"Fix this in {note.File} near line {note.Line}: {note.Detail}", sessionId), TextSize);
        return Ui.Column(6,
            MakeParagraph($"Second opinion from {note.Reviewer}").Weight(FontWeights.SemiBold),
            MakeParagraph(note.Detail),
            fixLink.Margin(0, 3, 0, 0).ShownWhen(CanAct));
    }
}

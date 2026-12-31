using System.Globalization;

namespace Crosscode;

/// <summary>What an agent said when it was asked for its skills.</summary>
public abstract record SkillBrowserAnswer
{
    public sealed record Found(ValueList<Skill> Skills) : SkillBrowserAnswer;
    public sealed record Failed(string Message) : SkillBrowserAnswer;
}

public abstract record SkillBrowserSaveProblem
{
    /// <summary>Another app changed the file. The user has to choose which version to keep.</summary>
    public sealed record OtherVersion : SkillBrowserSaveProblem;
    public sealed record Message(string Text) : SkillBrowserSaveProblem;
}

/// <summary>Where the user was when they opened the page.</summary>
public sealed record SkillBrowserSurroundings
{
    /// <summary>Where the agents would work. The project there can have skills of its own.</summary>
    public string Folder { get; init; } = "";
    public bool HasProject { get; init; }
    /// <summary>The variables of the environment that the user chose. Agents can need them to sign in.</summary>
    public ValueMap<string, string> Variables { get; init; } = ValueMap<string, string>.Empty;
}

/// <summary>A skill that has no file yet. It will be for all agents.</summary>
/// <param name="Origin">Personal or project.</param>
/// <param name="Source">The skill that this one is a copy of.</param>
public sealed record SkillBrowserNewSkill(SkillOrigin Origin, SkillText Text, Skill? Source = null)
{
    // A changed copy of this record keeps both of these.
    private readonly SkillText startText = Text;
    public SkillAssistant Assistant { get; } = new();

    public bool HasEdits => Text != startText;
}

/// <summary>
/// What the Skills page shows and does: the skills of each agent, the chosen one, and edits that are not saved yet.
/// </summary>
public sealed class SkillBrowser : Observable
{
    /// <summary>
    /// The files that the user is editing, by their file key. They stay here when the user looks at
    /// another skill or page, so nothing that was typed gets lost.
    /// </summary>
    private readonly ObservableMap<string, SkillDocument> editedDocuments = new();
    /// <summary>The agents that help with these edits, by the same key.</summary>
    private readonly ObservableMap<string, SkillAssistant> assistants = new();
    private readonly ObservableMap<HarnessKind, ValueList<Skill>> ownSkills = new();
    /// <summary>The file keys of the shared skills.</summary>
    private HashSet<string> sharedFiles = [];
    private readonly SkillWriter writer = new();
    private SkillBrowserSurroundings surroundings = new();
    private bool isShowingSamples;

    /// <summary>An agent that is not in here is still being asked.</summary>
    public ObservableMap<HarnessKind, SkillBrowserAnswer> Answers { get; } = new();

    public Skill? SelectedSkill { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Why the file of the chosen skill can't be shown.</summary>
    public string? ReadProblem { get => Get(field); private set => Set(ref field, value); }

    public SkillBrowserSaveProblem? SaveProblem { get => Get(field); private set => Set(ref field, value); }

    /// <summary>The file of the chosen skill, as it is on disk.</summary>
    private SkillDocument? SavedDocument { get => Get(field); set => Set(ref field, value); }

    /// <summary>The agent that the user chose to write skills. Null means the one from the Settings page.</summary>
    public AgentChoice? WritingAgent { get => Get(field); set => Set(ref field, value); }

    /// <summary>Stays here too when the user looks at something else.</summary>
    public SkillBrowserNewSkill? NewSkill { get => Get(field); private set => Set(ref field, value); }

    public bool IsShowingNewSkill { get => Get(field); private set => Set(ref field, value); }

    /// <summary>The agents that have skills.</summary>
    public ValueList<HarnessKind> Kinds { get => Get(field); private set => Set(ref field, value); } = [];

    public bool HasProject => surroundings.HasProject;

    private SkillStorage Storage
    {
        get
        {
            // The page can be used before it knows a folder, and the home folder has no skills of a project.
            string homeFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new SkillStorage(surroundings.Folder.Length == 0 ? homeFolder : surroundings.Folder);
        }
    }

    /// <summary>
    /// The same text for the same file, however an agent writes its path. Windows does not care about
    /// upper and lower case in it. Null when the file is not known.
    /// </summary>
    public static string? FileKeyOf(Skill skill) => SkillStorage.RealFileOf(skill)?.ToUpperInvariant();

    // MARK: Finding skills

    /// <summary>Asks all agents at the same time, and shows each answer as soon as it is there.</summary>
    public async Task Load(IReadOnlyList<HarnessKind> kinds, SkillBrowserSurroundings newSurroundings)
    {
        // In the same folder, the skills are most likely still the same. Showing them while
        // the agents answer looks calmer than an empty list.
        if (newSurroundings.Folder != surroundings.Folder)
        {
            foreach (HarnessKind kind in Answers.Keys)
            {
                Answers[kind] = null;
            }
            FindSharedSkills();
        }
        Kinds = kinds.ToValueList();
        surroundings = newSurroundings;
        await Reload();
        ChooseFirstSkill();
    }

    private async Task Reload()
    {
        if (isShowingSamples)
        {
            return;
        }
        await Task.WhenAll(Kinds.Select(Reload));
        ShowNewVersionOfSelectedSkill();
    }

    private async Task Reload(HarnessKind kind)
    {
        string askedFolder = surroundings.Folder;
        SkillBrowserAnswer answer;
        try
        {
            // For some agents this reads many files, which must not hold up the window.
            answer = new SkillBrowserAnswer.Found(await Task.Run(() => SkillFinder.Find(kind, askedFolder)));
        }
        catch (Exception error)
        {
            answer = new SkillBrowserAnswer.Failed(error.Message);
        }
        // The user can open the page for another project while the agent answers.
        if (askedFolder == surroundings.Folder)
        {
            Answers[kind] = answer;
            FindSharedSkills();
        }
    }

    /// <summary>For screenshots, which must not show the user's own skills.</summary>
    public void ShowSamples(IReadOnlyList<Skill> skills, IReadOnlyList<HarnessKind> kinds)
    {
        isShowingSamples = true;
        surroundings = surroundings with { HasProject = true };
        Kinds = kinds.ToValueList();
        foreach (HarnessKind kind in kinds)
        {
            ValueList<Skill> skillsOfKind = skills.Where(skill => skill.Harness == kind).ToValueList();
            Answers[kind] = new SkillBrowserAnswer.Found(skillsOfKind);
            ownSkills[kind] = skillsOfKind;
        }
        ChooseFirstSkill();
    }

    public ValueList<Skill> SkillsOf(HarnessKind kind)
    {
        return Answers[kind] is SkillBrowserAnswer.Found found ? found.Skills : [];
    }

    private List<Skill> AllSkills => Kinds.SelectMany(SkillsOf).ToList();

    private List<Skill> SkillsWithFile(string file) => AllSkills.Where(skill => FileKeyOf(skill) == file).ToList();

    /// <summary>The skills that are for all agents. Every agent has them, but each one is in here once.</summary>
    public ValueList<Skill> SharedSkills { get => Get(field); private set => Set(ref field, value); } = [];

    /// <summary>The skills that only this agent has in its folders.</summary>
    public ValueList<Skill> OwnSkillsOf(HarnessKind kind) => ownSkills[kind] ?? [];

    public bool IsShared(Skill skill) => FileKeyOf(skill) is { } file && sharedFiles.Contains(file);

    /// <summary>Looks at the disk, so this only happens when the lists have changed.</summary>
    private void FindSharedSkills()
    {
        SkillStorage storage = Storage;
        List<Skill> newSharedSkills = [];
        HashSet<string> newSharedFiles = [];
        HashSet<string> checkedFiles = [];
        foreach (HarnessKind kind in Kinds)
        {
            List<Skill> newOwnSkills = [];
            foreach (Skill skill in SkillsOf(kind))
            {
                string? file = FileKeyOf(skill);
                // Several agents read the same folders, so a file can come up more than once.
                if (file is not null && checkedFiles.Add(file) && storage.IsShared(skill))
                {
                    newSharedSkills.Add(skill);
                    newSharedFiles.Add(file);
                }
                if (file is null || !newSharedFiles.Contains(file))
                {
                    newOwnSkills.Add(skill);
                }
            }
            ownSkills[kind] = newOwnSkills.ToValueList();
        }
        SharedSkills = SortedByName(newSharedSkills);
        sharedFiles = newSharedFiles;
    }

    /// <summary>In the order that File Explorer uses: "step 2" comes before "step 10".</summary>
    private static ValueList<Skill> SortedByName(IEnumerable<Skill> skills)
    {
        var naturalOrder = StringComparer.Create(
            CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return skills.OrderBy(skill => skill.Name, naturalOrder).ToValueList();
    }

    /// <summary>In the order of the list on the page.</summary>
    private List<Skill> ShownSkills => [.. SharedSkills, .. Kinds.SelectMany(OwnSkillsOf)];

    /// <summary>Keeps the skill that was chosen before, if it is still there.</summary>
    private void ChooseFirstSkill()
    {
        if (IsShowingNewSkill)
        {
            return;
        }
        List<Skill> shownSkills = ShownSkills;
        Skill? sameSkill = shownSkills.FirstOrDefault(skill => skill.Id == SelectedSkill?.Id);
        if ((sameSkill ?? shownSkills.FirstOrDefault()) is { } skillToShow)
        {
            Select(skillToShow);
        }
        else
        {
            SelectedSkill = null;
        }
    }

    /// <summary>The agent can know the skill by another name than the one in the file.</summary>
    private void ShowNewVersionOfSelectedSkill()
    {
        if (SelectedSkill is not { } selectedSkill || SelectedFile is not { } file)
        {
            return;
        }
        List<Skill> sameSkills = ShownSkills.Where(skill => FileKeyOf(skill) == file).ToList();
        Skill? newVersion = sameSkills.FirstOrDefault(skill => skill.Harness == selectedSkill.Harness)
            ?? sameSkills.FirstOrDefault();
        if (newVersion is not null)
        {
            SelectedSkill = newVersion;
        }
        else if (!File.Exists(SkillStorage.RealFileOf(selectedSkill)) && !IsEditing)
        {
            // It was deleted, by another app or through an agent that shares the folder.
            SelectedSkill = null;
            ChooseFirstSkill();
        }
    }

    // MARK: Reading

    public void Select(Skill skill)
    {
        IsShowingNewSkill = false;
        SelectedSkill = skill;
        SaveProblem = null;
        ReloadDocument();
    }

    /// <summary>Reads the file again, because another app can change it too. Edits are not touched.</summary>
    public void ReloadDocument()
    {
        SkillDocument? newDocument = null;
        string? newProblem = null;
        if (SelectedSkill is not null)
        {
            try
            {
                newDocument = new SkillDocument(SelectedSkill);
            }
            catch (CrosscodeError error)
            {
                newProblem = error.Message;
            }
        }
        SavedDocument = newDocument;
        ReadProblem = newProblem;
    }

    /// <summary>The version that is on screen.</summary>
    public SkillDocument? Document => EditedDocument ?? SavedDocument;

    private SkillDocument? EditedDocument => SelectedFile is { } file ? editedDocuments[file] : null;

    private string? SelectedFile => SelectedSkill is null ? null : FileKeyOf(SelectedSkill);

    // MARK: Editing

    public bool IsEditing => EditedDocument is not null;

    public bool SkillHasUnsavedEdits(Skill skill)
    {
        return FileKeyOf(skill) is { } file && editedDocuments[file]?.HasUnsavedEdits == true;
    }

    public bool HasUnsavedEdits
    {
        get => NewSkill?.HasEdits == true || editedDocuments.Values.Any(document => document.HasUnsavedEdits);
    }

    public void StartEditing()
    {
        ReloadDocument();
        if (SavedDocument is not null && SelectedFile is { } file)
        {
            editedDocuments[file] = SavedDocument;
            assistants[file] = new SkillAssistant();
        }
    }

    /// <summary>Called after each change that the user makes.</summary>
    public void Edit(SkillText newText)
    {
        // Text fields also report a change when they get the keyboard.
        if (newText == TextOnScreen)
        {
            return;
        }
        if (IsShowingNewSkill)
        {
            ChangeNewSkill(newText);
        }
        else if (SelectedFile is { } file)
        {
            ChangeEditedDocument(file, newText);
        }
        // The user is most likely fixing it. The question about two versions still needs an answer.
        if (SaveProblem is not SkillBrowserSaveProblem.OtherVersion)
        {
            SaveProblem = null;
        }
    }

    private SkillText? TextOnScreen => IsShowingNewSkill ? NewSkill?.Text : Document?.Text;

    private void ChangeNewSkill(SkillText newText)
    {
        if (NewSkill is not null)
        {
            NewSkill = NewSkill with { Text = newText };
        }
    }

    private void ChangeEditedDocument(string file, SkillText newText)
    {
        if (editedDocuments[file] is { } document)
        {
            editedDocuments[file] = document with { Text = newText };
        }
    }

    /// <summary>Throws the edits away and shows what is on disk.</summary>
    public void StopEditing()
    {
        if (SelectedFile is { } file)
        {
            ForgetEdits(file);
        }
        SaveProblem = null;
        ReloadDocument();
    }

    private void ForgetEdits(string file)
    {
        editedDocuments[file] = null;
        assistants[file]?.Stop();
        assistants[file] = null;
    }

    // MARK: Writing with an agent

    /// <summary>The one for the skill on screen. Null when the user is only reading.</summary>
    public SkillAssistant? Assistant
    {
        get
        {
            if (IsShowingNewSkill)
            {
                return NewSkill?.Assistant;
            }
            return SelectedFile is { } file ? assistants[file] : null;
        }
    }

    /// <summary>Has the agent fill in the form on screen. The user can look at other skills in the meantime.</summary>
    public void StartWriting(AgentChoice agent, bool canChangeName, Action<ValueList<UsageLimit>> onUsage)
    {
        if (Assistant is not { } assistant || TextOnScreen is not { } current)
        {
            return;
        }
        bool isNew = IsShowingNewSkill;
        string? file = SelectedFile;
        SkillOrigin? origin = isNew ? NewSkill?.Origin : SelectedSkill?.Origin;
        string? projectFolder = origin == SkillOrigin.Project ? surroundings.Folder : null;
        ValueMap<string, string> variables = surroundings.Variables;

        async Task<SkillText> Write(string request, Action<string> onActivity, CancellationToken cancellationToken)
        {
            // Starting the agent's program can take a moment, which must not hold up the window.
            (SkillText text, ValueList<UsageLimit> limits) = await Task.Run(() => writer.Write(
                request, current, projectFolder, agent, variables, onActivity, cancellationToken));
            onUsage(limits);
            return canChangeName ? text : text with { Name = current.Name };
        }

        assistant.Start(current, Write, text =>
        {
            // The assistant stops when its skill is gone, so this is still the same one.
            if (isNew)
            {
                ChangeNewSkill(text);
            }
            else if (file is not null)
            {
                ChangeEditedDocument(file, text);
            }
            SaveProblem = null;
        });
    }

    public void UndoWriting()
    {
        if (Assistant?.Undo() is { } text)
        {
            Edit(text);
        }
    }

    /// <summary>Agents must not keep working after the app closes.</summary>
    public void StopWriting()
    {
        NewSkill?.Assistant.Stop();
        foreach (SkillAssistant assistant in assistants.Values)
        {
            assistant.Stop();
        }
    }

    // MARK: Saving

    /// <summary>Saves what is on screen. When that does not work, `SaveProblem` says why.</summary>
    public void Save(bool replacesOtherVersion = false)
    {
        // The agent's text would come too late.
        if (Assistant?.IsWorking == true)
        {
            return;
        }
        try
        {
            if (IsShowingNewSkill)
            {
                CreateNewSkill();
            }
            else if (SelectedFile is { } file)
            {
                SaveDocument(file, replacesOtherVersion);
                SaveProblem = null;
                ReloadDocument();
            }
            WindowThread.Start(Reload);
        }
        catch (SkillDocumentOtherVersionError)
        {
            SaveProblem = new SkillBrowserSaveProblem.OtherVersion();
        }
        catch (Exception error)
        {
            SaveProblem = new SkillBrowserSaveProblem.Message(error.Message);
        }
    }

    private void SaveDocument(string file, bool replacesOtherVersion = false)
    {
        if (editedDocuments[file] is not { } document)
        {
            return;
        }
        Skill oldSkill = document.Skill;
        // A shared skill is in the list of each agent. Its old path leads nowhere after a new name.
        List<Skill> oldVersions = IsShared(oldSkill) ? SkillsWithFile(file) : [oldSkill];
        if (document.HasUnsavedEdits)
        {
            document = Storage.Save(document, replacesOtherVersion);
        }
        ForgetEdits(file);
        // Asking the agent takes a few seconds, so the list shows the new name before that.
        foreach (Skill oldVersion in oldVersions)
        {
            RemoveFromList(oldVersion);
            AddToList(document.Skill with { Harness = oldVersion.Harness });
        }
        FindSharedSkills();
        if (SelectedSkill?.Id == oldSkill.Id)
        {
            SelectedSkill = document.Skill;
        }
    }

    /// <summary>Saves everything before the app closes. Stops at the first skill that can't be saved.</summary>
    public void SaveAll()
    {
        foreach (string file in editedDocuments.Keys)
        {
            string name = editedDocuments[file]?.Skill.ShortName ?? "";
            try
            {
                SaveDocument(file);
            }
            catch (SkillDocumentOtherVersionError)
            {
                throw new CrosscodeError($"Something else changed the skill \"{name}\" while you were "
                    + "editing it. Open the skill to choose which version to keep.");
            }
            catch (Exception error)
            {
                throw new CrosscodeError($"Crosscode could not save the skill \"{name}\". {error.Message}");
            }
        }
        if (NewSkill?.HasEdits == true)
        {
            try
            {
                CreateNewSkill();
            }
            catch (Exception error)
            {
                throw new CrosscodeError($"Crosscode could not create your new skill. {error.Message}");
            }
        }
        ReloadDocument();
    }

    /// <summary>Call FindSharedSkills when all changes to the lists are done, because that takes longer.</summary>
    private void AddToList(Skill skill)
    {
        ValueList<Skill> newSkills = SortedByName(SkillsOf(skill.Harness).Adding(skill));
        Answers[skill.Harness] = new SkillBrowserAnswer.Found(newSkills);
    }

    /// <summary>Call FindSharedSkills afterwards, as for AddToList.</summary>
    private void RemoveFromList(Skill skill)
    {
        ValueList<Skill> skillsLeft = SkillsOf(skill.Harness).RemovingWhere(other => other.Id == skill.Id);
        Answers[skill.Harness] = new SkillBrowserAnswer.Found(skillsLeft);
    }

    // MARK: New skills

    /// <summary>Opens an empty form, or the one that the user was filling in.</summary>
    public void StartNewSkill()
    {
        if (NewSkill is null)
        {
            NewSkill = new SkillBrowserNewSkill(SkillOrigin.Personal, new SkillText());
        }
        ShowNewSkill();
    }

    public void ShowNewSkill()
    {
        SaveProblem = null;
        IsShowingNewSkill = NewSkill is not null;
    }

    /// <summary>Opens the form with the text of this skill in it. The original stays as it is.</summary>
    public void StartCopy(Skill skill)
    {
        bool isPersonal = skill.Origin == SkillOrigin.Personal;
        SkillText text = new SkillDocument(skill).Text;
        text = text with { Name = isPersonal ? skill.ShortName + "-copy" : skill.ShortName };
        if (text.Details.Length == 0)
        {
            text = text with { Details = skill.Details };
        }
        NewSkill?.Assistant.Stop();
        NewSkill = new SkillBrowserNewSkill(SkillOrigin.Personal, text, skill);
        ShowNewSkill();
    }

    public void ChooseOrigin(SkillOrigin origin)
    {
        if (NewSkill is not null)
        {
            NewSkill = NewSkill with { Origin = origin };
        }
        SaveProblem = null;
    }

    public string FolderForNewSkill(SkillOrigin origin) => Storage.SharedFolderFor(origin);

    public void DiscardNewSkill()
    {
        NewSkill?.Assistant.Stop();
        NewSkill = null;
        IsShowingNewSkill = false;
        SaveProblem = null;
        ChooseFirstSkill();
    }

    private void CreateNewSkill()
    {
        if (NewSkill is not { } newSkill)
        {
            return;
        }
        ValueList<Skill> skills = Storage.Create(newSkill.Text, Kinds, newSkill.Origin, newSkill.Source);
        newSkill.Assistant.Stop();
        NewSkill = null;
        foreach (Skill skill in skills)
        {
            AddToList(skill);
        }
        FindSharedSkills();
        if (skills.Count > 0)
        {
            Select(skills[0]);
        }
    }

    // MARK: Deleting

    /// <summary>Null when only the plugin or the account can remove the skill.</summary>
    public SkillStorageDeletion? DeletionOf(Skill skill) => Storage.DeletionOf(skill);

    /// <summary>Agents can share a folder. The skill is then in the list of each of them.</summary>
    public List<HarnessKind> OtherAgentsWith(Skill skill)
    {
        if (FileKeyOf(skill) is not { } file)
        {
            return [];
        }
        IEnumerable<Skill> otherSkills = SkillsWithFile(file).Where(other => other.Harness != skill.Harness);
        return otherSkills.Select(other => other.Harness).ToList();
    }

    public void Delete(Skill skill)
    {
        int place = Math.Max(ShownSkills.FindIndex(shown => shown.Id == skill.Id), 0);
        string? file = FileKeyOf(skill);
        List<Skill> sameSkills = file is not null && IsShared(skill) ? SkillsWithFile(file) : [skill];
        Storage.Delete(skill);
        if (file is not null)
        {
            ForgetEdits(file);
        }
        foreach (Skill sameSkill in sameSkills)
        {
            RemoveFromList(sameSkill);
        }
        FindSharedSkills();
        if (SelectedSkill?.Id == skill.Id)
        {
            SelectedSkill = null;
            // The next skill takes its place, as in other lists.
            List<Skill> skillsLeft = ShownSkills;
            Skill? nextSkill = skillsLeft.ElementAtOrDefault(place) ?? skillsLeft.LastOrDefault();
            if (nextSkill is not null && !IsShowingNewSkill)
            {
                Select(nextSkill);
            }
            ChooseFirstSkill();
        }
        WindowThread.Start(Reload);
    }
}

namespace Crosscode;

/// <summary>What the language server for the open file is doing.</summary>
public abstract record CodeHelpStatus
{
    /// <summary>No file is open, or there is no server for this kind of file.</summary>
    public sealed record None : CodeHelpStatus;
    public sealed record NotInstalled(LanguageServerKind Kind) : CodeHelpStatus;
    public sealed record Starting(string LanguageName) : CodeHelpStatus;
    public sealed record Ready(string ServerName) : CodeHelpStatus;
    public sealed record Failed(string Reason) : CodeHelpStatus;
}

/// <summary>The list that opens while the user types.</summary>
/// <param name="WordStart">Where the word that is being typed starts in the text.</param>
/// <param name="Position">The place that the server was asked about.</param>
/// <param name="Anchor">The place of the word on screen, measured from the top left of the code.</param>
public sealed record CodeHelpSuggestions(
    ValueList<Completion> Matches, int WordStart, TextPosition Position, Rect Anchor)
{
    public int SelectedIndex { get; init; }
}

/// <summary>The card that opens when the pointer rests on a name.</summary>
public sealed record CodeHelpExplanation(string Text, ValueList<CodeProblem> Problems, Rect Anchor);

/// <summary>
/// The help that language servers give for the open file: its problems, suggestions while
/// typing, and explanations. It also keeps the servers running.
/// </summary>
public sealed class CodeHelp : Observable
{
    /// <summary>Nobody scrolls further than this, and a longer list is slow to draw.</summary>
    private const int MaxSuggestions = 100;

    private sealed record ServerKey(string LanguageName, string RootFolder);

    /// <summary>The file on screen. Its text is kept apart, because that changes with every typed letter.</summary>
    /// <param name="FilePath">The full path on this computer.</param>
    private sealed record HelpedFile(string FilePath, LanguageServerKind Kind, string RootFolder)
    {
        public string RealFilePath { get; } = RealPath.KeyOf(FilePath);
        public ServerKey ServerKey => new(Kind.LanguageName, RootFolder);
    }

    public CodeHelpStatus Status
    {
        get => Get(field);
        private set => Set(ref field, value);
    } = new CodeHelpStatus.None();

    public CodeHelpSuggestions? Suggestions { get => Get(field); private set => Set(ref field, value); }
    public CodeHelpExplanation? Explanation { get => Get(field); private set => Set(ref field, value); }

    /// <summary>Where the card with the explanation is. The pointer can move into it, to scroll.</summary>
    public Rect ExplanationPlace { get; set; } = Rect.Empty;

    private HelpedFile? File { get => Get(field); set => Set(ref field, value); }
    private string text = "";

    private ValueMap<string, ValueList<CodeProblem>> ProblemsByFile
    {
        get => Get(field);
        set => Set(ref field, value);
    } = ValueMap<string, ValueList<CodeProblem>>.Empty;

    private readonly Dictionary<ServerKey, LanguageServer> servers = [];

    /// <summary>The server of the open file. Null until it is ready.</summary>
    private LanguageServer? Server { get => Get(field); set => Set(ref field, value); }

    // Each of these stops earlier work of the same kind. Null when there was none yet.
    private CancellationTokenSource? connecting;
    private CancellationTokenSource? suggesting;
    private CancellationTokenSource? explaining;

    /// <summary>Everything the server suggested for the word that is being typed.</summary>
    private ValueList<Completion> allSuggestions = [];

    // MARK: The open file

    /// <param name="path">The path inside the project, or a full path for a file outside it.</param>
    public void Open(string path, string newText, string projectFolder)
    {
        HelpedFile? previousFile = File;
        CloseFile();
        if (!AppSettings.UsesLanguageServers || LanguageServerKind.FindForPath(path) is not { } kind)
        {
            return;
        }
        HelpedFile file;
        if (FilePaths.IsFullPath(path))
        {
            // The server that led the user to this file also knows the most about it.
            bool isSameLanguage = previousFile?.Kind == kind;
            string rootFolder = isSameLanguage ? previousFile!.RootFolder : projectFolder;
            file = new HelpedFile(path, kind, rootFolder);
        }
        else
        {
            string fullPath = Path.GetFullPath(Path.Combine(projectFolder, path));
            file = new HelpedFile(fullPath, kind, kind.RootFolderForPath(path, projectFolder));
        }
        File = file;
        text = newText;
        StartConnecting(file);
    }

    private void StartConnecting(HelpedFile file)
    {
        CancellationToken cancellationToken = StopAndStartAgain(ref connecting);
        WindowThread.Start(() => Connect(file, cancellationToken));
    }

    private static CancellationToken StopAndStartAgain(ref CancellationTokenSource? work)
    {
        work?.Cancel();
        work = new CancellationTokenSource();
        return work.Token;
    }

    private async Task Connect(HelpedFile file, CancellationToken cancellationToken)
    {
        Status = new CodeHelpStatus.Starting(file.Kind.LanguageName);
        LanguageServer? newServer = null;
        try
        {
            newServer = await FindServerFor(file, cancellationToken);
            if (newServer is null)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    Status = new CodeHelpStatus.NotInstalled(file.Kind);
                }
                return;
            }
            // Goes on when the user opens another file, so that a server that can't start is always noticed.
            await newServer.WaitUntilReady(CancellationToken.None);
            // The user may have opened another file, or edited this one, while the server started.
            if (cancellationToken.IsCancellationRequested || File is not { } currentFile)
            {
                return;
            }
            newServer.Open(currentFile.FilePath, text);
            Server = newServer;
            Status = new CodeHelpStatus.Ready(newServer.Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The user opened another file before the server was found.
        }
        catch (Exception error)
        {
            // After a restart, another server has its place already.
            if (newServer is not null && IsInUse(newServer, file.ServerKey))
            {
                servers.Remove(file.ServerKey);
            }
            if (!cancellationToken.IsCancellationRequested)
            {
                Status = new CodeHelpStatus.Failed(error.Message);
            }
        }
    }

    /// <summary>Null when the server is not on this computer.</summary>
    private async Task<LanguageServer?> FindServerFor(HelpedFile file, CancellationToken cancellationToken)
    {
        ServerKey key = file.ServerKey;
        if (servers.TryGetValue(key, out LanguageServer? runningServer))
        {
            return runningServer;
        }
        FoundLanguageServer? found = await Task.Run(
            () => file.Kind.FindOnThisComputer(file.RootFolder, cancellationToken), cancellationToken);
        if (found is null || cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        // Another file may have started the same server in the meantime.
        if (servers.TryGetValue(key, out runningServer))
        {
            return runningServer;
        }
        var newServer = new LanguageServer(file.Kind, found.Command, found.Program, file.RootFolder);
        newServer.OnProblems = (path, problems) =>
        {
            string realPath = RealPath.KeyOf(path);
            WindowThread.Post(() => ReceiveProblems(newServer, key, realPath, problems));
        };
        newServer.OnStop = reason => WindowThread.Post(() => ServerStopped(newServer, key, reason));
        servers[key] = newServer;
        return newServer;
    }

    /// <summary>A message can still be on its way when its server was already replaced by a new one.</summary>
    private bool IsInUse(LanguageServer server, ServerKey key) => servers.GetValueOrDefault(key) == server;

    private void ReceiveProblems(
        LanguageServer server, ServerKey key, string realPath, ValueList<CodeProblem> problems)
    {
        if (IsInUse(server, key))
        {
            ProblemsByFile = ProblemsByFile.Setting(realPath, problems);
        }
    }

    private void ServerStopped(LanguageServer server, ServerKey key, string reason)
    {
        if (!IsInUse(server, key))
        {
            return;
        }
        servers.Remove(key);
        if (File?.ServerKey == key)
        {
            Server = null;
            ForgetProblems();
            ClosePopups();
            Status = new CodeHelpStatus.Failed(reason);
        }
    }

    public void Edited(string newText)
    {
        if (File is not { } file)
        {
            return;
        }
        text = newText;
        Server?.Change(file.FilePath, newText);
        CloseExplanation();
    }

    public void Saved()
    {
        if (File is { } file)
        {
            Server?.Saved(file.FilePath);
        }
    }

    public void CloseFile()
    {
        connecting?.Cancel();
        ClosePopups();
        if (File is { } file)
        {
            Server?.Close(file.FilePath);
        }
        File = null;
        Server = null;
        Status = new CodeHelpStatus.None();
    }

    /// <summary>Other apps and agents change files too. The servers do not notice that by themselves.</summary>
    public void FilesChanged(ValueList<OutsideChange> changes)
    {
        if (changes.IsEmpty)
        {
            return;
        }
        foreach (LanguageServer runningServer in servers.Values)
        {
            runningServer.FilesChanged(changes);
        }
    }

    public void RestartServer()
    {
        if (File is not { } file)
        {
            return;
        }
        ClosePopups();
        Server = null;
        if (servers.Remove(file.ServerKey, out LanguageServer? oldServer))
        {
            oldServer.Stop();
        }
        ForgetProblems();
        StartConnecting(file);
    }

    // MARK: Installing a server

    /// <summary>The server that Crosscode offers to install, in a bar above the code. Null for no offer.</summary>
    public LanguageServerKind? OfferedServer
    {
        get
        {
            if (Status is not CodeHelpStatus.NotInstalled { Kind: var kind })
            {
                return null;
            }
            return AppSettings.HiddenServerOffers.Contains(kind.LanguageName) ? null : kind;
        }
    }

    /// <summary>The menu at the top of the code still has the offer.</summary>
    public void HideServerOfferFor(LanguageServerKind kind)
    {
        AppSettings.HiddenServerOffers = AppSettings.HiddenServerOffers.Adding(kind.LanguageName);
    }

    public InstallRecipe InstallRecipeFor(LanguageServerKind kind)
    {
        string homeFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return InstallRecipe.OfficialFor(kind, File?.RootFolder ?? homeFolder);
    }

    /// <summary>Starts the server for the open file, if that was waiting for the installation.</summary>
    public void ServerWasInstalled()
    {
        if (Status is CodeHelpStatus.NotInstalled)
        {
            RestartServer();
        }
    }

    public void StopAllServers()
    {
        CloseFile();
        foreach (LanguageServer runningServer in servers.Values)
        {
            runningServer.Stop();
        }
        servers.Clear();
        ForgetProblems();
    }

    // MARK: Problems

    /// <summary>What is wrong in the open file, from top to bottom.</summary>
    public ValueList<CodeProblem> Problems
    {
        get
        {
            if (File is not { } file || !ProblemsByFile.TryGetValue(file.RealFilePath, out var found))
            {
                return [];
            }
            return found.OrderBy(problem => problem.LineNumber).ToValueList();
        }
    }

    private void ForgetProblems() => ProblemsByFile = ValueMap<string, ValueList<CodeProblem>>.Empty;

    // MARK: Suggestions

    /// <summary>True when typing this character asks for suggestions, such as the dot after a name.</summary>
    public bool StartsSuggestions(string typed) => Server?.CompletionTriggers.Contains(typed) == true;

    /// <param name="word">The part that the user has typed so far.</param>
    /// <param name="wordStart">Where that word starts in the text.</param>
    /// <param name="position">Where the cursor is.</param>
    /// <param name="typed">The last letter. Null when the user asked for suggestions, or removed a letter.</param>
    /// <param name="findAnchor">Gives the place of the word on screen.</param>
    public void Suggest(string word, int wordStart, TextPosition position, string? typed, Func<Rect> findAnchor)
    {
        CloseExplanation();
        CancellationToken cancellationToken = StopAndStartAgain(ref suggesting);
        if (Server is not { } server || File is not { } file)
        {
            CloseSuggestions();
            return;
        }
        if (Suggestions?.WordStart == wordStart)
        {
            // Shows what fits right away. The new answer of the server follows a moment later.
            ShowSuggestions(word, wordStart, position, findAnchor());
        }
        else
        {
            Suggestions = null;
        }
        WindowThread.Start(async () =>
        {
            ValueList<Completion> answer = [];
            try
            {
                answer = await server.Completions(file.FilePath, position, typed, cancellationToken);
            }
            catch (CrosscodeError)
            {
                // Without an answer there is nothing to suggest, and the user can type on.
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            allSuggestions = answer;
            ShowSuggestions(word, wordStart, position, findAnchor());
        });
    }

    private void ShowSuggestions(string word, int wordStart, TextPosition position, Rect anchor)
    {
        ValueList<Completion> matches = Completion.Matching(word, allSuggestions).Take(MaxSuggestions).ToValueList();
        // A list with only the word that is there already would be in the way of the Return key.
        bool isAlreadyTyped = !matches.IsEmpty && matches[0].NewText == word;
        if (matches.IsEmpty || isAlreadyTyped)
        {
            Suggestions = null;
            return;
        }
        Suggestions = new CodeHelpSuggestions(matches, wordStart, position, anchor);
    }

    public void MoveSelection(int change)
    {
        if (Suggestions is not { } current)
        {
            return;
        }
        int count = current.Matches.Count;
        // Goes around: up from the first one leads to the last one.
        Suggestions = current with { SelectedIndex = (current.SelectedIndex + change + count) % count };
    }

    public void CloseSuggestions()
    {
        suggesting?.Cancel();
        Suggestions = null;
    }

    /// <summary>Changes that a suggestion needs in other places, such as an import at the top of the file.</summary>
    public async Task<ValueList<TextEdit>> OtherEditsFor(Completion completion)
    {
        if (Server is not { } server)
        {
            return [];
        }
        try
        {
            return await server.OtherEditsFor(completion);
        }
        catch (CrosscodeError)
        {
            // The name itself is in the text already. Without an answer, the user has to add the import.
            return [];
        }
    }

    // MARK: Explanations

    public void Explain(TextPosition position, ValueList<CodeProblem> problems, Rect anchor)
    {
        CancellationToken cancellationToken = StopAndStartAgain(ref explaining);
        LanguageServer? server = Server;
        string filePath = File?.FilePath ?? "";
        WindowThread.Start(async () =>
        {
            string answer = "";
            try
            {
                if (server is not null)
                {
                    answer = await server.Hover(filePath, position, cancellationToken);
                }
            }
            catch (CrosscodeError)
            {
                // Most places in a file have nothing to explain, and some servers call that an error.
            }
            if (cancellationToken.IsCancellationRequested || (answer.Length == 0 && problems.IsEmpty))
            {
                return;
            }
            Explanation = new CodeHelpExplanation(answer, problems, anchor);
        });
    }

    public void CloseExplanation()
    {
        explaining?.Cancel();
        ExplanationPlace = Rect.Empty;
        Explanation = null;
    }

    public void ClosePopups()
    {
        CloseSuggestions();
        CloseExplanation();
    }

    // MARK: Definitions

    public bool CanFindDefinitions => Server is not null;

    /// <summary>Null when the server does not know where the name at this position is defined.</summary>
    public async Task<CodeLocation?> DefinitionAt(TextPosition position)
    {
        if (Server is not { } server || File is not { } file)
        {
            return null;
        }
        try
        {
            return await server.Definition(file.FilePath, position);
        }
        catch (CrosscodeError)
        {
            // Some servers call it an error when there is no definition.
            return null;
        }
    }

    // MARK: Screenshots

    public void ShowSample(CodeHelpStatus status, ValueList<CodeProblem> problems, string path)
    {
        Status = status;
        if (LanguageServerKind.FindForPath(path) is { } kind)
        {
            File = new HelpedFile(path, kind, RootFolder: "");
        }
        ProblemsByFile = ValueMap<string, ValueList<CodeProblem>>.Empty.Setting(RealPath.KeyOf(path), problems);
    }
}

/// <summary>A server can use another path to the same file, because of links between folders.</summary>
internal static class RealPath
{
    /// <summary>The place that this path leads to, when it or a folder above it is a link.</summary>
    public static string Of(string path)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? parentFolder = Path.GetDirectoryName(fullPath);
        if (parentFolder is null)
        {
            // This is the top of the disk.
            return fullPath;
        }
        string place = Path.Combine(Of(parentFolder), Path.GetFileName(fullPath));
        try
        {
            FileSystemInfo? target = Directory.ResolveLinkTarget(place, returnFinalTarget: true);
            return target?.FullName ?? place;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The file is gone, or can't be read. Then the path itself is all there is to go by.
            return place;
        }
    }

    /// <summary>The same for every way to write the path. Windows does not care about upper and lower case.</summary>
    public static string KeyOf(string path) => Of(path).ToUpperInvariant();
}

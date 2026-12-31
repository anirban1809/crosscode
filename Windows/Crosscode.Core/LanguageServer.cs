using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Crosscode.Core;

/// <summary>
/// Puts the messages of a language server together again. They come in as a stream of bytes.
/// In front of each message is its length in bytes:
///
///     Content-Length: 17
///     (an empty line)
///     {"jsonrpc":"2.0"}
/// </summary>
internal sealed class MessageSplitter
{
    private const string LengthName = "content-length:";
    private static readonly byte[] EndOfHeader = "\r\n\r\n"u8.ToArray();

    private readonly MemoryStream received = new();

    public static byte[] Pack(string message)
    {
        byte[] content = Encoding.UTF8.GetBytes(message);
        string length = content.Length.ToString(CultureInfo.InvariantCulture);
        byte[] header = Encoding.UTF8.GetBytes($"Content-Length: {length}\r\n\r\n");
        return [.. header, .. content];
    }

    /// <summary>Returns the messages that are complete now.</summary>
    public List<string> Add(ReadOnlySpan<byte> data)
    {
        received.Write(data);
        ReadOnlySpan<byte> waiting = received.GetBuffer().AsSpan(0, (int)received.Length);
        List<string> messages = [];
        while (true)
        {
            int headerLength = waiting.IndexOf(EndOfHeader);
            if (headerLength < 0)
            {
                break;
            }
            int messageStart = headerLength + EndOfHeader.Length;
            int messageLength = ReadLength(Encoding.UTF8.GetString(waiting[..headerLength]));
            if (waiting.Length - messageStart < messageLength)
            {
                break;
            }
            if (messageLength > 0)
            {
                messages.Add(Encoding.UTF8.GetString(waiting.Slice(messageStart, messageLength)));
            }
            waiting = waiting[(messageStart + messageLength)..];
        }
        if (waiting.Length < received.Length)
        {
            KeepOnly(waiting.ToArray());
        }
        return messages;
    }

    private void KeepOnly(byte[] rest)
    {
        received.SetLength(0);
        received.Write(rest);
    }

    /// <summary>Zero when there is no length. The splitter then skips this header and goes on with the next one.</summary>
    private static int ReadLength(string header)
    {
        foreach (string line in header.Lines())
        {
            if (line.StartsWith(LengthName, StringComparison.OrdinalIgnoreCase))
            {
                string number = line[LengthName.Length..].Trim();
                bool isNumber = int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int length);
                return isNumber ? length : 0;
            }
        }
        return 0;
    }
}

/// <summary>Runs one language server and talks to it. It can be used from any thread.</summary>
public sealed class LanguageServer(
    LanguageServerKind kind, LanguageServerKindCommand command, string program, string rootFolder)
{
    private const int ReadSizeBytes = 65_536;
    /// <summary>
    /// The errors of a server arrive separately from its messages, and can be a little later.
    /// There is a limit, because a program that the server started can keep its error output open.
    /// </summary>
    private static readonly TimeSpan TimeToWaitForErrors = TimeSpan.FromSeconds(1);

    public LanguageServerKind Kind => kind;

    /// <summary>
    /// Called with the path of a file and everything that is wrong in it. It comes on any thread,
    /// and never two at the same time.
    /// </summary>
    public Action<string, ValueList<CodeProblem>> OnProblems { get; set; } = (_, _) => { };
    /// <summary>Called with the reason when the server stops by itself. It comes on any thread.</summary>
    public Action<string> OnStop { get; set; } = _ => { };

    /// <summary>Protects everything below. The answers of the server arrive on other threads.</summary>
    private readonly Lock changeLock = new();
    private IReadOnlySet<string> completionTriggers = new HashSet<string>();
    private bool canAddToCompletion;

    private Process? process;
    private Task? starting;
    private bool isStopped;
    /// <summary>
    /// Messages wait here until they are written, one after the other. Nobody has to wait when the server
    /// is slow to read. Null when no server is running.
    /// </summary>
    private ChannelWriter<string>? outgoingMessages;
    /// <summary>The last thing that the server said about its own trouble.</summary>
    private string lastErrorLine = "";

    private int lastRequestId;
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> waitingRequests = [];
    /// <summary>The version of each open file. It goes up with every edit.</summary>
    private readonly Dictionary<string, int> openFiles = [];

    /// <summary>Example: "gopls"</summary>
    public string Name => command.Program;

    /// <summary>Typing one of these can start a suggestion, such as the dot after a name.</summary>
    public IReadOnlySet<string> CompletionTriggers
    {
        get
        {
            lock (changeLock)
            {
                return completionTriggers;
            }
        }
    }

    // MARK: Starting and stopping

    /// <summary>Starts the server the first time. Returns when it can answer questions.</summary>
    public async Task WaitUntilReady(CancellationToken cancellationToken = default)
    {
        Task currentStart;
        lock (changeLock)
        {
            if (starting is null)
            {
                starting = Task.Run(Start, CancellationToken.None);
            }
            currentStart = starting;
        }
        // Whoever stops waiting does not stop the server, because others may wait for it too.
        await currentStart.WaitAsync(cancellationToken);
    }

    private async Task Start()
    {
        Process newProcess = CommandRunner.Start(new CommandRequest(program, command.Arguments, rootFolder));
        var messages = Channel.CreateUnbounded<string>();
        bool wasStoppedMeanwhile;
        lock (changeLock)
        {
            process = newProcess;
            outgoingMessages = messages.Writer;
            wasStoppedMeanwhile = isStopped;
        }
        if (wasStoppedMeanwhile)
        {
            CommandRunner.Stop(newProcess);
        }
        _ = WriteMessages(newProcess.StandardInput.BaseStream, messages.Reader);

        // The question has to wait for its answer before anything is read. Otherwise a server that stops
        // right away could be gone already, and nobody would learn the reason.
        Task<JsonObject> firstAnswer = Ask("initialize", StartSettings(), CancellationToken.None);
        _ = FollowServer(newProcess);
        JsonObject answer = await firstAnswer;
        ReadAbilities(answer.Object("result"));
        Tell("initialized", []);
    }

    private JsonObject StartSettings()
    {
        string rootAddress = AddressOfPath(rootFolder);
        var documentAbilities = new JsonObject
        {
            ["synchronization"] = new JsonObject { ["didSave"] = true },
            ["publishDiagnostics"] = new JsonObject { ["versionSupport"] = false },
            ["hover"] = new JsonObject { ["contentFormat"] = new JsonArray("markdown", "plaintext") },
            ["definition"] = new JsonObject { ["linkSupport"] = false },
            ["completion"] = new JsonObject
            {
                ["completionItem"] = new JsonObject
                {
                    ["snippetSupport"] = false,
                    ["resolveSupport"] = new JsonObject { ["properties"] = new JsonArray("additionalTextEdits") }
                }
            }
        };
        return new JsonObject
        {
            // The server stops by itself when Crosscode is gone.
            ["processId"] = Environment.ProcessId,
            ["clientInfo"] = new JsonObject { ["name"] = "Crosscode" },
            ["rootUri"] = rootAddress,
            ["workspaceFolders"] = new JsonArray(
                new JsonObject { ["uri"] = rootAddress, ["name"] = FileTree.NameOf(rootFolder) }),
            ["capabilities"] = new JsonObject
            {
                ["general"] = new JsonObject { ["positionEncodings"] = new JsonArray("utf-16") },
                ["workspace"] = new JsonObject { ["workspaceFolders"] = true },
                ["textDocument"] = documentAbilities
            }
        };
    }

    private void ReadAbilities(JsonObject? answer)
    {
        JsonObject? completion = answer.Object("capabilities").Object("completionProvider");
        lock (changeLock)
        {
            completionTriggers = new HashSet<string>(completion.Texts("triggerCharacters"));
            canAddToCompletion = completion.Flag("resolveProvider") ?? false;
        }
    }

    public void Stop()
    {
        Process? currentProcess;
        lock (changeLock)
        {
            isStopped = true;
            currentProcess = process;
        }
        if (currentProcess is not null)
        {
            CommandRunner.Stop(currentProcess);
        }
    }

    private void ServerStopped()
    {
        string reason;
        bool stoppedByItself;
        List<TaskCompletionSource<JsonObject>> unansweredRequests;
        lock (changeLock)
        {
            reason = lastErrorLine.Length == 0 ? $"{Name} stopped." : $"{Name} stopped: {lastErrorLine}";
            stoppedByItself = !isStopped;
            isStopped = true;
            outgoingMessages?.Complete();
            outgoingMessages = null;
            unansweredRequests = [.. waitingRequests.Values];
            waitingRequests.Clear();
        }
        foreach (TaskCompletionSource<JsonObject> request in unansweredRequests)
        {
            request.TrySetException(new CrosscodeError(reason));
        }
        if (stoppedByItself)
        {
            OnStop(reason);
        }
    }

    // MARK: Files

    public void Open(string path, string text)
    {
        lock (changeLock)
        {
            if (openFiles.ContainsKey(path))
            {
                Change(path, text);
                return;
            }
            const int firstVersion = 1;
            openFiles[path] = firstVersion;
            Tell("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = AddressOfPath(path),
                    ["languageId"] = kind.LanguageIdForPath(path),
                    ["version"] = firstVersion,
                    ["text"] = text
                }
            });
        }
    }

    /// <summary>Sends the whole text. That is less work to get right than only the change, and fast enough.</summary>
    public void Change(string path, string text)
    {
        lock (changeLock)
        {
            if (!openFiles.TryGetValue(path, out int version))
            {
                return;
            }
            openFiles[path] = version + 1;
            Tell("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = AddressOfPath(path), ["version"] = version + 1 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text })
            });
        }
    }

    public void Saved(string path)
    {
        lock (changeLock)
        {
            if (openFiles.ContainsKey(path))
            {
                Tell("textDocument/didSave", new JsonObject { ["textDocument"] = Document(path) });
            }
        }
    }

    public void Close(string path)
    {
        lock (changeLock)
        {
            if (openFiles.Remove(path))
            {
                Tell("textDocument/didClose", new JsonObject { ["textDocument"] = Document(path) });
            }
        }
    }

    /// <summary>Tells the server about files that were changed by something else than this editor.</summary>
    public void FilesChanged(IReadOnlyList<OutsideChange> changes)
    {
        var items = new JsonArray();
        foreach (OutsideChange change in changes)
        {
            items.Add(new JsonObject { ["uri"] = AddressOfPath(change.Path), ["type"] = (int)change.Kind });
        }
        Tell("workspace/didChangeWatchedFiles", new JsonObject { ["changes"] = items });
    }

    // MARK: Questions

    public async Task<ValueList<Completion>> Completions(
        string path, TextPosition position, string? typed, CancellationToken cancellationToken = default)
    {
        JsonObject question = Question(path, position);
        if (typed is not null && CompletionTriggers.Contains(typed))
        {
            const int triggerCharacterKind = 2;
            question["context"] = new JsonObject
            {
                ["triggerKind"] = triggerCharacterKind,
                ["triggerCharacter"] = typed
            };
        }
        JsonObject answer = await Ask("textDocument/completion", question, cancellationToken);
        return Completion.ReadList(answer["result"]);
    }

    /// <summary>Many servers only look up the import that a suggestion needs once the user chooses it.</summary>
    public async Task<ValueList<TextEdit>> OtherEditsFor(
        Completion completion, CancellationToken cancellationToken = default)
    {
        bool canAsk;
        lock (changeLock)
        {
            canAsk = canAddToCompletion;
        }
        if (!completion.OtherEdits.IsEmpty || !canAsk)
        {
            return completion.OtherEdits;
        }
        // The suggestion is already a part of an earlier answer, so the question needs a copy.
        var question = (JsonObject)completion.Json.DeepClone();
        JsonObject answer = await Ask("completionItem/resolve", question, cancellationToken);
        return TextEdit.ReadList(answer.Object("result")?["additionalTextEdits"]);
    }

    /// <summary>An explanation of the name at this place, or an empty text.</summary>
    public async Task<string> Hover(string path, TextPosition position, CancellationToken cancellationToken = default)
    {
        JsonObject answer = await Ask("textDocument/hover", Question(path, position), cancellationToken);
        return HoverText.Read(answer.Object("result")?["contents"]).Trim();
    }

    public async Task<CodeLocation?> Definition(
        string path, TextPosition position, CancellationToken cancellationToken = default)
    {
        JsonObject answer = await Ask("textDocument/definition", Question(path, position), cancellationToken);
        return CodeLocation.FirstIn(answer["result"]);
    }

    private static JsonObject Question(string path, TextPosition position)
    {
        return new JsonObject
        {
            ["textDocument"] = Document(path),
            ["position"] = LanguageServerJson.Write(position)
        };
    }

    private static JsonObject Document(string path)
    {
        return new JsonObject { ["uri"] = AddressOfPath(path) };
    }

    // MARK: Addresses of files

    private const string FileMark = "file://";

    /// <summary>
    /// Examples: C:\work\a b.go is file:///C:/work/a%20b.go, and /work/a.go is file:///work/a.go.
    /// A file on the network, such as \\server\work\a.go, is file://server/work/a.go.
    /// </summary>
    internal static string AddressOfPath(string path)
    {
        bool startsWithDrive = FilePaths.StartsWithDrive(path);
        bool isWindowsPath = startsWithDrive || path.StartsWith(@"\\", StringComparison.Ordinal);
        string plainPath = isWindowsPath ? FilePaths.WithWindowsSeparators(path).Replace('\\', '/') : path;

        string[] parts = plainPath.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            bool isDrive = startsWithDrive && i == 0;
            parts[i] = isDrive ? parts[i] : Uri.EscapeDataString(parts[i]);
        }
        string address = string.Join('/', parts);
        if (startsWithDrive)
        {
            return FileMark + "/" + address;
        }
        // The path of a file on the network already starts with the two slashes.
        return isWindowsPath ? "file:" + address : FileMark + address;
    }

    /// <summary>
    /// Null when the address is not a file on this computer. Servers write the drive in different ways:
    /// file:///c%3A/work and file:///C:/work both become C:\work.
    /// </summary>
    internal static string? PathOfAddress(string address)
    {
        if (!address.StartsWith(FileMark, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string escapedPath = address[FileMark.Length..];
        int end = escapedPath.IndexOfAny(['?', '#']);
        if (end >= 0)
        {
            escapedPath = escapedPath[..end];
        }
        string path = Uri.UnescapeDataString(escapedPath);
        if (path.StartsWith('/'))
        {
            string withoutSlash = path[1..];
            return FilePaths.StartsWithDrive(withoutSlash) ? FilePaths.WithWindowsSeparators(withoutSlash) : path;
        }
        // The name of a computer comes first.
        const string thisComputer = "localhost/";
        if (path.StartsWith(thisComputer, StringComparison.OrdinalIgnoreCase))
        {
            return PathOfAddress(FileMark + escapedPath[(thisComputer.Length - 1)..]);
        }
        return path.Contains('/') ? @"\\" + FilePaths.WithWindowsSeparators(path) : null;
    }

    // MARK: Messages

    /// <summary>Sends a question and waits for the answer.</summary>
    private async Task<JsonObject> Ask(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (changeLock)
        {
            if (isStopped)
            {
                throw new CrosscodeError($"{Name} is not running.");
            }
            lastRequestId += 1;
            id = lastRequestId;
            waitingRequests[id] = request;
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters
            });
        }
        using CancellationTokenRegistration cancelling = cancellationToken.Register(
            () => CancelRequest(id, cancellationToken));
        return await request.Task;
    }

    private void CancelRequest(int id, CancellationToken cancellationToken)
    {
        TaskCompletionSource<JsonObject>? request;
        lock (changeLock)
        {
            if (!waitingRequests.Remove(id, out request))
            {
                return;
            }
            Tell("$/cancelRequest", new JsonObject { ["id"] = id });
        }
        request.TrySetCanceled(cancellationToken);
    }

    /// <summary>Sends a message that gets no answer.</summary>
    private void Tell(string method, JsonObject parameters)
    {
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });
    }

    private void Send(JsonObject message)
    {
        string text = message.ToLine();
        lock (changeLock)
        {
            outgoingMessages?.TryWrite(text);
        }
    }

    private void Receive(JsonObject message)
    {
        if (message.Text("method") is not { } method)
        {
            ReceiveAnswer(message);
            return;
        }
        JsonObject parameters = message.Object("params") ?? [];
        if (message["id"] is { } id)
        {
            Answer(method, parameters, id);
        }
        else if (method == "textDocument/publishDiagnostics")
        {
            ReceiveProblems(parameters);
        }
    }

    private void ReceiveAnswer(JsonObject message)
    {
        TaskCompletionSource<JsonObject>? request;
        lock (changeLock)
        {
            if (message.Whole("id") is not { } id || !waitingRequests.Remove(id, out request))
            {
                return;
            }
        }
        if (message.Object("error") is { } error)
        {
            request.TrySetException(new CrosscodeError(error.Text("message") ?? $"{Name} could not answer."));
        }
        else
        {
            request.TrySetResult(message);
        }
    }

    /// <summary>A server can ask things too, and some wait for the answer before they go on.</summary>
    private void Answer(string method, JsonObject parameters, JsonNode id)
    {
        JsonNode? result = null;
        if (method == "workspace/configuration")
        {
            // One empty answer for each setting means: use what is normal for you.
            int settingCount = (parameters["items"] as JsonArray)?.Count ?? 0;
            result = new JsonArray(new JsonNode?[settingCount]);
        }
        else if (method == "workspace/applyEdit")
        {
            result = new JsonObject { ["applied"] = false };
        }
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
    }

    private void ReceiveProblems(JsonObject parameters)
    {
        string? path = PathOfAddress(parameters.Text("uri") ?? "");
        if (path is null)
        {
            return;
        }
        List<CodeProblem> problems = [];
        foreach (JsonObject item in parameters.Objects("diagnostics"))
        {
            if (CodeProblem.Read(item) is { } problem)
            {
                problems.Add(problem);
            }
        }
        OnProblems(path, problems.ToValueList());
    }

    // MARK: Reading and writing

    private static async Task WriteMessages(Stream input, ChannelReader<string> messages)
    {
        await foreach (string message in messages.ReadAllAsync())
        {
            try
            {
                await input.WriteAsync(MessageSplitter.Pack(message));
                await input.FlushAsync();
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                // Writing fails when the server has stopped. The end of its output reports that.
                break;
            }
        }
        CommandRunner.CloseQuietly(input);
    }

    /// <summary>Reads what the server says until it stops.</summary>
    private async Task FollowServer(Process server)
    {
        Task readingErrors = ReadErrors(server.StandardError.BaseStream);
        await ReadMessages(server.StandardOutput.BaseStream);
        await Task.WhenAny(readingErrors, Task.Delay(TimeToWaitForErrors));
        ServerStopped();
        // A server that closed its output but still runs is of no use any more.
        CommandRunner.Stop(server);
        server.Dispose();
    }

    private async Task ReadMessages(Stream output)
    {
        var splitter = new MessageSplitter();
        byte[] buffer = new byte[ReadSizeBytes];
        while (true)
        {
            int count = await ReadQuietly(output, buffer);
            if (count == 0)
            {
                return;
            }
            foreach (string message in splitter.Add(buffer.AsSpan(0, count)))
            {
                if (Json.ReadObject(message) is { } json)
                {
                    Receive(json);
                }
            }
        }
    }

    private async Task ReadErrors(Stream errorOutput)
    {
        var lines = new LineCollector(keepsText: false, line =>
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                lock (changeLock)
                {
                    lastErrorLine = line;
                }
            }
        });
        byte[] buffer = new byte[ReadSizeBytes];
        while (true)
        {
            int count = await ReadQuietly(errorOutput, buffer);
            if (count == 0)
            {
                lines.Finish();
                return;
            }
            lines.Add(buffer.AsSpan(0, count));
        }
    }

    /// <summary>Zero at the end, and also when the server is gone in the middle of its output.</summary>
    private static async Task<int> ReadQuietly(Stream stream, byte[] buffer)
    {
        try
        {
            return await stream.ReadAsync(buffer);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return 0;
        }
    }
}

/// <summary>The numbers are the ones that language servers use.</summary>
public enum OutsideChangeKind
{
    Created = 1,
    Changed = 2,
    Deleted = 3
}

/// <summary>A file that was changed outside this editor. The path is a full one.</summary>
public sealed record OutsideChange(string Path, OutsideChangeKind Kind)
{
    /// <summary>Compares the dates of all files with those from an earlier moment.</summary>
    public static ValueList<OutsideChange> Find(
        IReadOnlyDictionary<string, DateTimeOffset> oldDates, IReadOnlyDictionary<string, DateTimeOffset> newDates,
        string folder)
    {
        List<OutsideChange> changes = [];
        foreach ((string path, DateTimeOffset date) in newDates)
        {
            string fullPath = FilePaths.InFolder(folder, path);
            if (!oldDates.TryGetValue(path, out DateTimeOffset oldDate))
            {
                changes.Add(new OutsideChange(fullPath, OutsideChangeKind.Created));
            }
            else if (oldDate != date)
            {
                changes.Add(new OutsideChange(fullPath, OutsideChangeKind.Changed));
            }
        }
        foreach (string path in oldDates.Keys)
        {
            if (!newDates.ContainsKey(path))
            {
                changes.Add(new OutsideChange(FilePaths.InFolder(folder, path), OutsideChangeKind.Deleted));
            }
        }
        return changes.ToValueList();
    }
}

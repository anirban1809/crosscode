using System.Text.Json.Nodes;

namespace Crosscode.Core;

/// <summary>
/// Sends one message to an agent that speaks ACP, and handles everything until the reply is complete.
///
/// Both sides write one JSON object per line. Crosscode sends a request, waits for its answer, and
/// then sends the next one. In between, the agent reports what it does and asks for permission.
/// </summary>
internal sealed class AcpConversation
{
    /// <summary>
    /// Each step is one request. Its contents can depend on the answers to the steps before it.
    /// </summary>
    private abstract record Step
    {
        public sealed record Initialize : Step;
        public sealed record SignIn : Step;
        public sealed record OpenSession : Step;
        public sealed record ChooseModel : Step;
        public sealed record ChooseEffort : Step;
        public sealed record ChooseMode : Step;
        public sealed record ChangeSetting(AcpSetting Setting) : Step;
        public sealed record SendMessage(JsonArray Parts) : Step;
    }

    private sealed record Request(string Method, JsonObject Parameters);

    /// <summary>How far a tool is, as far as the user can see.</summary>
    private enum ToolStage
    {
        NotShown,
        Shown,
        Finished,
        /// <summary>Shown in another way, so the tool itself stays out of the conversation.</summary>
        Hidden
    }

    private const int ProtocolVersion = 1;
    /// <summary>
    /// Some agents end their turn when something is refused. Crosscode then asks them to go on
    /// without that, but not forever.
    /// </summary>
    private const int MaxRefusalsToContinueAfter = 3;
    private const int MaxOutputCharacters = 4_000;
    /// <summary>The protocol uses this number for "Authentication required".</summary>
    private const int SignInErrorCode = -32000;
    /// <summary>The protocol uses this number for "Method not found".</summary>
    private const int UnknownRequestCode = -32601;
    private const string NormalStopReason = "end_turn";
    /// <summary>How a turn ends when an agent stops because something was refused.</summary>
    private const string StoppedReason = "cancelled";

    private const string ModelCategory = "model";
    private const string EffortCategory = "thought_level";
    private const string ModeCategory = "mode";

    private const string RequestToOnlyAnswer = "Only answer this. Do not change any files.\n\n";
    private const string RequestToContinue =
        "That was not allowed, so do not make that change or run that command in another way. "
        + "Continue my last request without it. You can still read files. "
        + "Say so if something can't be done.";
    private const string RequestToStart = "I agree with the plan. Start with it now.";

    private readonly ChatTurn turn;
    private readonly IAcpRules rules;
    private readonly ReplyBuilder builder;
    private readonly Action<ChatEvent> onEvent;
    private readonly CancellationToken cancellationToken;

    /// <summary>
    /// Output arrives on one thread and the user's answers on another, so a lock protects these values.
    /// </summary>
    private readonly Lock changeLock = new();
    private PermissionMode mode;
    /// <summary>
    /// Stays true after the user agrees to the plan, because the agent can write about it again.
    /// </summary>
    private readonly bool startedWithPlanning;
    private Step currentStep = new Step.Initialize();
    private readonly Queue<Step> nextSteps;
    private int lastRequestId;
    /// <summary>What the agent can do, in its own words. Null when it did not say.</summary>
    private JsonObject? abilities;
    /// <summary>The ids of the ways to sign in that the agent offers.</summary>
    private List<string> signInMethods = [];
    /// <summary>
    /// The settings that the agent offers, such as its models. They can change with the model.
    /// </summary>
    private List<JsonObject> settings = [];
    private bool offersModes;
    private bool isWaitingForModels;
    private bool hasWaitedForModels;
    /// <summary>Null when no message is open. Empty when the agent does not number its messages.</summary>
    private string? openMessageId;
    private string openMessage = "";
    private readonly Dictionary<string, AcpToolCall> toolCalls = [];
    /// <summary>What the conversation says about each tool, by the id of the tool.</summary>
    private readonly Dictionary<string, string> shownTitles = [];
    private readonly Dictionary<string, ToolStage> toolStages = [];
    /// <summary>True when there is a plan, or when the agent tried to start with the work.</summary>
    private bool isReadyToStart;
    private bool stoppedAfterRefusal;
    private int refusalsContinuedAfter;
    private bool hasFinished;

    /// <param name="turn">What the agent has to do.</param>
    /// <param name="mode">The one that really counts for this agent, not always the one that the user chose.</param>
    /// <param name="rules">What is special about this agent.</param>
    /// <param name="builder">Gets the details of the reply.</param>
    /// <param name="onEvent">Hears what the agent does, on a background thread.</param>
    /// <param name="cancellationToken">Takes back an open question when the work is stopped.</param>
    public AcpConversation(
        ChatTurn turn, PermissionMode mode, IAcpRules rules, ReplyBuilder builder, Action<ChatEvent> onEvent,
        CancellationToken cancellationToken = default)
    {
        this.turn = turn;
        this.mode = mode;
        startedWithPlanning = mode == PermissionMode.Plan;
        this.rules = rules;
        this.builder = builder;
        this.onEvent = onEvent;
        this.cancellationToken = cancellationToken;
        JsonArray message = MakeMessage(turn, rules.Instruction(mode), rules.AgentName);
        nextSteps = new Queue<Step>([
            new Step.SignIn(), new Step.OpenSession(),
            // The model comes before the effort, because each model has its own levels.
            new Step.ChooseModel(), new Step.ChooseEffort()
        ]);
        AddModeSteps();
        nextSteps.Enqueue(new Step.SendMessage(message));
    }

    public LiveInput Input { get; } = new();

    /// <summary>
    /// Starts the program, and returns when the reply is complete.
    /// The builder then has the details of the reply, or the problem.
    /// </summary>
    public static async Task<CommandResult> Run(
        ChatTurn turn, PermissionMode mode, IAcpRules rules, string program, IReadOnlyList<string> arguments,
        ReplyBuilder builder, Action<ChatEvent> onEvent, CancellationToken cancellationToken = default)
    {
        var conversation = new AcpConversation(turn, mode, rules, builder, onEvent, cancellationToken);
        var request = new CommandRequest(program, arguments, turn.Folder)
        {
            Input = conversation.MakeFirstLine(),
            ExtraEnvironment = turn.ExtraEnvironment
        };
        CommandResult result = await CommandRunner.Run(
            request, conversation.Input, keepsOutput: true, conversation.Read, cancellationToken);
        if (!conversation.IsFinished && builder.Problem is null && result.ExitCode == 0)
        {
            builder.Problem = "it ended before it was done";
        }
        return result;
    }

    /// <summary>False when the program ended before the reply was complete.</summary>
    public bool IsFinished
    {
        get
        {
            lock (changeLock)
            {
                return hasFinished;
            }
        }
    }

    // Requests

    /// <summary>The program reads this when it starts. The other requests follow one by one.</summary>
    public string MakeFirstLine()
    {
        var parameters = new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["clientCapabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "crosscode", ["version"] = "0.1" }
        };
        lock (changeLock)
        {
            return MakeRequestLine(new Request("initialize", parameters));
        }
    }

    /// <summary>Adds what has to change when the mode changes.</summary>
    private void AddModeSteps()
    {
        nextSteps.Enqueue(new Step.ChooseMode());
        foreach (AcpSetting setting in rules.Settings(mode, turn.CanEditFiles))
        {
            nextSteps.Enqueue(new Step.ChangeSetting(setting));
        }
    }

    /// <summary>Goes to the next step that needs a request.</summary>
    private void ContinueWithNextStep()
    {
        while (nextSteps.Count > 0)
        {
            if (nextSteps.Peek() is Step.ChooseModel && ShouldWaitForModels)
            {
                // This step stays the next one until the wait is over.
                _ = WaitForModels();
                return;
            }
            currentStep = nextSteps.Dequeue();
            Request? request;
            try
            {
                request = MakeRequest(currentStep);
            }
            catch (CrosscodeError error)
            {
                StopBecause(error.Message);
                return;
            }
            if (request is not null)
            {
                Input.Send(MakeRequestLine(request));
                return;
            }
        }
    }

    private bool ShouldWaitForModels
    {
        get
        {
            bool hasChoice = turn.ModelId is not null || turn.Effort is not null;
            return hasChoice && !hasWaitedForModels && !rules.HasLoadedModels(settings);
        }
    }

    /// <summary>ReadUpdate goes on earlier when the models arrive.</summary>
    private async Task WaitForModels()
    {
        isWaitingForModels = true;
        await Task.Delay(rules.TimeToWaitForModels);
        lock (changeLock)
        {
            StopWaitingForModels();
        }
    }

    /// <summary>
    /// Goes on with the model, also when the time is up. Without a setting for it, that step then stops the work.
    /// </summary>
    private void StopWaitingForModels()
    {
        if (!isWaitingForModels)
        {
            return;
        }
        isWaitingForModels = false;
        hasWaitedForModels = true;
        ContinueWithNextStep();
    }

    /// <summary>Null when there is nothing to do in this step.</summary>
    private Request? MakeRequest(Step step)
    {
        switch (step)
        {
            case Step.SignIn:
                return MakeSignInRequest();
            case Step.OpenSession:
                return MakeSessionRequest();
            case Step.ChooseModel:
                return MakeModelRequest();
            case Step.ChooseEffort:
                return MakeEffortRequest();
            case Step.ChooseMode:
                return MakeModeRequest();
            case Step.ChangeSetting change:
                bool isOffered = settings.Any(setting => setting.Text("id") == change.Setting.Id);
                // Another version of the agent may not have this setting.
                return isOffered ? MakeSettingRequest(change.Setting.Id, change.Setting.Value) : null;
            case Step.SendMessage message:
                return new Request("session/prompt", new JsonObject { ["prompt"] = message.Parts });
            default:
                // The first one is already sent when the program starts.
                return null;
        }
    }

    private Request? MakeSignInRequest()
    {
        string? method = rules.SavedSignInMethods.FirstOrDefault(signInMethods.Contains);
        if (method is null)
        {
            // Most agents use their saved sign-in without being told.
            return null;
        }
        return new Request("authenticate", new JsonObject
        {
            ["methodId"] = method,
            // Without this, the agent could open a page in the browser.
            ["_meta"] = new JsonObject { ["headless"] = true }
        });
    }

    private Request MakeSessionRequest()
    {
        bool canReadPictures = abilities.Object("promptCapabilities").Flag("image") ?? false;
        if (turn.ImagePaths.Count > 0 && !canReadPictures)
        {
            throw new CrosscodeError("it can't read pictures");
        }

        var parameters = new JsonObject { ["cwd"] = turn.Folder, ["mcpServers"] = new JsonArray() };
        if (turn.SessionId is null)
        {
            return new Request("session/new", parameters);
        }
        parameters["sessionId"] = turn.SessionId;
        if (abilities.Object("sessionCapabilities").Object("resume") is not null)
        {
            return new Request("session/resume", parameters);
        }
        if (abilities.Flag("loadSession") == true)
        {
            // This also repeats the whole conversation. ReadUpdate leaves that out.
            return new Request("session/load", parameters);
        }
        throw new CrosscodeError("it can't continue an earlier conversation");
    }

    private Request? MakeModelRequest()
    {
        if (turn.ModelId is null)
        {
            return null;
        }
        // Another model could cost more, so do not go on without the right one.
        string? settingId = SettingId(ModelCategory);
        if (settingId is null)
        {
            if (hasWaitedForModels)
            {
                throw new CrosscodeError(
                    "it could not load its models. Check your internet connection, then try again");
            }
            throw new CrosscodeError("it does not let Crosscode choose the model");
        }
        return MakeSettingRequest(settingId, turn.ModelId);
    }

    private Request? MakeEffortRequest()
    {
        // Without this setting, the agent has only one level.
        string? settingId = SettingId(EffortCategory);
        if (turn.Effort is null || settingId is null || !CanChoose(turn.Effort.Id, EffortCategory))
        {
            return null;
        }
        return MakeSettingRequest(settingId, turn.Effort.Id);
    }

    private Request? MakeModeRequest()
    {
        string? modeId = rules.ModeId(mode);
        if (modeId is null)
        {
            return null;
        }
        // Newer agents offer their modes as a setting. Many do both, so that older apps still work.
        if (offersModes || rules.HidesItsModes)
        {
            return new Request("session/set_mode", new JsonObject { ["modeId"] = modeId });
        }
        if (SettingId(ModeCategory) is { } settingId)
        {
            return MakeSettingRequest(settingId, modeId);
        }
        // The mode is about permissions, so do not go on without it.
        throw new CrosscodeError($"it does not offer the mode \"{mode.Label()}\"");
    }

    private static Request MakeSettingRequest(string settingId, string value)
    {
        return new Request("session/set_config_option", new JsonObject { ["configId"] = settingId, ["value"] = value });
    }

    /// <summary>
    /// Agents choose the ids of their settings, but the categories are the same for all.
    /// Null when the agent has no such setting.
    /// </summary>
    private string? SettingId(string category) => FindSetting(category).Text("id");

    private JsonObject? FindSetting(string category)
    {
        return settings.FirstOrDefault(setting => setting.Text("category") == category);
    }

    /// <summary>False only when the agent lists its choices and this one is not among them.</summary>
    private bool CanChoose(string value, string category)
    {
        List<string> values = [];
        foreach (JsonObject choice in FindSetting(category).Objects("options"))
        {
            if (choice.Text("value") is { } choiceValue)
            {
                values.Add(choiceValue);
            }
        }
        // Some agents put their choices in groups, and then there are no values here.
        return values.Count == 0 || values.Contains(value);
    }

    private static JsonArray MakeMessage(ChatTurn turn, string? instruction, string agentName)
    {
        string text = turn.MessageWithChecklistRequest;
        if (instruction is not null)
        {
            text = instruction + "\n\n" + text;
        }
        if (!turn.CanEditFiles)
        {
            // Crosscode refuses every edit in this case. Saying so up front saves the agent from trying.
            text = RequestToOnlyAnswer + text;
        }
        JsonArray parts = MakeTextMessage(text);
        foreach (string path in turn.ImagePaths)
        {
            ImageFileType? fileType = ImageFileTypes.FromRawValue(Path.GetExtension(path).TrimStart('.'));
            if (fileType is null)
            {
                throw new CrosscodeError($"{agentName} can't read the picture {Path.GetFileName(path)}.");
            }
            parts.Add(new JsonObject
            {
                ["type"] = "image",
                ["mimeType"] = fileType.Value.MediaType(),
                ["data"] = Convert.ToBase64String(File.ReadAllBytes(path))
            });
        }
        return parts;
    }

    private static JsonArray MakeTextMessage(string text)
    {
        return [new JsonObject { ["type"] = "text", ["text"] = text }];
    }

    private string MakeRequestLine(Request request)
    {
        lastRequestId += 1;
        JsonObject parameters = request.Parameters;
        if (builder.SessionId is not null)
        {
            parameters["sessionId"] = builder.SessionId;
        }
        return MakeLine(new JsonObject
        {
            ["id"] = lastRequestId, ["method"] = request.Method, ["params"] = parameters
        });
    }

    private static string MakeLine(JsonObject message)
    {
        message["jsonrpc"] = "2.0";
        return message.ToLine() + "\n";
    }

    // Reading the output

    public void Read(string line)
    {
        JsonObject? message = Json.ReadObject(line);
        if (message is null)
        {
            return;
        }
        lock (changeLock)
        {
            JsonObject? parameters = message.Object("params");
            JsonNode? id = message["id"];
            string? method = message.Text("method");
            switch (method)
            {
                case "session/update":
                    ReadUpdate(parameters);
                    break;
                case "session/request_permission":
                    if (id is not null)
                    {
                        AnswerPermission(parameters, id);
                    }
                    break;
                case null:
                    if (message.Whole("id") == lastRequestId)
                    {
                        ReadAnswer(message);
                    }
                    break;
                default:
                    ReadOtherRequest(method, parameters, id);
                    break;
            }
        }
    }

    private void ReadOtherRequest(string method, JsonObject? parameters, JsonNode? id)
    {
        if (rules.ReadPlanFromRequest(method, parameters) is { } plan)
        {
            ShowFinishedPlan(plan);
        }
        if (id is null)
        {
            return;
        }
        // Without an answer, the agent would wait forever.
        var error = new JsonObject
        {
            ["code"] = UnknownRequestCode, ["message"] = "Crosscode does not support this request."
        };
        Input.Send(MakeLine(new JsonObject { ["id"] = id.DeepClone(), ["error"] = error }));
    }

    private void ReadAnswer(JsonObject message)
    {
        if (message.Object("error") is { } error)
        {
            bool needsSignIn = error.Whole("code") == SignInErrorCode || currentStep is Step.SignIn;
            if (needsSignIn)
            {
                builder.HarnessToSignIn = rules.HarnessToSignIn;
            }
            StopBecause(error.Text("message") ?? "it did not say why");
            return;
        }
        JsonObject? result = message.Object("result");
        ReadSettings(result);

        switch (currentStep)
        {
            case Step.Initialize:
                int version = result.Whole("protocolVersion") ?? ProtocolVersion;
                if (version != ProtocolVersion)
                {
                    StopBecause($"Crosscode does not support version {version} of its protocol");
                    return;
                }
                abilities = result.Object("agentCapabilities");
                signInMethods = ReadSignInMethods(result);
                if (rules.SignInMethodWhenSignedOut is { } method && signInMethods.Contains(method))
                {
                    // The next requests would fail too, but not always with an error about signing in.
                    builder.HarnessToSignIn = rules.HarnessToSignIn;
                    StopBecause("nobody is signed in");
                    return;
                }
                break;
            case Step.OpenSession:
                // The id is only in the answer when the conversation is new.
                string? sessionId = result.Text("sessionId") ?? turn.SessionId;
                if (sessionId is null)
                {
                    StopBecause("it did not start a conversation");
                    return;
                }
                builder.SessionId = sessionId;
                offersModes = result.Object("modes") is not null;
                break;
            case Step.SendMessage:
                FinishTurn(result.Text("stopReason") ?? NormalStopReason);
                return;
        }
        ContinueWithNextStep();
    }

    private static List<string> ReadSignInMethods(JsonObject? result)
    {
        List<string> ids = [];
        foreach (JsonObject method in result.Objects("authMethods"))
        {
            if (method.Text("id") is { } id)
            {
                ids.Add(id);
            }
        }
        return ids;
    }

    private void ReadSettings(JsonObject? message)
    {
        if (message?["configOptions"] is not JsonArray)
        {
            return;
        }
        List<JsonObject> newSettings = message.Objects("configOptions");
        // The answer that opens a conversation can be older than an update that arrived before it.
        bool losesModels = rules.HasLoadedModels(settings) && !rules.HasLoadedModels(newSettings);
        if (!losesModels)
        {
            settings = newSettings;
        }
    }

    /// <summary>
    /// The agent has nothing more to say. Finds out if that is the end, or if there is more to do.
    /// </summary>
    private void FinishTurn(string stopReason)
    {
        FinishMessage();
        // Crosscode only stops a turn when there is a plan. Otherwise, this happens after it refused something.
        bool stoppedBecauseOfRefusal = stopReason == StoppedReason && (stoppedAfterRefusal || isReadyToStart);
        if (stopReason != NormalStopReason && !stoppedBecauseOfRefusal)
        {
            StopBecause($"it could not finish its answer ({stopReason})");
        }
        else if (isReadyToStart && mode == PermissionMode.Plan && turn.Permissions.AskUser is { } askUser)
        {
            _ = AskAboutPlan(askUser);
        }
        else if (stoppedAfterRefusal && refusalsContinuedAfter < MaxRefusalsToContinueAfter)
        {
            refusalsContinuedAfter += 1;
            stoppedAfterRefusal = false;
            nextSteps.Enqueue(new Step.SendMessage(MakeTextMessage(RequestToContinue)));
            ContinueWithNextStep();
        }
        else
        {
            Finish();
        }
    }

    private void StopBecause(string problem)
    {
        builder.Problem = problem;
        Finish();
    }

    /// <summary>The program ends when its input closes.</summary>
    private void Finish()
    {
        hasFinished = true;
        Input.Close();
    }

    private void ReadUpdate(JsonObject? parameters)
    {
        // Helpers that the agent starts have their own conversation. Only show the main one.
        // Until the conversation is open, its id is not known yet, and there are no helpers.
        bool isMainConversation = builder.SessionId is null || parameters.Text("sessionId") == builder.SessionId;
        JsonObject? update = parameters.Object("update");
        if (update is null || !isMainConversation)
        {
            return;
        }
        ReadSettings(update);
        if (isWaitingForModels && rules.HasLoadedModels(settings))
        {
            StopWaitingForModels();
        }
        // Before Crosscode sends its message, the agent can only repeat what the user has already seen.
        if (currentStep is not Step.SendMessage)
        {
            return;
        }
        switch (update.Text("sessionUpdate"))
        {
            case "agent_message_chunk":
                AddText(update.Object("content").Text("text") ?? "", update.Text("messageId") ?? "");
                break;
            case "tool_call":
            case "tool_call_update":
                ReadToolCall(update);
                break;
            case "plan":
                // The protocol calls this a plan, but it is a checklist that changes during the work.
                if (Checklist.Read(update.Objects("entries")) is { } checklist)
                {
                    FinishMessage();
                    onEvent(new ChatEvent.ChecklistChanged(checklist));
                }
                break;
            case "usage_update":
                int usedTokens = update.Whole("used") ?? 0;
                int maxTokens = update.Whole("size") ?? 0;
                if (usedTokens > 0 && maxTokens > 0)
                {
                    builder.ContextUsage = new ContextUsage(usedTokens, maxTokens);
                }
                break;
            // Other updates carry details that Crosscode does not show.
        }
    }

    // Messages

    private void AddText(string text, string messageId)
    {
        stoppedAfterRefusal = false;
        if (messageId != openMessageId)
        {
            FinishMessage();
            openMessageId = messageId;
        }
        // Messages after a tool start with empty lines.
        string newText = openMessage.Length == 0 ? text.TrimStart() : text;
        if (newText.Length > 0)
        {
            openMessage += newText;
            onEvent(new ChatEvent.TextAdded(newText));
        }
    }

    private void FinishMessage()
    {
        if (openMessage.Length > 0)
        {
            onEvent(new ChatEvent.TextFinished(openMessage));
        }
        openMessage = "";
        openMessageId = null;
    }

    // Tools

    private void ReadToolCall(JsonObject update)
    {
        AcpToolCall? toolCall = RememberToolCall(update);
        if (toolCall is null)
        {
            return;
        }
        if (toolStages[toolCall.Id] == ToolStage.NotShown)
        {
            // OpenCode first says only that there will be a command, and then which one.
            bool isMissingCommand = toolCall.Kind == "execute" && toolCall.Input[rules.CommandField] is null;
            if (toolCall.HasNoDetailsYet || (toolCall.IsWaiting && isMissingCommand))
            {
                return;
            }
            Show(toolCall);
        }
        if (toolStages[toolCall.Id] == ToolStage.Shown && toolCall.IsFinished)
        {
            toolStages[toolCall.Id] = ToolStage.Finished;
            if (openMessageId == "")
            {
                // Without message ids, this is the only sign that the next text is a new message.
                FinishMessage();
            }
            string output = toolCall.Output.First(MaxOutputCharacters);
            // Some agents only send the changed text when the edit is done.
            string title = Describe(toolCall, rules).Title;
            bool hasNewTitle = toolCall.Kind == "edit" && title != shownTitles[toolCall.Id];
            onEvent(new ChatEvent.ToolFinished(
                toolCall.Id, output, toolCall.HasFailed, hasNewTitle ? title : null));
        }
    }

    /// <summary>
    /// Adds the new details to what is already known about the tool, and returns everything.
    /// Null when the agent did not say which tool this is about.
    /// </summary>
    private AcpToolCall? RememberToolCall(JsonObject newFields)
    {
        string? id = newFields.Text("toolCallId");
        if (id is null)
        {
            return null;
        }
        AcpToolCall knownCall = toolCalls.GetValueOrDefault(id) ?? new AcpToolCall(id, new JsonObject());
        AcpToolCall toolCall = knownCall.Adding(newFields);
        toolCalls[id] = toolCall;
        toolStages.TryAdd(id, ToolStage.NotShown);
        return toolCall;
    }

    private void Show(AcpToolCall toolCall)
    {
        FinishMessage();
        stoppedAfterRefusal = false;
        if (rules.IsPlanTool(toolCall))
        {
            toolStages[toolCall.Id] = ToolStage.Hidden;
            return;
        }
        string? plan = startedWithPlanning ? rules.ReadPlan(toolCall) : null;
        if (plan is not null)
        {
            // The plan goes into a file outside the project, so show it in the conversation instead.
            toolStages[toolCall.Id] = ToolStage.Hidden;
            isReadyToStart = true;
            onEvent(new ChatEvent.TextFinished(plan));
            if (rules.StartsWithoutAskingAboutPlan)
            {
                StopTurn();
            }
            return;
        }
        toolStages[toolCall.Id] = ToolStage.Shown;
        ToolUse tool = Describe(toolCall, rules);
        shownTitles[toolCall.Id] = tool.Title;
        onEvent(new ChatEvent.ToolStarted(tool));
    }

    /// <summary>
    /// Asks the agent to stop with what it does. It then ends its turn, and the conversation can go on.
    /// </summary>
    private void StopTurn()
    {
        var parameters = new JsonObject { ["sessionId"] = builder.SessionId };
        Input.Send(MakeLine(new JsonObject { ["method"] = "session/cancel", ["params"] = parameters }));
    }

    /// <summary>
    /// The agent has written its plan. It gets no answer here, so its turn ends. Crosscode then asks the user.
    /// </summary>
    private void ShowFinishedPlan(string plan)
    {
        FinishMessage();
        isReadyToStart = true;
        if (plan.Length > 0)
        {
            onEvent(new ChatEvent.TextFinished(plan));
        }
    }

    internal static ToolUse Describe(AcpToolCall toolCall, IAcpRules rules)
    {
        string id = toolCall.Id;
        string title = toolCall.Title ?? "Used a tool";
        bool hasFile = toolCall.FilePath.Length > 0;
        switch (toolCall.Kind)
        {
            case "read" when hasFile:
                return new ToolUse(id, ToolUseKind.Read, $"Read {toolCall.FileName}");
            case "edit" when hasFile:
                return new ToolUse(id, ToolUseKind.Edit, DescribeEdit(toolCall, rules));
            case "execute":
                string? summary = toolCall.Input.Text(rules.SummaryField);
                if (toolCall.Input.Text(rules.CommandField) is not { } command)
                {
                    return new ToolUse(id, ToolUseKind.Command, TextTools.Shorten(summary ?? title), title);
                }
                string commandTitle = TextTools.Shorten(summary ?? CommandSummary.Describe(command));
                return new ToolUse(id, ToolUseKind.Command, commandTitle, command);
            case "search":
                return new ToolUse(id, ToolUseKind.Search, TextTools.Shorten(title));
            default:
                return new ToolUse(id, ToolUseKind.Other, TextTools.Shorten(title));
        }
    }

    private static string DescribeEdit(AcpToolCall toolCall, IAcpRules rules)
    {
        return rules.ReadFileChange(toolCall) is { } change
            ? EditSummary.Describe(toolCall.FileName, change.OldText, change.NewText)
            : $"Edited {toolCall.FileName}";
    }

    // Permissions

    private void AnswerPermission(JsonObject? parameters, JsonNode id)
    {
        List<JsonObject> options = parameters.Objects("options");
        // The question often leaves out what the agent has already said about the tool.
        JsonObject newFields = parameters.Object("toolCall") ?? new JsonObject();
        AcpToolCall toolCall = RememberToolCall(newFields) ?? new AcpToolCall("", newFields);

        // Crosscode can only show questions that the user can refuse. Agents can also ask what to do next,
        // and then every answer allows something.
        bool canBeRefused = options.Count == 0 || options.Any(IsRefusal);
        if (!canBeRefused)
        {
            SendDecision(PermissionAnswer.Deny, options, id);
            return;
        }

        bool changesFiles = toolCall.ChangesFiles || rules.IsAboutChangedFiles(parameters);
        if (mode == PermissionMode.Plan && changesFiles)
        {
            isReadyToStart = true;
        }
        if (AnswerWithoutAsking(toolCall, changesFiles) is { } knownAnswer)
        {
            SendDecision(knownAnswer, options, id);
            return;
        }
        if (turn.Permissions.AskUser is null)
        {
            SendDecision(PermissionAnswer.Deny, options, id);
            return;
        }
        // Agents count from the same number in every conversation. Crosscode shows questions from
        // several conversations at once, so each question needs an id that no other one has.
        PermissionRequest question = MakeQuestion(toolCall, Guid.NewGuid().ToString(), rules);
        _ = AskUser(turn.Permissions.AskUser, question, options, id);
    }

    private static bool IsRefusal(JsonObject option)
    {
        string kind = option.Text("kind") ?? "";
        return kind.StartsWith("reject", StringComparison.Ordinal);
    }

    private async Task AskUser(
        PermissionHandler askUser, PermissionRequest question, List<JsonObject> options, JsonNode id)
    {
        PermissionAnswer answer = await GetAnswer(askUser, question);
        lock (changeLock)
        {
            SendDecision(answer, options, id);
        }
    }

    /// <summary>
    /// Waits on another thread, so that the agent's output can still be read. A question that could not
    /// be shown counts as refused, because the agent would otherwise wait forever.
    /// </summary>
    private async Task<PermissionAnswer> GetAnswer(PermissionHandler askUser, PermissionRequest question)
    {
        try
        {
            return await Task.Run(() => askUser(question, cancellationToken), CancellationToken.None);
        }
        catch (Exception)
        {
            return PermissionAnswer.Deny;
        }
    }

    /// <summary>
    /// The answer that the user has already given by choosing a mode. Null when only the user can decide.
    /// </summary>
    private PermissionAnswer? AnswerWithoutAsking(AcpToolCall toolCall, bool changesFiles)
    {
        if (mode == PermissionMode.DontAsk)
        {
            return PermissionAnswer.Deny;
        }
        if (changesFiles && (!turn.CanEditFiles || mode == PermissionMode.Plan))
        {
            return PermissionAnswer.Deny;
        }
        if (rules.HasModesForFewerQuestions)
        {
            // The agent has already left out the questions that the mode answers.
            return null;
        }
        if (mode == PermissionMode.BypassPermissions)
        {
            return PermissionAnswer.Allow;
        }
        if (mode == PermissionMode.AcceptEdits && toolCall.IsEditInside(turn.Folder))
        {
            return PermissionAnswer.Allow;
        }
        return null;
    }

    private void SendDecision(PermissionAnswer answer, List<JsonObject> options, JsonNode id)
    {
        if (answer == PermissionAnswer.Deny)
        {
            stoppedAfterRefusal = true;
        }
        // The other kinds, such as "allow_always", would also decide about later questions.
        string wantedKind = answer == PermissionAnswer.Allow ? "allow_once" : "reject_once";
        JsonObject? option = options.FirstOrDefault(option => option.Text("kind") == wantedKind);
        var outcome = new JsonObject { ["outcome"] = "cancelled" };
        if (option?["optionId"] is { } optionId)
        {
            outcome = new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId.DeepClone() };
        }
        var result = new JsonObject { ["outcome"] = outcome };
        Input.Send(MakeLine(new JsonObject { ["id"] = id.DeepClone(), ["result"] = result }));
    }

    private async Task AskAboutPlan(PermissionHandler askUser)
    {
        var question = new PermissionRequest(
            Guid.NewGuid().ToString(), PermissionRequestKind.Plan, "Start with this plan?",
            "It can then edit files without asking.");
        PermissionAnswer answer = await GetAnswer(askUser, question);
        lock (changeLock)
        {
            if (answer == PermissionAnswer.Deny)
            {
                Finish();
                return;
            }
            // The user has agreed to the whole plan, so do not ask again for each edit.
            mode = PermissionMode.AcceptEdits;
            AddModeSteps();
            nextSteps.Enqueue(new Step.SendMessage(MakeTextMessage(RequestToStart)));
            ContinueWithNextStep();
        }
    }

    /// <summary>
    /// Turns a question from the agent into one for the user.
    /// The details are never cut short, because the user decides based on them.
    /// </summary>
    internal static PermissionRequest MakeQuestion(AcpToolCall toolCall, string id, IAcpRules rules)
    {
        string title = toolCall.Title ?? "Use a tool";
        string summary = toolCall.Input.Text(rules.SummaryField) ?? "";

        string? command = toolCall.Input.Text(rules.CommandField);
        if (toolCall.Kind == "execute" && command is not null)
        {
            return new PermissionRequest(id, PermissionRequestKind.Command, "Run this command?", summary, command);
        }
        if (toolCall.Kind == "edit" && rules.ReadFileChange(toolCall) is { } change)
        {
            return MakeEditQuestion(toolCall, change, id);
        }
        // Show everything that is known when the question has another form.
        string details = ClaudePermissions.PlainTextOf(toolCall.Input);
        return new PermissionRequest(id, PermissionRequestKind.Other, $"{title}?", summary, details);
    }

    private static PermissionRequest MakeEditQuestion(AcpToolCall toolCall, AcpFileChange change, string id)
    {
        if (change.OldText.Length == 0)
        {
            return new PermissionRequest(
                id, PermissionRequestKind.Edit, $"Write {toolCall.FileName}?", toolCall.FilePath, change.NewText);
        }
        List<string> lines = [
            .. ClaudePermissions.MarkLines(change.OldText, "-"), .. ClaudePermissions.MarkLines(change.NewText, "+")
        ];
        return new PermissionRequest(
            id, PermissionRequestKind.Edit, $"Edit {toolCall.FileName}?", toolCall.FilePath, string.Join("\n", lines));
    }
}

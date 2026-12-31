import Foundation

/// Sends one message to an agent that speaks ACP, and handles everything until the reply is complete.
///
/// Both sides write one JSON object per line. Crosscode sends a request, waits for its answer, and
/// then sends the next one. In between, the agent reports what it does and asks for permission.
final class ACPConversation: @unchecked Sendable {
    /// Each step is one request. Its contents can depend on the answers to the steps before it.
    private enum Step {
        case initialize
        case signIn
        case openSession
        case chooseModel
        case chooseEffort
        case chooseMode
        case changeSetting(ACPSetting)
        case sendMessage([[String: Any]])
    }

    private struct Request {
        var method: String
        var parameters: [String: Any]
    }

    /// How far a tool is, as far as the user can see.
    private enum ToolStage {
        case notShown
        case shown
        case finished
        /// Shown in another way, so the tool itself stays out of the conversation.
        case hidden
    }

    private static let protocolVersion = 1
    /// Some agents end their turn when something is refused. Crosscode then asks them to go on
    /// without that, but not forever.
    private static let maxRefusalsToContinueAfter = 3
    private static let maxOutputCharacters = 4_000
    /// The protocol uses this number for "Authentication required".
    private static let signInErrorCode = -32000
    /// The protocol uses this number for "Method not found".
    private static let unknownRequestCode = -32601
    /// How a turn ends when an agent stops because something was refused.
    private static let stoppedReason = "cancelled"
    private static let requestToOnlyAnswer = "Only answer this. Do not change any files.\n\n"
    private static let requestToContinue = """
        That was not allowed, so do not make that change or run that command in another way. \
        Continue my last request without it. You can still read files. \
        Say so if something can't be done.
        """
    private static let requestToStart = "I agree with the plan. Start with it now."

    let input = LiveInput()
    private let turn: ChatTurn
    private let rules: ACPRules
    private let builder: ReplyBuilder
    private let onEvent: @Sendable (ChatEvent) -> Void

    /// Output arrives on one thread and the user's answers on another, so a lock protects these values.
    private let lock = NSRecursiveLock()
    private var mode: PermissionMode
    /// Stays true after the user agrees to the plan, because the agent can write about it again.
    private let startedWithPlanning: Bool
    private var currentStep = Step.initialize
    private var nextSteps: [Step]
    private var lastRequestID = 0
    /// What the agent can do, in its own words.
    private var abilities: [String: Any] = [:]
    /// The ids of the ways to sign in that the agent offers.
    private var signInMethods: [String] = []
    /// The settings that the agent offers, such as its models. They can change with the model.
    private var settings: [[String: Any]] = []
    private var offersModes = false
    private var isWaitingForModels = false
    private var hasWaitedForModels = false
    /// Nil when no message is open. Empty when the agent does not number its messages.
    private var openMessageID: String?
    private var openMessage = ""
    private var toolCalls: [String: ACPToolCall] = [:]
    /// What the conversation says about each tool, by the id of the tool.
    private var shownTitles: [String: String] = [:]
    private var toolStages: [String: ToolStage] = [:]
    /// True when there is a plan, or when the agent tried to start with the work.
    private var isReadyToStart = false
    private var stoppedAfterRefusal = false
    private var refusalsContinuedAfter = 0
    private var hasFinished = false

    /// `mode` is the one that really counts for this agent, not always the one that the user chose.
    init(
        turn: ChatTurn, mode: PermissionMode, rules: ACPRules, builder: ReplyBuilder,
        onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) throws {
        self.turn = turn
        self.mode = mode
        self.startedWithPlanning = mode == .plan
        self.rules = rules
        self.builder = builder
        self.onEvent = onEvent
        let message = try Self.makeMessage(turn, instruction: rules.instruction(for: mode), agentName: rules.agentName)
        // The model comes before the effort, because each model has its own levels.
        nextSteps = [.signIn, .openSession, .chooseModel, .chooseEffort]
        nextSteps += makeModeSteps()
        nextSteps.append(.sendMessage(message))
    }

    /// Starts the program, and returns when the reply is complete.
    /// `builder` then has the details of the reply, or the problem.
    static func run(
        _ turn: ChatTurn, mode: PermissionMode, rules: ACPRules, program: String, arguments: [String],
        into builder: ReplyBuilder, onEvent: @escaping @Sendable (ChatEvent) -> Void
    ) async throws -> CommandResult {
        let conversation = try ACPConversation(
            turn: turn, mode: mode, rules: rules, builder: builder, onEvent: onEvent)
        let request = CommandRequest(
            program: program, arguments: arguments, folder: turn.folder, input: conversation.firstLine,
            extraEnvironment: turn.extraEnvironment)
        let result = try await CommandRunner.run(request, liveInput: conversation.input) { line in
            conversation.read(line)
        }
        if !conversation.isFinished && builder.problem == nil && result.exitCode == 0 {
            builder.problem = "it ended before it was done"
        }
        return result
    }

    /// False when the program ended before the reply was complete.
    var isFinished: Bool { return lock.withLock { hasFinished } }

    // MARK: Requests

    /// The program reads this when it starts. The other requests follow one by one.
    var firstLine: String {
        let request = Request(method: "initialize", parameters: [
            "protocolVersion": Self.protocolVersion, "clientCapabilities": [String: Any](),
            "clientInfo": ["name": "crosscode", "version": "0.1"]
        ])
        return lock.withLock { makeLine(for: request) }
    }

    /// What to change when the mode changes.
    private func makeModeSteps() -> [Step] {
        var steps = [Step.chooseMode]
        for setting in rules.settings(for: mode, canEditFiles: turn.canEditFiles) {
            steps.append(.changeSetting(setting))
        }
        return steps
    }

    /// Goes to the next step that needs a request.
    private func continueWithNextStep() {
        while !nextSteps.isEmpty {
            currentStep = nextSteps.removeFirst()
            if case .chooseModel = currentStep, shouldWaitForModels {
                waitForModels()
                return
            }
            do {
                if let request = try makeRequest(for: currentStep) {
                    input.send(makeLine(for: request))
                    return
                }
            } catch {
                stop(because: error.localizedDescription)
                return
            }
        }
    }

    private var shouldWaitForModels: Bool {
        let hasChoice = turn.modelID != nil || turn.effort != nil
        return hasChoice && !hasWaitedForModels && !rules.hasLoadedModels(settings)
    }

    /// `readUpdate` goes on when the models arrive.
    private func waitForModels() {
        isWaitingForModels = true
        DispatchQueue.global().asyncAfter(deadline: .now() + rules.secondsToWaitForModels) { [weak self] in
            self?.stopWaitingForModels()
        }
    }

    /// Goes on with the model, also when the time is up. Without a setting for it, that step then stops the work.
    private func stopWaitingForModels() {
        lock.withLock {
            if !isWaitingForModels {
                return
            }
            isWaitingForModels = false
            hasWaitedForModels = true
            nextSteps.insert(.chooseModel, at: 0)
            continueWithNextStep()
        }
    }

    /// Nil when there is nothing to do in this step.
    private func makeRequest(for step: Step) throws -> Request? {
        switch step {
        case .initialize:
            // This one is already sent when the program starts.
            return nil
        case .signIn:
            guard let method = rules.savedSignInMethods.first(where: { signInMethods.contains($0) }) else {
                // Most agents use their saved sign-in without being told.
                return nil
            }
            // Without "headless", the agent could open a page in the browser.
            return Request(method: "authenticate", parameters: ["methodId": method, "_meta": ["headless": true]])
        case .openSession:
            return try makeSessionRequest()
        case .chooseModel:
            return try makeModelRequest()
        case .chooseEffort:
            // Without this setting, the agent has only one level.
            guard let effort = turn.effort, let settingID = settingID(for: "thought_level"),
                  canChoose(effort.id, in: "thought_level") else {
                return nil
            }
            return makeSettingRequest(settingID, value: effort.id)
        case .chooseMode:
            return try makeModeRequest()
        case .changeSetting(let setting):
            let isOffered = settings.contains { $0["id"] as? String == setting.id }
            // Another version of the agent may not have this setting.
            return isOffered ? makeSettingRequest(setting.id, value: setting.value) : nil
        case .sendMessage(let message):
            return Request(method: "session/prompt", parameters: ["prompt": message])
        }
    }

    private func makeSessionRequest() throws -> Request {
        let promptAbilities = abilities["promptCapabilities"] as? [String: Any]
        let canReadPictures = promptAbilities?["image"] as? Bool ?? false
        if !turn.imagePaths.isEmpty && !canReadPictures {
            throw CrosscodeError("it can't read pictures")
        }

        var parameters: [String: Any] = ["cwd": turn.folder, "mcpServers": [Any]()]
        guard let sessionID = turn.sessionID else {
            return Request(method: "session/new", parameters: parameters)
        }
        parameters["sessionId"] = sessionID
        let sessionAbilities = abilities["sessionCapabilities"] as? [String: Any]
        if sessionAbilities?["resume"] is [String: Any] {
            return Request(method: "session/resume", parameters: parameters)
        }
        if abilities["loadSession"] as? Bool == true {
            // This also repeats the whole conversation. `readUpdate` leaves that out.
            return Request(method: "session/load", parameters: parameters)
        }
        throw CrosscodeError("it can't continue an earlier conversation")
    }

    private func makeModelRequest() throws -> Request? {
        guard let modelID = turn.modelID else {
            return nil
        }
        // Another model could cost more, so do not go on without the right one.
        guard let settingID = settingID(for: "model") else {
            if hasWaitedForModels {
                throw CrosscodeError("it could not load its models. Check your internet connection, then try again")
            }
            throw CrosscodeError("it does not let Crosscode choose the model")
        }
        return makeSettingRequest(settingID, value: modelID)
    }

    private func makeModeRequest() throws -> Request? {
        guard let modeID = rules.modeID(for: mode) else {
            return nil
        }
        // Newer agents offer their modes as a setting. Many do both, so that older apps still work.
        if offersModes || rules.hidesItsModes {
            return Request(method: "session/set_mode", parameters: ["modeId": modeID])
        }
        if let settingID = settingID(for: "mode") {
            return makeSettingRequest(settingID, value: modeID)
        }
        // The mode is about permissions, so do not go on without it.
        throw CrosscodeError("it does not offer the mode \"\(mode.label)\"")
    }

    private func makeSettingRequest(_ settingID: String, value: String) -> Request {
        return Request(method: "session/set_config_option", parameters: ["configId": settingID, "value": value])
    }

    /// Agents choose the ids of their settings, but the categories are the same for all.
    private func settingID(for category: String) -> String? {
        let setting = settings.first { $0["category"] as? String == category }
        return setting?["id"] as? String
    }

    /// False only when the agent lists its choices and this one is not among them.
    private func canChoose(_ value: String, in category: String) -> Bool {
        let setting = settings.first { $0["category"] as? String == category }
        guard let choices = setting?["options"] as? [[String: Any]] else {
            return true
        }
        let values = choices.compactMap { $0["value"] as? String }
        // Some agents put their choices in groups, and then there are no values here.
        return values.isEmpty || values.contains(value)
    }

    private static func makeMessage(
        _ turn: ChatTurn, instruction: String?, agentName: String
    ) throws -> [[String: Any]] {
        var text = turn.messageWithChecklistRequest
        if let instruction {
            text = instruction + "\n\n" + text
        }
        if !turn.canEditFiles {
            // Crosscode refuses every edit in this case. Saying so up front saves the agent from trying.
            text = requestToOnlyAnswer + text
        }
        var parts = makeTextMessage(text)
        for path in turn.imagePaths {
            let file = URL(fileURLWithPath: path)
            guard let fileType = ImageFileType(rawValue: file.pathExtension) else {
                throw CrosscodeError("\(agentName) can't read the picture \(file.lastPathComponent).")
            }
            let data = try Data(contentsOf: file).base64EncodedString()
            parts.append(["type": "image", "mimeType": fileType.mediaType, "data": data])
        }
        return parts
    }

    private static func makeTextMessage(_ text: String) -> [[String: Any]] {
        return [["type": "text", "text": text]]
    }

    private func makeLine(for request: Request) -> String {
        lastRequestID += 1
        var parameters = request.parameters
        if let sessionID = builder.sessionID {
            parameters["sessionId"] = sessionID
        }
        return makeLine(["id": lastRequestID, "method": request.method, "params": parameters])
    }

    private func makeLine(_ message: [String: Any]) -> String {
        var message = message
        message["jsonrpc"] = "2.0"
        guard let data = try? JSONSerialization.data(withJSONObject: message) else {
            return ""
        }
        return String(decoding: data, as: UTF8.self) + "\n"
    }

    // MARK: Reading the output

    func read(_ line: String) {
        guard let message = readJSONObject(line) else {
            return
        }
        lock.withLock {
            let parameters = message["params"] as? [String: Any] ?? [:]
            switch message["method"] as? String {
            case "session/update":
                readUpdate(parameters)
            case "session/request_permission":
                if let id = message["id"] {
                    answerPermission(parameters, id: id)
                }
            case .some(let method):
                if let plan = rules.readPlan(fromRequest: method, parameters: parameters) {
                    showFinishedPlan(plan)
                }
                if let id = message["id"] {
                    // Without an answer, the agent would wait forever.
                    let error: [String: Any] = [
                        "code": Self.unknownRequestCode, "message": "Crosscode does not support this request."
                    ]
                    input.send(makeLine(["id": id, "error": error]))
                }
            case nil:
                if message["id"] as? Int == lastRequestID {
                    readAnswer(message)
                }
            }
        }
    }

    private func readAnswer(_ message: [String: Any]) {
        if let error = message["error"] as? [String: Any] {
            var needsSignIn = error["code"] as? Int == Self.signInErrorCode
            if case .signIn = currentStep {
                needsSignIn = true
            }
            if needsSignIn {
                builder.harnessToSignIn = rules.harnessToSignIn
            }
            stop(because: error["message"] as? String ?? "it did not say why")
            return
        }
        let result = message["result"] as? [String: Any] ?? [:]
        readSettings(result)

        switch currentStep {
        case .initialize:
            if let version = result["protocolVersion"] as? Int, version != Self.protocolVersion {
                stop(because: "Crosscode does not support version \(version) of its protocol")
                return
            }
            abilities = result["agentCapabilities"] as? [String: Any] ?? [:]
            let methods = result["authMethods"] as? [[String: Any]] ?? []
            signInMethods = methods.compactMap { $0["id"] as? String }
            if let method = rules.signInMethodWhenSignedOut, signInMethods.contains(method) {
                // The next requests would fail too, but not always with an error about signing in.
                builder.harnessToSignIn = rules.harnessToSignIn
                stop(because: "nobody is signed in")
                return
            }
        case .openSession:
            // The id is only in the answer when the conversation is new.
            guard let sessionID = result["sessionId"] as? String ?? turn.sessionID else {
                stop(because: "it did not start a conversation")
                return
            }
            builder.sessionID = sessionID
            offersModes = result["modes"] is [String: Any]
        case .signIn, .chooseModel, .chooseEffort, .chooseMode, .changeSetting:
            break
        case .sendMessage:
            finishTurn(stopReason: result["stopReason"] as? String ?? "end_turn")
            return
        }
        continueWithNextStep()
    }

    private func readSettings(_ message: [String: Any]) {
        guard let newSettings = message["configOptions"] as? [[String: Any]] else {
            return
        }
        // The answer that opens a conversation can be older than an update that arrived before it.
        let losesModels = rules.hasLoadedModels(settings) && !rules.hasLoadedModels(newSettings)
        if !losesModels {
            settings = newSettings
        }
    }

    /// The agent has nothing more to say. Finds out if that is the end, or if there is more to do.
    private func finishTurn(stopReason: String) {
        finishMessage()
        // Crosscode only stops a turn when there is a plan. Otherwise, this happens after it refused something.
        let stoppedBecauseOfRefusal = stopReason == Self.stoppedReason && (stoppedAfterRefusal || isReadyToStart)
        if stopReason != "end_turn" && !stoppedBecauseOfRefusal {
            stop(because: "it could not finish its answer (\(stopReason))")
        } else if isReadyToStart && mode == .plan, let askUser = turn.permissions.askUser {
            askAboutPlan(askUser)
        } else if stoppedAfterRefusal && refusalsContinuedAfter < Self.maxRefusalsToContinueAfter {
            refusalsContinuedAfter += 1
            stoppedAfterRefusal = false
            nextSteps = [.sendMessage(Self.makeTextMessage(Self.requestToContinue))]
            continueWithNextStep()
        } else {
            finish()
        }
    }

    private func stop(because problem: String) {
        builder.problem = problem
        finish()
    }

    /// The program ends when its input closes.
    private func finish() {
        hasFinished = true
        input.close()
    }

    private func readUpdate(_ parameters: [String: Any]) {
        // Helpers that the agent starts have their own conversation. Only show the main one.
        // Until the conversation is open, its id is not known yet, and there are no helpers.
        let isMainConversation = builder.sessionID == nil || parameters["sessionId"] as? String == builder.sessionID
        guard isMainConversation, let update = parameters["update"] as? [String: Any] else {
            return
        }
        readSettings(update)
        if isWaitingForModels && rules.hasLoadedModels(settings) {
            stopWaitingForModels()
        }
        // Before Crosscode sends its message, the agent can only repeat what the user has already seen.
        guard case .sendMessage = currentStep else {
            return
        }
        switch update["sessionUpdate"] as? String {
        case "agent_message_chunk":
            let content = update["content"] as? [String: Any]
            addText(content?["text"] as? String ?? "", messageID: update["messageId"] as? String ?? "")
        case "tool_call", "tool_call_update":
            readToolCall(update)
        case "plan":
            // The protocol calls this a plan, but it is a checklist that changes during the work.
            if let checklist = Checklist.read(update["entries"] as? [[String: Any]] ?? []) {
                finishMessage()
                onEvent(.checklistChanged(checklist))
            }
        case "usage_update":
            if let usedTokens = update["used"] as? Int, usedTokens > 0,
               let maxTokens = update["size"] as? Int, maxTokens > 0 {
                builder.contextUsage = ContextUsage(usedTokens: usedTokens, maxTokens: maxTokens)
            }
        default:
            // Other updates carry details that Crosscode does not show.
            break
        }
    }

    // MARK: Messages

    private func addText(_ text: String, messageID: String) {
        stoppedAfterRefusal = false
        if messageID != openMessageID {
            finishMessage()
            openMessageID = messageID
        }
        var newText = text
        if openMessage.isEmpty {
            // Messages after a tool start with empty lines.
            newText = String(text.drop { $0.isWhitespace })
        }
        if !newText.isEmpty {
            openMessage += newText
            onEvent(.textAdded(newText))
        }
    }

    private func finishMessage() {
        if !openMessage.isEmpty {
            onEvent(.textFinished(openMessage))
        }
        openMessage = ""
        openMessageID = nil
    }

    // MARK: Tools

    private func readToolCall(_ update: [String: Any]) {
        guard let toolCall = rememberToolCall(update) else {
            return
        }
        if toolStages[toolCall.id] == .notShown {
            // OpenCode first says only that there will be a command, and then which one.
            let isMissingCommand = toolCall.kind == "execute" && toolCall.input[rules.commandField] == nil
            if toolCall.hasNoDetailsYet || (toolCall.isWaiting && isMissingCommand) {
                return
            }
            show(toolCall)
        }
        if toolStages[toolCall.id] == .shown && toolCall.isFinished {
            toolStages[toolCall.id] = .finished
            if openMessageID == "" {
                // Without message ids, this is the only sign that the next text is a new message.
                finishMessage()
            }
            let output = String(toolCall.output.prefix(Self.maxOutputCharacters))
            // Some agents only send the changed text when the edit is done.
            let title = Self.describe(toolCall, rules: rules).title
            let hasNewTitle = toolCall.kind == "edit" && title != shownTitles[toolCall.id]
            onEvent(.toolFinished(
                id: toolCall.id, output: output, failed: toolCall.hasFailed, newTitle: hasNewTitle ? title : nil))
        }
    }

    /// Adds the new details to what is already known about the tool, and returns everything.
    private func rememberToolCall(_ newFields: [String: Any]) -> ACPToolCall? {
        guard let id = newFields["toolCallId"] as? String else {
            return nil
        }
        var toolCall = toolCalls[id] ?? ACPToolCall(id: id, fields: [:])
        toolCall.add(newFields)
        toolCalls[id] = toolCall
        if toolStages[id] == nil {
            toolStages[id] = .notShown
        }
        return toolCall
    }

    private func show(_ toolCall: ACPToolCall) {
        finishMessage()
        stoppedAfterRefusal = false
        if rules.isPlanTool(toolCall) {
            toolStages[toolCall.id] = .hidden
            return
        }
        if startedWithPlanning, let plan = rules.readPlan(toolCall) {
            // The plan goes into a file outside the project, so show it in the conversation instead.
            toolStages[toolCall.id] = .hidden
            isReadyToStart = true
            onEvent(.textFinished(plan))
            if rules.startsWithoutAskingAboutPlan {
                stopTurn()
            }
            return
        }
        toolStages[toolCall.id] = .shown
        let tool = Self.describe(toolCall, rules: rules)
        shownTitles[toolCall.id] = tool.title
        onEvent(.toolStarted(tool))
    }

    /// Asks the agent to stop with what it does. It then ends its turn, and the conversation can go on.
    private func stopTurn() {
        input.send(makeLine(["method": "session/cancel", "params": ["sessionId": builder.sessionID ?? ""]]))
    }

    /// The agent has written its plan. It gets no answer here, so its turn ends. Crosscode then asks the user.
    private func showFinishedPlan(_ plan: String) {
        finishMessage()
        isReadyToStart = true
        if !plan.isEmpty {
            onEvent(.textFinished(plan))
        }
    }

    static func describe(_ toolCall: ACPToolCall, rules: ACPRules) -> ToolUse {
        let id = toolCall.id
        let title = toolCall.title ?? "Used a tool"
        switch toolCall.kind {
        case "read" where !toolCall.filePath.isEmpty:
            return ToolUse(id: id, kind: .read, title: "Read \(toolCall.fileName)")
        case "edit" where !toolCall.filePath.isEmpty:
            return ToolUse(id: id, kind: .edit, title: describeEdit(toolCall, rules: rules))
        case "execute":
            let summary = toolCall.input[rules.summaryField] as? String
            guard let command = toolCall.input[rules.commandField] as? String else {
                return ToolUse(id: id, kind: .command, title: shorten(summary ?? title), details: title)
            }
            return ToolUse(
                id: id, kind: .command, title: shorten(summary ?? CommandSummary.describe(command)), details: command)
        case "search":
            return ToolUse(id: id, kind: .search, title: shorten(title))
        default:
            return ToolUse(id: id, kind: .other, title: shorten(title))
        }
    }

    private static func describeEdit(_ toolCall: ACPToolCall, rules: ACPRules) -> String {
        guard let change = rules.readFileChange(toolCall) else {
            return "Edited \(toolCall.fileName)"
        }
        return EditSummary.describe(
            fileName: toolCall.fileName, oldText: change.oldText, newText: change.newText)
    }

    // MARK: Permissions

    private func answerPermission(_ parameters: [String: Any], id: Any) {
        let options = parameters["options"] as? [[String: Any]] ?? []
        // The question often leaves out what the agent has already said about the tool.
        let newFields = parameters["toolCall"] as? [String: Any] ?? [:]
        let toolCall = rememberToolCall(newFields) ?? ACPToolCall(id: "", fields: newFields)

        // Crosscode can only show questions that the user can refuse. Agents can also ask what to do next,
        // and then every answer allows something.
        let canBeRefused = options.isEmpty || options.contains { option in
            let kind = option["kind"] as? String ?? ""
            return kind.hasPrefix("reject")
        }
        if !canBeRefused {
            sendDecision(.deny, options: options, id: id)
            return
        }

        let changesFiles = toolCall.changesFiles || rules.isAboutChangedFiles(parameters)
        if mode == .plan && changesFiles {
            isReadyToStart = true
        }
        if let answer = answerWithoutAsking(about: toolCall, changesFiles: changesFiles) {
            sendDecision(answer, options: options, id: id)
            return
        }
        guard let askUser = turn.permissions.askUser else {
            sendDecision(.deny, options: options, id: id)
            return
        }
        // Agents count from the same number in every conversation. Crosscode shows questions from
        // several conversations at once, so each question needs an id that no other one has.
        let question = Self.makeQuestion(about: toolCall, id: UUID().uuidString, rules: rules)
        Task {
            let answer = await askUser(question)
            if !Task.isCancelled {
                lock.withLock { sendDecision(answer, options: options, id: id) }
            }
        }
    }

    /// The answer that the user has already given by choosing a mode. Nil when only the user can decide.
    private func answerWithoutAsking(about toolCall: ACPToolCall, changesFiles: Bool) -> PermissionAnswer? {
        if mode == .dontAsk {
            return .deny
        }
        if changesFiles && (!turn.canEditFiles || mode == .plan) {
            return .deny
        }
        if rules.hasModesForFewerQuestions {
            // The agent has already left out the questions that the mode answers.
            return nil
        }
        if mode == .bypassPermissions {
            return .allow
        }
        if mode == .acceptEdits && toolCall.isEdit(inside: turn.folder) {
            return .allow
        }
        return nil
    }

    private func sendDecision(_ answer: PermissionAnswer, options: [[String: Any]], id: Any) {
        if answer == .deny {
            stoppedAfterRefusal = true
        }
        // The other kinds, such as "allow_always", would also decide about later questions.
        let wantedKind = answer == .allow ? "allow_once" : "reject_once"
        let option = options.first { $0["kind"] as? String == wantedKind }
        var outcome: [String: Any] = ["outcome": "cancelled"]
        if let optionID = option?["optionId"] {
            outcome = ["outcome": "selected", "optionId": optionID]
        }
        input.send(makeLine(["id": id, "result": ["outcome": outcome]]))
    }

    private func askAboutPlan(_ askUser: @escaping PermissionHandler) {
        let question = PermissionRequest(
            id: UUID().uuidString, kind: .plan, title: "Start with this plan?", note: "It can then edit files without asking.")
        Task {
            let answer = await askUser(question)
            if Task.isCancelled {
                return
            }
            lock.withLock {
                if answer == .deny {
                    finish()
                    return
                }
                // The user has agreed to the whole plan, so do not ask again for each edit.
                mode = .acceptEdits
                nextSteps = makeModeSteps() + [.sendMessage(Self.makeTextMessage(Self.requestToStart))]
                continueWithNextStep()
            }
        }
    }

    /// Turns a question from the agent into one for the user.
    /// The details are never cut short, because the user decides based on them.
    static func makeQuestion(about toolCall: ACPToolCall, id: String, rules: ACPRules) -> PermissionRequest {
        let title = toolCall.title ?? "Use a tool"
        let summary = toolCall.input[rules.summaryField] as? String ?? ""

        if toolCall.kind == "execute", let command = toolCall.input[rules.commandField] as? String {
            return PermissionRequest(
                id: id, kind: .command, title: "Run this command?", note: summary, details: command)
        }
        if toolCall.kind == "edit", let change = rules.readFileChange(toolCall) {
            if change.oldText.isEmpty {
                return PermissionRequest(
                    id: id, kind: .edit, title: "Write \(toolCall.fileName)?", note: toolCall.filePath,
                    details: change.newText)
            }
            let oldLines = ClaudePermissions.markLines(change.oldText, with: "-")
            let newLines = ClaudePermissions.markLines(change.newText, with: "+")
            return PermissionRequest(
                id: id, kind: .edit, title: "Edit \(toolCall.fileName)?", note: toolCall.filePath,
                details: (oldLines + newLines).joined(separator: "\n"))
        }
        // Show everything that is known when the question has another form.
        return PermissionRequest(
            id: id, kind: .other, title: "\(title)?", note: summary,
            details: ClaudePermissions.plainText(of: toolCall.input))
    }
}

import Foundation

/// Finds out which harnesses are installed and which models each one offers.
/// It asks the programs themselves, so the lists match the user's own account.
/// None of these questions uses up the user's plan.
public enum HarnessChecker {
    private static let secondsToWaitForModels = 20.0

    /// Starts Claude Code for questions about itself, without saving a conversation.
    static let claudeArguments = [
        "--print", "--input-format", "stream-json", "--output-format", "stream-json",
        "--verbose", "--no-session-persistence"
    ]
    /// Claude Code answers this with its models and commands.
    static let claudeGreeting =
        #"{"type":"control_request","request_id":"hello","request":{"subtype":"initialize"}}"#
    /// Codex only answers questions after these.
    static let codexGreeting = [
        #"{"id":1,"method":"initialize","params":{"clientInfo":{"name":"crosscode","title":"Crosscode","version":"0.1"}}}"#,
        #"{"method":"initialized"}"#
    ]

    public static func check(_ kind: HarnessKind) async -> HarnessInfo {
        guard let program = ToolFinder.shared.path(of: kind.commandName) else {
            return HarnessInfo(kind: kind, status: .notInstalled)
        }

        switch kind {
        case .claudeCode:
            return await checkClaudeCode(program: program)
        case .codex:
            return await checkCodex(program: program)
        case .antigravity:
            return await checkAntigravity(program: program)
        case .openCode:
            return await checkOpenCode(program: program)
        case .grokBuild:
            return await checkGrok(program: program)
        case .museCode:
            return await checkMuse(program: program)
        case .kiro:
            return await checkKiro(program: program)
        case .openRouter:
            return await checkOpenRouter()
        }
    }

    /// An agent without models is often one that nobody is signed in to.
    private static func explainMissingModels(of kind: HarnessKind, program: String) async -> HarnessInfo {
        if await AgentLogin.isSignedOut(kind, program: program) {
            return HarnessInfo(kind: kind, status: .signInNeeded)
        }
        let reason = "Did not list its models. Run \"\(kind.commandName)\" in Terminal to check it."
        return HarnessInfo(kind: kind, status: .unavailable(reason))
    }

    // MARK: Claude Code

    private static func checkClaudeCode(program: String) async -> HarnessInfo {
        let request = CommandRequest(
            program: program, arguments: claudeArguments, folder: NSTemporaryDirectory())
        let answer = ReplyBuilder()

        do {
            try await CommandRunner.converse(
                request, messages: [claudeGreeting], timeoutSeconds: secondsToWaitForModels
            ) { line in
                guard readJSONObject(line)?["type"] as? String == "control_response" else {
                    return false
                }
                answer.answer = Data(line.utf8)
                return true
            }
        } catch {
            return HarnessInfo(kind: .claudeCode, status: .unavailable(error.localizedDescription))
        }

        let line = String(decoding: answer.answer ?? Data(), as: UTF8.self)
        let models = readClaudeModels(line)
        if models.isEmpty {
            return await explainMissingModels(of: .claudeCode, program: program)
        }
        return HarnessInfo(kind: .claudeCode, status: .ready, models: models)
    }

    static func readClaudeModels(_ line: String) -> [AgentModel] {
        let outer = readJSONObject(line)?["response"] as? [String: Any]
        let inner = outer?["response"] as? [String: Any]
        let entries = inner?["models"] as? [[String: Any]] ?? []

        var models: [AgentModel] = []
        for entry in entries {
            guard let id = entry["value"] as? String, let name = entry["displayName"] as? String else {
                continue
            }
            let resolvedID = entry["resolvedModel"] as? String
            let effortNames = entry["supportedEffortLevels"] as? [String] ?? []
            let model = AgentModel(
                id: id,
                name: name,
                shortName: shortClaudeName(name: name, resolvedID: resolvedID, entries: entries),
                details: entry["description"] as? String ?? "",
                isDefault: id == "default",
                isOlder: entry["overflow"] as? Bool ?? false,
                effortLevels: effortNames.map { EffortLevel($0) }
            )
            models.append(model)
        }
        return models
    }

    /// The first entry is called "Default (recommended)", which does not say which
    /// model it is. Another entry points to the same model and has its real name.
    private static func shortClaudeName(name: String, resolvedID: String?, entries: [[String: Any]]) -> String {
        guard name.hasPrefix("Default"), let resolvedID else {
            return name
        }
        for entry in entries {
            let otherName = entry["displayName"] as? String ?? ""
            let isSameModel = entry["resolvedModel"] as? String == resolvedID
            if isSameModel && !otherName.isEmpty && !otherName.hasPrefix("Default") {
                return otherName
            }
        }
        return name
    }

    // MARK: Codex

    private static func checkCodex(program: String) async -> HarnessInfo {
        let request = CommandRequest(program: program, arguments: ["app-server"], folder: NSTemporaryDirectory())
        let messages = codexGreeting + [
            #"{"id":2,"method":"model/list","params":{}}"#,
            #"{"id":3,"method":"account/rateLimits/read"}"#
        ]
        let modelListID = 2
        let usageID = 3
        let modelAnswer = ReplyBuilder()
        let usageAnswer = ReplyBuilder()

        do {
            try await CommandRunner.converse(
                request, messages: messages, timeoutSeconds: secondsToWaitForModels
            ) { line in
                let id = readJSONObject(line)?["id"] as? Int
                if id == modelListID {
                    modelAnswer.answer = Data(line.utf8)
                } else if id == usageID {
                    usageAnswer.answer = Data(line.utf8)
                }
                let hasBothAnswers = modelAnswer.answer != nil && usageAnswer.answer != nil
                return hasBothAnswers
            }
        } catch {
            return HarnessInfo(kind: .codex, status: .unavailable(error.localizedDescription))
        }

        let models = readCodexModels(String(decoding: modelAnswer.answer ?? Data(), as: UTF8.self))
        let limits = UsageLimit.readCodex(String(decoding: usageAnswer.answer ?? Data(), as: UTF8.self))
        if models.isEmpty {
            return await explainMissingModels(of: .codex, program: program)
        }
        return HarnessInfo(kind: .codex, status: .ready, models: models, limits: limits)
    }

    static func readCodexModels(_ line: String) -> [AgentModel] {
        let result = readJSONObject(line)?["result"] as? [String: Any]
        let entries = result?["data"] as? [[String: Any]] ?? []

        var models: [AgentModel] = []
        for entry in entries {
            guard let id = entry["id"] as? String else {
                continue
            }
            let isHidden = entry["hidden"] as? Bool ?? false
            if isHidden {
                continue
            }
            let name = entry["displayName"] as? String ?? id
            let effortEntries = entry["supportedReasoningEfforts"] as? [[String: Any]] ?? []
            let effortNames = effortEntries.compactMap { $0["reasoningEffort"] as? String }
            let model = AgentModel(
                id: id,
                name: name,
                shortName: name,
                details: entry["description"] as? String ?? "",
                isDefault: entry["isDefault"] as? Bool ?? false,
                isOlder: false,
                effortLevels: effortNames.map { EffortLevel($0) }
            )
            models.append(model)
        }
        return models
    }

    // MARK: OpenRouter

    private static func checkOpenRouter() async -> HarnessInfo {
        do {
            guard let key = try OpenRouterKey.shared.read() else {
                return HarnessInfo(kind: .openRouter, status: .signInNeeded)
            }
            let models = try await OpenRouterModels().load(key: key)
            OpenRouterModelLimits.shared.remember(models)
            return HarnessInfo(kind: .openRouter, status: .ready, models: models)
        } catch {
            return HarnessInfo(kind: .openRouter, status: .unavailable(error.localizedDescription))
        }
    }

    // MARK: Antigravity

    private static func checkAntigravity(program: String) async -> HarnessInfo {
        // Each question takes a few seconds, so ask both at the same time.
        async let modelAnswer = readOutput(of: program, arguments: ["models"])
        async let usageAnswer = readOutput(of: program, arguments: ["usage", "--json"])
        let models: [AgentModel]
        do {
            models = readAntigravityModels(try await modelAnswer)
        } catch {
            return HarnessInfo(kind: .antigravity, status: .unavailable(error.localizedDescription))
        }
        if models.isEmpty {
            return await explainMissingModels(of: .antigravity, program: program)
        }
        // The models work without this, so a missing answer only means that no usage is shown.
        let usage = (try? await usageAnswer) ?? ""
        return HarnessInfo(
            kind: .antigravity, status: .ready, models: models, limits: UsageLimit.readAntigravity(usage))
    }

    // MARK: OpenCode

    private static func checkOpenCode(program: String) async -> HarnessInfo {
        do {
            // Without "--standalone", this leaves a program running in the background.
            let output = try await readOutput(of: program, arguments: ["--standalone", "models"])
            let models = readOpenCodeModels(output)
            if models.isEmpty {
                return await explainMissingModels(of: .openCode, program: program)
            }
            return HarnessInfo(kind: .openCode, status: .ready, models: models)
        } catch {
            return HarnessInfo(kind: .openCode, status: .unavailable(error.localizedDescription))
        }
    }

    /// Reads lines such as "opencode/big-pickle": the company that runs the model, and its name there.
    static func readOpenCodeModels(_ output: String) -> [AgentModel] {
        var models: [AgentModel] = []
        for line in output.components(separatedBy: .newlines) {
            let id = line.trimmingCharacters(in: .whitespaces)
            guard let slash = id.firstIndex(of: "/"), !id.contains(" ") else {
                // Anything else is a message, not a model.
                continue
            }
            let company = String(id[..<slash])
            let name = String(id[id.index(after: slash)...])
            models.append(AgentModel(
                id: id, name: name, shortName: name, details: "From \(company)", isDefault: models.isEmpty,
                isOlder: false))
        }
        return models
    }

    // MARK: Grok Build

    /// Grok only says in words whether someone is signed in.
    private static let grokSignedOutText = "not authenticated"

    private static func checkGrok(program: String) async -> HarnessInfo {
        // Each question starts the program again, so ask both at the same time.
        async let signInAnswer = readOutput(of: program, arguments: ["models"])
        async let modelAnswer = askGrokForModels(program: program)
        do {
            if try await signInAnswer.contains(grokSignedOutText) {
                return HarnessInfo(kind: .grokBuild, status: .signInNeeded)
            }
            let models = readGrokModels(try await modelAnswer)
            if models.isEmpty {
                return await explainMissingModels(of: .grokBuild, program: program)
            }
            return HarnessInfo(kind: .grokBuild, status: .ready, models: models)
        } catch {
            return HarnessInfo(kind: .grokBuild, status: .unavailable(error.localizedDescription))
        }
    }

    private static func askGrokForModels(program: String) async throws -> String {
        let request = CommandRequest(
            program: program, arguments: ["agent", "--no-leader", "stdio"], folder: NSTemporaryDirectory())
        let greeting = #"{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":1,"clientCapabilities":{}}}"#
        let answer = ReplyBuilder()
        try await CommandRunner.converse(
            request, messages: [greeting], timeoutSeconds: secondsToWaitForModels
        ) { line in
            guard readJSONObject(line)?["result"] != nil else {
                return false
            }
            answer.answer = Data(line.utf8)
            return true
        }
        return String(decoding: answer.answer ?? Data(), as: UTF8.self)
    }

    static func readGrokModels(_ line: String) -> [AgentModel] {
        let result = readJSONObject(line)?["result"] as? [String: Any]
        let details = result?["_meta"] as? [String: Any]
        let modelState = details?["modelState"] as? [String: Any]
        let entries = modelState?["availableModels"] as? [[String: Any]] ?? []
        let defaultID = modelState?["currentModelId"] as? String

        var models: [AgentModel] = []
        for entry in entries {
            guard let id = entry["modelId"] as? String else {
                continue
            }
            let name = entry["name"] as? String ?? id
            let modelDetails = entry["_meta"] as? [String: Any]
            let effortEntries = modelDetails?["reasoningEfforts"] as? [[String: Any]] ?? []
            let efforts = effortEntries.compactMap { $0["id"] as? String }.map { EffortLevel($0) }
            models.append(AgentModel(
                id: id, name: name, shortName: name, details: entry["description"] as? String ?? "",
                isDefault: id == defaultID, isOlder: false, effortLevels: EffortLevel.sort(efforts)))
        }
        return models
    }

    // MARK: Muse Code

    private static func checkMuse(program: String) async -> HarnessInfo {
        do {
            let models = readMuseModels(try await readOutput(of: program, arguments: ["exec", "--list-models"]))
            if models.isEmpty {
                return await explainMissingModels(of: .museCode, program: program)
            }
            return HarnessInfo(kind: .museCode, status: .ready, models: models)
        } catch {
            return HarnessInfo(kind: .museCode, status: .unavailable(error.localizedDescription))
        }
    }

    /// Reads one id on each line. Muse Code does not say here which effort levels a model has.
    static func readMuseModels(_ output: String) -> [AgentModel] {
        var models: [AgentModel] = []
        for line in output.components(separatedBy: .newlines) {
            let id = line.trimmingCharacters(in: .whitespaces)
            if id.isEmpty || id.contains(" ") {
                // Anything else is a message, not a model.
                continue
            }
            models.append(AgentModel(
                id: id, name: id, shortName: id, details: "", isDefault: models.isEmpty, isOlder: false))
        }
        return models
    }

    // MARK: Kiro

    private static func checkKiro(program: String) async -> HarnessInfo {
        do {
            let output = try await readOutput(
                of: program, arguments: ["chat", "--list-models", "--format", "json"])
            let models = readKiroModels(output)
            if models.isEmpty {
                return await explainMissingModels(of: .kiro, program: program)
            }
            return HarnessInfo(kind: .kiro, status: .ready, models: models)
        } catch {
            return HarnessInfo(kind: .kiro, status: .unavailable(error.localizedDescription))
        }
    }

    static func readKiroModels(_ output: String) -> [AgentModel] {
        let answer = readJSONObject(output)
        let entries = answer?["models"] as? [[String: Any]] ?? []
        let defaultID = answer?["default_model"] as? String

        var models: [AgentModel] = []
        for entry in entries {
            guard let id = entry["model_id"] as? String else {
                continue
            }
            let name = entry["model_name"] as? String ?? id
            var details = entry["description"] as? String ?? ""
            if let price = entry["rate_multiplier"] as? Double {
                // Some models use up the credits of the plan much faster than others.
                let priceText = "\(price.formatted())x credits"
                details = details.isEmpty ? priceText : details + " \u{00B7} " + priceText
            }
            models.append(AgentModel(
                id: id, name: name, shortName: name, details: details, isDefault: id == defaultID, isOlder: false,
                effortLevels: readKiroEffortLevels(entry)))
        }
        return models
    }

    /// Kiro describes what else a model accepts as a JSON Schema. Each company has its own name for the effort.
    private static func readKiroEffortLevels(_ entry: [String: Any]) -> [EffortLevel] {
        let schema = entry["additional_fields"] as? [String: Any]
        let fields = schema?["properties"] as? [String: Any]
        for groupName in ["output_config", "reasoning"] {
            let group = fields?[groupName] as? [String: Any]
            let groupFields = group?["properties"] as? [String: Any]
            let effort = groupFields?["effort"] as? [String: Any]
            if let names = effort?["enum"] as? [String] {
                return EffortLevel.sort(names.map { EffortLevel($0) })
            }
        }
        return []
    }

    /// Everything a program prints, or what it printed until the time was up.
    private static func readOutput(of program: String, arguments: [String]) async throws -> String {
        let request = CommandRequest(program: program, arguments: arguments, folder: NSTemporaryDirectory())
        let output = OutputLines()
        try await CommandRunner.converse(
            request, messages: [], timeoutSeconds: secondsToWaitForModels
        ) { line in
            output.add(line)
            return false
        }
        return output.text
    }

    /// Antigravity lists each effort level as a model of its own, with a tab between id and name:
    ///
    ///     gemini-helium-high    Gemini Helium (High)
    ///     gemini-helium-low     Gemini Helium (Low)
    ///
    /// This makes one model of those, with two effort levels.
    static func readAntigravityModels(_ output: String) -> [AgentModel] {
        var models: [AgentModel] = []
        for line in output.components(separatedBy: .newlines) {
            let columns = line.components(separatedBy: "\t")
            guard columns.count == 2 else {
                // Lines such as "Fetching available models..."
                continue
            }
            var id = columns[0].trimmingCharacters(in: .whitespaces)
            var name = columns[1].trimmingCharacters(in: .whitespaces)
            var levels: [EffortLevel] = []
            for level in EffortLevel.antigravityLevels where id.hasSuffix("-\(level.id)") {
                id = String(id.dropLast(level.id.count + 1))
                if let bracket = name.range(of: " (", options: .backwards) {
                    name = String(name[..<bracket.lowerBound])
                }
                levels = [level]
                break
            }

            if let index = models.firstIndex(where: { $0.id == id }) {
                let allLevels = models[index].effortLevels + levels
                models[index].effortLevels = EffortLevel.antigravityLevels.filter { allLevels.contains($0) }
                continue
            }
            let model = AgentModel(
                id: id, name: name, shortName: name, details: "",
                // The first one in the list is what Antigravity itself uses.
                isDefault: models.isEmpty, isOlder: false, effortLevels: levels)
            models.append(model)
        }
        return models
    }
}

/// Keeps the lines that a program prints. They arrive on a background thread,
/// so a lock protects them.
private final class OutputLines: @unchecked Sendable {
    private let lock = NSLock()
    private var lines: [String] = []

    func add(_ line: String) {
        lock.withLock { lines.append(line) }
    }

    var text: String { return lock.withLock { lines.joined(separator: "\n") } }
}

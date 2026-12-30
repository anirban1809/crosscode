import Foundation

/// The OpenRouter service did not accept the user's key.
public struct WrongKeyError: LocalizedError, Equatable {
    public init() {}

    public var errorDescription: String? {
        return "OpenRouter does not accept this key. Check that you copied all of it, and that it still exists."
    }
}

/// Asks OpenRouter which models it has. This is free.
public struct OpenRouterModels: Sendable {
    /// Where OpenRouter is. Tests use another address.
    public static let address = URL(string: "https://openrouter.ai/api")!
    /// The page where the user can make a key.
    public static let keysPage = URL(string: "https://openrouter.ai/settings/keys")!

    /// The instructions and tools of Claude Code already fill about half of this.
    static let minContextTokens = 32_000
    private static let secondsToWait = 20.0
    /// OpenRouter sends no more than this at once, and has about half as many models.
    private static let maxModels = 1_000
    /// Lets OpenRouter choose a model for each message.
    private static let defaultModelID = "openrouter/auto"
    private static let routerCompanyID = "openrouter"

    private let address: URL

    public init(address: URL = OpenRouterModels.address) {
        self.address = address
    }

    public func load(key: String) async throws -> [AgentModel] {
        try await checkKey(key)
        let models = Self.read(try await get("v1/models?limit=\(Self.maxModels)", key: key))
        if models.isEmpty {
            throw CrosscodeError("OpenRouter did not list its models. Try again later.")
        }
        return models
    }

    /// Anyone can read the list of models, so that alone does not say whether the key works.
    public func checkKey(_ key: String) async throws {
        _ = try await get("v1/key", key: key)
    }

    private func get(_ path: String, key: String) async throws -> Data {
        guard let url = URL(string: address.absoluteString + "/" + path) else {
            throw CrosscodeError("\"\(path)\" is not a valid address.")
        }
        var request = URLRequest(url: url, timeoutInterval: Self.secondsToWait)
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        let (data, response) = try await URLSession.shared.data(for: request)

        let statusCode = (response as? HTTPURLResponse)?.statusCode ?? 0
        let unauthorized = 401
        if statusCode == unauthorized {
            throw WrongKeyError()
        }
        let success = 200
        if statusCode != success {
            throw CrosscodeError("OpenRouter answered with error \(statusCode). Try again later.")
        }
        return data
    }

    // MARK: Reading the list

    /// Leaves out models that can't work as an agent.
    static func read(_ data: Data) -> [AgentModel] {
        let answer = readJSONObject(String(decoding: data, as: UTF8.self))
        let entries = answer?["data"] as? [[String: Any]] ?? []
        let companyNames = readCompanyNames(entries)

        var models: [AgentModel] = []
        for entry in entries {
            guard canWorkAsAgent(entry), let id = entry["id"] as? String, let fullName = entry["name"] as? String else {
                continue
            }
            let companyID = companyID(ofModel: id)
            let company = ModelCompany(id: companyID, name: companyNames[companyID] ?? companyID.capitalized)
            let name = splitName(fullName).model
            let contextTokens = entry["context_length"] as? Int
            let provider = entry["top_provider"] as? [String: Any]
            let details = [company.name, describeContext(contextTokens), describePrice(entry)]
            let model = AgentModel(
                id: id,
                name: name,
                shortName: name,
                details: details.filter { !$0.isEmpty }.joined(separator: " \u{00B7} "),
                isDefault: id == defaultModelID,
                isOlder: false,
                effortLevels: readEffortLevels(entry),
                company: company,
                contextTokens: contextTokens,
                maxAnswerTokens: provider?["max_completion_tokens"] as? Int
            )
            models.append(model)
        }
        return groupByCompany(models)
    }

    /// An agent has to use tools, and Claude Code can only talk to models at the "messages" address.
    /// Models that only do work in the background, for example, do not have that address.
    private static func canWorkAsAgent(_ entry: [String: Any]) -> Bool {
        let abilities = entry["supported_parameters"] as? [String] ?? []
        let addresses = entry["endpoints"] as? [String] ?? []
        let contextTokens = entry["context_length"] as? Int ?? 0
        return abilities.contains("tools") && addresses.contains("/api/v1/messages")
            && contextTokens >= minContextTokens
    }

    /// Example: "moonshotai/kimi-k3.2" is from "moonshotai". An id such as "~openai/gpt-latest"
    /// always means the newest model of its kind, and the mark at its start is not part of the name.
    private static func companyID(ofModel id: String) -> String {
        let start = id.components(separatedBy: "/")[0]
        return start.replacingOccurrences(of: "~", with: "")
    }

    /// Most names start with the company: "MoonshotAI: Kimi K3.2".
    private static func splitName(_ fullName: String) -> (company: String?, model: String) {
        guard let separator = fullName.range(of: ": ") else {
            return (nil, fullName)
        }
        return (String(fullName[..<separator.lowerBound]), String(fullName[separator.upperBound...]))
    }

    /// Some models leave out the company in their name, but others of the same company have it.
    private static func readCompanyNames(_ entries: [[String: Any]]) -> [String: String] {
        var names = [routerCompanyID: "OpenRouter"]
        for entry in entries {
            guard let id = entry["id"] as? String, let fullName = entry["name"] as? String,
                  let companyName = splitName(fullName).company else {
                continue
            }
            let companyID = companyID(ofModel: id)
            if names[companyID] == nil {
                names[companyID] = companyName
            }
        }
        return names
    }

    /// OpenRouter lists the levels from high to low, and Crosscode from low to high.
    /// Levels that Claude Code does not know, such as "minimal", are left out.
    private static func readEffortLevels(_ entry: [String: Any]) -> [EffortLevel] {
        let reasoning = entry["reasoning"] as? [String: Any]
        let names = reasoning?["supported_efforts"] as? [String] ?? []
        return EffortLevel.claudeCodeLevels.filter { names.contains($0.id) }
    }

    private static func describeContext(_ tokens: Int?) -> String {
        guard let tokens else {
            return ""
        }
        let thousand = 1_000.0
        // Many models have a size such as 262144. The exact number is of no use in a list.
        let roundedTokens = (Double(tokens) / thousand).rounded() * thousand
        return ContextUsage.shortNumber(Int(roundedTokens)) + " context"
    }

    /// Example: "$0.30 in, $1.20 out". This is for a million tokens, which the list says once at its top.
    private static func describePrice(_ entry: [String: Any]) -> String {
        let pricing = entry["pricing"] as? [String: Any]
        guard let inputText = pricing?["prompt"] as? String, let outputText = pricing?["completion"] as? String,
              let inputPrice = Double(inputText), let outputPrice = Double(outputText) else {
            return ""
        }
        if inputPrice < 0 || outputPrice < 0 {
            // This is how OpenRouter marks a model that passes the message on to another one.
            return "price varies"
        }
        if inputPrice == 0 && outputPrice == 0 {
            return "free"
        }
        return "\(describeMillion(inputPrice)) in, \(describeMillion(outputPrice)) out"
    }

    private static func describeMillion(_ pricePerToken: Double) -> String {
        let million = 1_000_000.0
        let smallestPriceToShow = 0.01
        let price = pricePerToken * million
        if price > 0 && price < smallestPriceToShow {
            return "under $0.01"
        }
        return String(format: "$%.2f", price)
    }

    /// Companies with the most models come first. Within a company, the order stays the same,
    /// which is from new to old. OpenRouter's own entries choose a model by themselves, so they are at the top.
    private static func groupByCompany(_ models: [AgentModel]) -> [AgentModel] {
        var groups: [String: [AgentModel]] = [:]
        for model in models {
            // Meta has two ids with the same name, and its models belong together.
            groups[model.company?.name ?? "", default: []].append(model)
        }
        let sortedGroups = groups.values.sorted { first, second in
            let isFirstRouter = first[0].company?.id == routerCompanyID
            let isSecondRouter = second[0].company?.id == routerCompanyID
            if isFirstRouter != isSecondRouter {
                return isFirstRouter
            }
            if first.count != second.count {
                return first.count > second.count
            }
            return (first[0].company?.name ?? "") < (second[0].company?.name ?? "")
        }
        return sortedGroups.flatMap { $0 }
    }
}

/// Remembers how much text each model can handle, for when an agent starts.
final class OpenRouterModelLimits: @unchecked Sendable {
    static let shared = OpenRouterModelLimits()

    private let lock = NSLock()
    private var models: [String: AgentModel] = [:]

    func remember(_ newModels: [AgentModel]) {
        lock.withLock {
            for model in newModels {
                models[model.id] = model
            }
        }
    }

    func model(withID id: String) -> AgentModel? {
        return lock.withLock { models[id] }
    }
}

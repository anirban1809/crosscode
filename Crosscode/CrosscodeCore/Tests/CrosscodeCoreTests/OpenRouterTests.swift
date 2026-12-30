import Foundation
import Testing
@testable import CrosscodeCore

struct OpenRouterTests {
    /// Makes one entry of OpenRouter's list of models.
    private func entry(
        _ id: String, _ name: String, tools: Bool = true, endpoint: String = "/api/v1/messages",
        context: Int = 1_048_576, input: String = "0.0000003", output: String = "0.0000012",
        efforts: [String] = []
    ) -> [String: Any] {
        return [
            "id": id, "name": name, "context_length": context,
            "supported_parameters": tools ? ["tools", "reasoning"] : ["reasoning"],
            "endpoints": [endpoint],
            "pricing": ["prompt": input, "completion": output],
            "top_provider": ["max_completion_tokens": 8_000],
            "reasoning": ["supported_efforts": efforts]
        ]
    }

    private func read(_ entries: [[String: Any]]) throws -> [AgentModel] {
        return OpenRouterModels.read(try JSONSerialization.data(withJSONObject: ["data": entries]))
    }

    @Test func readsAModel() throws {
        let entries = [entry("moonshotai/kimi-k3", "MoonshotAI: Kimi K3", efforts: ["max", "high", "low", "none"])]
        let model = try #require(try read(entries).first)
        #expect(model.name == "Kimi K3")
        #expect(model.company == ModelCompany(id: "moonshotai", name: "MoonshotAI"))
        #expect(model.details == "MoonshotAI \u{00B7} 1M context \u{00B7} $0.30 in, $1.20 out")
        #expect(model.effortLevels.map { $0.id } == ["low", "high", "max"])
        #expect(model.contextTokens == 1_048_576)
        #expect(model.maxAnswerTokens == 8_000)
    }

    @Test func leavesOutModelsThatCannotWorkAsAnAgent() throws {
        let models = try read([
            entry("a/no-tools", "A: No tools", tools: false),
            entry("a/background:batch", "A: Background", endpoint: "/api/v1/batches"),
            entry("a/small", "A: Small", context: 16_384),
            entry("a/good", "A: Good")
        ])
        #expect(models.map { $0.id } == ["a/good"])
    }

    @Test func groupsByCompanyWithTheLargestFirst() throws {
        let models = try read([
            entry("zeta/one", "Zeta: One"),
            entry("meta/new", "Meta: New"),
            entry("openrouter/auto", "Auto Router", input: "-1", output: "-1"),
            entry("meta-llama/old", "Meta: Old", input: "0", output: "0"),
            entry("~zeta/latest", "Zeta: Latest"),
            entry("zeta/no-company", "Three"),
            entry("unknown/model", "Something")
        ])
        #expect(models.map { $0.id } == [
            "openrouter/auto", "zeta/one", "~zeta/latest", "zeta/no-company", "meta/new", "meta-llama/old", "unknown/model"
        ])
        #expect(models[0].isDefault)
        #expect(models[0].details == "OpenRouter \u{00B7} 1M context \u{00B7} price varies")
        #expect(models[3].company?.name == "Zeta")
        #expect(models[5].details.hasSuffix("free"))
        #expect(models[6].company?.name == "Unknown")
    }

    @Test func searchesNamesAndCompanies() throws {
        let model = try #require(try read([entry("moonshotai/kimi-k3", "MoonshotAI: Kimi K3")]).first)
        #expect(model.matches(search: "kimi"))
        #expect(model.matches(search: "moonshot k3"))
        #expect(!model.matches(search: "kimi openai"))
    }

    @Test func tellsClaudeCodeWhereToGoAndWhatFits() {
        let limits = OpenRouterModelLimits()
        limits.remember([AgentModel(
            id: "qwen/small", name: "Small", shortName: "Small", details: "", isDefault: false, isOlder: false,
            contextTokens: 40_000, maxAnswerTokens: 64_000)])
        let variables = OpenRouterAgent.variables(
            key: "sk-or-test", address: OpenRouterModels.address, modelID: "qwen/small", limits: limits)
        #expect(variables["ANTHROPIC_BASE_URL"] == "https://openrouter.ai/api")
        #expect(variables["ANTHROPIC_AUTH_TOKEN"] == "sk-or-test")
        #expect(variables["ANTHROPIC_API_KEY"] == "")
        #expect(variables["ANTHROPIC_DEFAULT_HAIKU_MODEL"] == "qwen/small")
        #expect(variables["CLAUDE_CODE_MAX_CONTEXT_TOKENS"] == "40000")
        #expect(variables["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] == "10000")
    }

    @Test func asksForAKeyWhenThereIsNone() async throws {
        let agent = OpenRouterAgent(address: OpenRouterModels.address, readKey: { nil })
        let turn = ChatTurn(
            message: "Hi", canEditFiles: false, folder: NSTemporaryDirectory(), modelID: nil, sessionID: nil)
        do {
            _ = try await agent.chat(turn, onEvent: { _ in })
            Issue.record("It should not start without a key.")
        } catch let error as SignInNeededError {
            #expect(error.harness == .openRouter)
        }
    }

    @Test func usesTheChosenModelForSmallJobs() throws {
        let models = try read([entry("anthropic/claude-haiku", "Anthropic: Haiku"), entry("qwen/free", "Qwen: Free")])
        let info = HarnessInfo(kind: .openRouter, status: .ready, models: models)
        #expect(info.smallModel(for: AgentChoice(harness: .openRouter, modelID: "qwen/free"))?.id == "qwen/free")
    }

    @Test func keepsTheKeyInTheKeychain() throws {
        let service = "app.crosscode.test.\(UUID().uuidString)"
        let key = OpenRouterKey(service: service)
        defer { try? key.remove() }
        #expect(try key.read() == nil)
        try key.save("first")
        try key.save("second")
        // Another object has nothing in memory, so this comes from the Keychain.
        #expect(try OpenRouterKey(service: service).read() == "second")
        try key.remove()
        #expect(try OpenRouterKey(service: service).read() == nil)
    }
}

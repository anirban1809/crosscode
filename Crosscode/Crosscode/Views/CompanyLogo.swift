import CrosscodeCore
import SwiftUI

/// The logo of the company that made a model.
struct ModelLogo: View {
    var model: AgentModel
    var harness: HarnessKind

    var body: some View {
        if let company = model.company {
            CompanyLogo(company: company)
        } else {
            ProviderLogo(harness: harness)
        }
    }
}

/// Shows the first letter of the name for a company whose logo Crosscode does not have.
struct CompanyLogo: View {
    var company: ModelCompany

    var body: some View {
        IconTile {
            if let imageName = Self.imageNames[company.id] {
                Image(imageName)
                    .resizable()
                    .scaledToFit()
                    .frame(width: 18, height: 18)
            } else {
                Text(company.name.prefix(1).uppercased())
                    .font(.system(size: 14, weight: .semibold))
            }
        }
    }

    /// The pictures are in Assets.xcassets. The names on the left are from OpenRouter's model ids.
    /// Most logos come from https://github.com/lobehub/lobe-icons (MIT license).
    private static let imageNames = [
        "aion-labs": "AionLabsLogo",
        "amazon": "AmazonLogo",
        "anthropic": "AnthropicLogo",
        "baidu": "BaiduLogo",
        "bytedance": "ByteDanceLogo",
        "bytedance-seed": "ByteDanceLogo",
        "cohere": "CohereLogo",
        "deepseek": "DeepSeekLogo",
        "fireworks": "FireworksLogo",
        "google": "GoogleLogo",
        "ibm-granite": "IBMLogo",
        // The models of Ant Group have this name.
        "inclusionai": "AntGroupLogo",
        "liquid": "LiquidLogo",
        "meta": "MetaLogo",
        "meta-llama": "MetaLogo",
        "microsoft": "MicrosoftLogo",
        "minimax": "MiniMaxLogo",
        "mistralai": "MistralLogo",
        "moonshotai": "MoonshotLogo",
        "morph": "MorphLogo",
        "nvidia": "NVIDIALogo",
        "openai": "OpenAILogo",
        "openrouter": "OpenRouterLogo",
        "perceptron": "PerceptronLogo",
        "perplexity": "PerplexityLogo",
        "qwen": "QwenLogo",
        "reflection": "ReflectionLogo",
        "rekaai": "RekaLogo",
        "relace": "RelaceLogo",
        "sakana": "SakanaLogo",
        "stepfun": "StepFunLogo",
        "tencent": "TencentLogo",
        "typesafe": "TypeSafeLogo",
        "upstage": "UpstageLogo",
        "x-ai": "XAILogo",
        "xiaomi": "XiaomiLogo",
        "z-ai": "ZAILogo"
    ]
}

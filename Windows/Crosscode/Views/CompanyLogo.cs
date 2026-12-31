namespace Crosscode;

/// <summary>The logo of the company that made a model.</summary>
public sealed class ModelLogo : View
{
    public ModelLogo(AgentModel model, HarnessKind harness)
    {
        Child = model.Company is { } company ? new CompanyLogo(company) : new ProviderLogo(harness);
    }
}

/// <summary>Shows the first letter of the name for a company whose logo Crosscode does not have.</summary>
public sealed class CompanyLogo : View
{
    /// <summary>
    /// The pictures are in LogoShapes.cs. The names on the left are from OpenRouter's model ids.
    /// Most logos come from https://github.com/lobehub/lobe-icons (MIT license).
    /// </summary>
    private static readonly Dictionary<string, string> ImageNames = new()
    {
        ["aion-labs"] = "AionLabsLogo",
        ["amazon"] = "AmazonLogo",
        ["anthropic"] = "AnthropicLogo",
        ["baidu"] = "BaiduLogo",
        ["bytedance"] = "ByteDanceLogo",
        ["bytedance-seed"] = "ByteDanceLogo",
        ["cohere"] = "CohereLogo",
        ["deepseek"] = "DeepSeekLogo",
        ["fireworks"] = "FireworksLogo",
        ["google"] = "GoogleLogo",
        ["ibm-granite"] = "IBMLogo",
        // The models of Ant Group have this name.
        ["inclusionai"] = "AntGroupLogo",
        ["liquid"] = "LiquidLogo",
        ["meta"] = "MetaLogo",
        ["meta-llama"] = "MetaLogo",
        ["microsoft"] = "MicrosoftLogo",
        ["minimax"] = "MiniMaxLogo",
        ["mistralai"] = "MistralLogo",
        ["moonshotai"] = "MoonshotLogo",
        ["morph"] = "MorphLogo",
        ["nvidia"] = "NVIDIALogo",
        ["openai"] = "OpenAILogo",
        ["openrouter"] = "OpenRouterLogo",
        ["perceptron"] = "PerceptronLogo",
        ["perplexity"] = "PerplexityLogo",
        ["qwen"] = "QwenLogo",
        ["reflection"] = "ReflectionLogo",
        ["rekaai"] = "RekaLogo",
        ["relace"] = "RelaceLogo",
        ["sakana"] = "SakanaLogo",
        ["stepfun"] = "StepFunLogo",
        ["tencent"] = "TencentLogo",
        ["typesafe"] = "TypeSafeLogo",
        ["upstage"] = "UpstageLogo",
        ["x-ai"] = "XAILogo",
        ["xiaomi"] = "XiaomiLogo",
        ["z-ai"] = "ZAILogo"
    };

    public CompanyLogo(ModelCompany company)
    {
        if (ImageNames.TryGetValue(company.Id, out string? imageName))
        {
            Child = new IconTile(new LogoPicture(imageName));
            return;
        }
        string letter = company.Name.First(1).ToUpperInvariant();
        Child = new IconTile(Ui.Text(letter, 14).Weight(FontWeights.SemiBold));
    }
}

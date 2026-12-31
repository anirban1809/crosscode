import CrosscodeCore
import SwiftUI

/// The logo of the company that makes the models of an agent.
struct ProviderLogo: View {
    var harness: HarnessKind

    var body: some View {
        IconTile {
            Image(imageName)
                .resizable()
                .scaledToFit()
                .frame(width: 18, height: 18)
        }
    }

    /// The pictures are in Assets.xcassets.
    private var imageName: String {
        switch harness {
        case .claudeCode: return "AnthropicLogo"
        case .codex: return "OpenAILogo"
        case .antigravity: return "GoogleLogo"
        case .openCode: return "OpenCodeLogo"
        case .grokBuild: return "XAILogo"
        case .museCode: return "MetaLogo"
        case .kiro: return "KiroLogo"
        case .openRouter: return "OpenRouterLogo"
        }
    }
}

/// The rounded square behind an icon in a list.
struct IconTile<Icon: View>: View {
    @ViewBuilder var icon: Icon

    var body: some View {
        icon
            .foregroundStyle(Theme.ink)
            .frame(width: 32, height: 32)
            .background(Theme.bubble, in: RoundedRectangle(cornerRadius: 9))
            .accessibilityHidden(true)
    }
}

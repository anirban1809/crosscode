import CrosscodeCore
import SwiftUI

/// The part of Settings where the user adds or removes their OpenRouter key.
struct OpenRouterSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    var harness: HarnessInfo
    /// How many models there are, or why there are none.
    var modelDetails: String
    @State private var typedKey = ""
    @State private var isChecking = false
    @State private var problem = ""

    var body: some View {
        SettingsSection(title: "OpenRouter") {
            SettingsRow(title: "API key", details: keyDetails) {
                if isKeySaved {
                    Text("Saved").foregroundStyle(Theme.soft)
                    Button("Remove", action: removeKey)
                        .buttonStyle(MainButtonStyle())
                        .accessibilityLabel("Remove the OpenRouter key")
                } else {
                    keyField
                }
            }
            SettingsRow(title: "Models", details: modelDetails) {
                if harness.status == .notInstalled {
                    Button("Install Claude Code") { model.offerInstallation(of: .openRouter) }
                        .buttonStyle(MainButtonStyle())
                } else {
                    TextLink(isKeySaved ? "Manage keys" : "Get a key") { openURL(OpenRouterModels.keysPage) }
                }
            }
        }
    }

    private var keyField: some View {
        HStack(spacing: 10) {
            BorderedField(
                label: "OpenRouter API key", example: "sk-or-...", text: $typedKey, usesCodeFont: true, isSecret: true)
                .frame(width: 240)
                .onSubmit(saveKey)
            if isChecking {
                Spinner()
            }
            Button("Save", action: saveKey)
                .buttonStyle(MainButtonStyle(isPrimary: true))
                .disabled(trimmedKey.isEmpty || isChecking)
                .accessibilityLabel("Save the OpenRouter key")
        }
    }

    private var keyDetails: String {
        if !problem.isEmpty {
            return problem
        }
        return "Kept in the Keychain of this Mac. OpenRouter charges you for what you use."
    }

    private var isKeySaved: Bool {
        switch harness.status {
        case .ready, .unavailable: return true
        case .loading, .notInstalled, .signInNeeded: return false
        }
    }

    private var trimmedKey: String { return typedKey.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func saveKey() {
        if trimmedKey.isEmpty || isChecking {
            return
        }
        problem = ""
        isChecking = true
        Task {
            do {
                try await model.saveOpenRouterKey(trimmedKey)
                typedKey = ""
            } catch {
                problem = error.localizedDescription
            }
            isChecking = false
        }
    }

    private func removeKey() {
        problem = ""
        do {
            try model.removeOpenRouterKey()
        } catch {
            problem = error.localizedDescription
        }
    }
}

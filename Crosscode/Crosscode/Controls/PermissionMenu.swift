import CrosscodeCore
import SwiftUI

/// What the agent may do without asking first, and what happens when the user chooses something else.
struct PermissionChoice {
    var sessionMode: SessionMode
    /// What the user chose. It may not work with this agent, and then another one counts.
    var mode: PermissionMode
    var onChoose: (PermissionMode) -> Void
}

/// Chooses what the agent may do without asking first. Stands in the message box.
struct PermissionMenu: View {
    static let name = "Permissions"

    var agent: AgentChoice?
    var choice: PermissionChoice
    var showsName = true
    var opensAbove = false

    var body: some View {
        MenuButton(name: Self.name, width: 400, opensAbove: opensAbove) {
            PermissionMode.allCases.map { mode in
                let reasonUnavailable = mode.reasonUnavailable(for: harness, in: choice.sessionMode)
                return MenuItem(
                    title: mode.label, details: reasonUnavailable ?? mode.explanation(for: harness),
                    isChosen: mode == currentMode, isEnabled: reasonUnavailable == nil
                ) {
                    choice.onChoose(mode)
                }
            }
        } label: {
            MenuLabel(icon: icon, title: showsName ? currentMode.label : "")
                .foregroundStyle(currentMode == .bypassPermissions ? Theme.bad : Theme.soft)
        }
        .tip(currentMode.explanation(for: harness))
        .accessibilityValue(currentMode.label)
    }

    private var harness: HarnessKind { return agent?.harness ?? .claudeCode }

    private var currentMode: PermissionMode { return choice.mode.adjusted(for: harness, in: choice.sessionMode) }

    private var icon: String {
        switch currentMode {
        case .plan: return "map"
        case .manual: return "hand.raised"
        case .acceptEdits: return "pencil.line"
        case .auto: return "checkmark.shield"
        case .dontAsk: return "nosign"
        case .bypassPermissions: return "exclamationmark.shield"
        }
    }
}

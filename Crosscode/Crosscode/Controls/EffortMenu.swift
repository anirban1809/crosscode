import CrosscodeCore
import SwiftUI

/// Chooses how long the model may think. Hidden for models that have no such choice.
struct EffortMenu: View {
    static let name = "Effort"

    @Environment(AppModel.self) private var model
    var agent: AgentChoice?
    var showsName = true
    var hasBorder = false
    var opensAbove = false
    var onChoose: (AgentChoice) -> Void

    var body: some View {
        if let agent, !levels.isEmpty {
            MenuButton(name: Self.name, width: 270, hasBorder: hasBorder, opensAbove: opensAbove, alignsRight: true) {
                items(for: agent)
            } label: {
                MenuLabel(icon: "gauge.with.dots.needle.50percent", title: showsName ? title(for: agent) : "")
            }
            .tip("How long the model may think. More effort is slower and uses more of your plan.")
            .accessibilityValue(title(for: agent))
        }
    }

    private var levels: [EffortLevel] {
        guard let agent else {
            return []
        }
        return model.effortLevels(of: agent)
    }

    /// Until the user chooses a level, the agent uses its own setting, and no level is marked.
    private func title(for agent: AgentChoice) -> String {
        guard let effort = agent.effort else {
            return Self.name
        }
        return "\(effort.label) effort"
    }

    private func items(for agent: AgentChoice) -> [MenuItem] {
        return levels.map { level in
            MenuItem(title: level.label, isChosen: level == agent.effort) { choose(level, for: agent) }
        }
    }

    private func choose(_ effort: EffortLevel, for agent: AgentChoice) {
        var newChoice = agent
        newChoice.effort = effort
        onChoose(newChoice)
    }
}

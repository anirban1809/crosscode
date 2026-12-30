/// How long a model may think before it answers. More effort gives better answers to
/// hard questions, but takes longer and uses more of the plan.
///
/// The agents tell Crosscode which levels each model has, so this is their own name
/// for the level and not a fixed list.
public struct EffortLevel: Codable, Hashable, Identifiable, Sendable {
    public var id: String

    public init(_ id: String) {
        self.id = id
    }

    /// From low to high. Antigravity lists its levels in another order.
    static let antigravityLevels = ["low", "medium", "high", "xhigh", "max"].map { EffortLevel($0) }

    /// Puts the levels in the order from low to high. Levels that Crosscode does not know come last.
    static func sort(_ levels: [EffortLevel]) -> [EffortLevel] {
        let knownLevels = ["none", "minimal"].map { EffortLevel($0) } + antigravityLevels
        let otherLevels = levels.filter { !knownLevels.contains($0) }
        return knownLevels.filter { levels.contains($0) } + otherLevels
    }

    /// Claude Code knows the same ones.
    static let claudeCodeLevels = antigravityLevels

    public init(from decoder: Decoder) throws {
        id = try decoder.singleValueContainer().decode(String.self)
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(id)
    }

    public var label: String {
        if id == "xhigh" {
            return "Extra high"
        }
        return id.capitalized
    }
}

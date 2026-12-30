import Foundation

/// The text of a skill file, with its parts. Changing a part leaves the rest of the file as it is.
public struct SkillText: Equatable, Sendable {
    /// Agents do not accept longer ones.
    public static let maxNameLength = 64
    public static let maxDetailsLength = 1024

    public var wholeFile: String

    public init(_ wholeFile: String = "") {
        self.wholeFile = wholeFile
    }

    /// Empty when the file has no name in it. The agent then uses the name of the folder or the file.
    public var name: String {
        get { return SkillFile.fields(in: wholeFile)["name"] ?? "" }
        set { setField("name", to: newValue) }
    }

    /// What the skill does, and when the agent should use it.
    public var details: String {
        get { return SkillFile.fields(in: wholeFile)["description"] ?? "" }
        set { setField("description", to: newValue) }
    }

    /// Everything below the fields.
    public var instructions: String {
        get { return SkillFile.textBelowFields(in: wholeFile) }
        set {
            if newValue != instructions {
                wholeFile = SkillFile.replacingTextBelowFields(in: wholeFile, with: newValue)
            }
        }
    }

    private mutating func setField(_ fieldName: String, to newValue: String) {
        // Text fields also report a change when the text is still the same.
        if newValue != SkillFile.fields(in: wholeFile)[fieldName] ?? "" {
            wholeFile = SkillFile.replacingField(fieldName, in: wholeFile, with: newValue)
        }
    }

    /// Turns "Release Notes" into "release-notes". Agents only accept small letters, digits and "-".
    public static func cleanName(_ name: String) -> String {
        // Turns letters such as "é" into "e".
        let plainName = name.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: nil)
        let allowedCharacters = "abcdefghijklmnopqrstuvwxyz0123456789"
        var words: [String] = [""]
        for character in plainName {
            if allowedCharacters.contains(character) {
                words[words.count - 1].append(character)
            } else if character.isWhitespace || character == "-" || character == "_" {
                words.append("")
            }
        }
        return words.filter { !$0.isEmpty }.joined(separator: "-")
    }

    /// Cleans up what the user typed. The parts that were not changed stay as they are.
    mutating func tidy(before: SkillText?) {
        if name != before?.name {
            name = SkillText.cleanName(name)
        }
        if details != before?.details {
            details = details.trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }

    /// Why an agent could not use this skill, or nil when all is well. `before` is nil for a new skill.
    /// Only looks at what was changed, so an unusual skill that works can still be edited.
    func problem(before: SkillText?) -> String? {
        if name != before?.name {
            if name.isEmpty {
                return "Give the skill a name with letters or digits."
            }
            if name.count > SkillText.maxNameLength {
                return "The name can have at most \(SkillText.maxNameLength) characters."
            }
        }
        if details != before?.details {
            if details.isEmpty {
                return "Add a description. Agents read it to decide when to use the skill."
            }
            if details.count > SkillText.maxDetailsLength {
                return "The description has \(details.count) characters. "
                    + "Agents accept at most \(SkillText.maxDetailsLength)."
            }
        }
        let hasNoInstructions = instructions.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        if hasNoInstructions && instructions != before?.instructions {
            return "Write the instructions first."
        }
        return nil
    }
}

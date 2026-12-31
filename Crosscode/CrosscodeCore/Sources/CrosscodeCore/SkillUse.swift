import Foundation

/// Lets every agent use every skill. The user types "/" and the name of a skill:
///
///     /grill-me about the plan above
///
/// An agent that has the skill starts it itself. Any other agent gets the instructions with the message,
/// so nothing has to be copied to its own folders.
public enum SkillUse {
    /// The skills that this agent can use. Its own come first, so when two have the same name,
    /// the agent's own one counts.
    public static func skills(for harness: HarnessKind, from allSkills: [Skill]) -> [Skill] {
        let ownSkills = allSkills.filter { $0.harness == harness }
        // Without its file, a skill only works in the agent that has it.
        let otherSkills = allSkills.filter { $0.harness != harness && $0.file != nil }

        var usableSkills: [Skill] = []
        var knownNames: Set<String> = []
        for skill in ownSkills + otherSkills {
            let name = skill.shortName.lowercased()
            if !knownNames.contains(name) {
                knownNames.insert(name)
                usableSkills.append(skill)
            }
        }
        return usableSkills
    }

    /// The skills that the user may be typing the name of.
    public static func suggestions(for message: String, from usableSkills: [Skill]) -> [Skill] {
        let typedText = message.lowercased()
        guard typedText.hasPrefix("/") else {
            return []
        }
        return usableSkills.filter { $0.typedText.lowercased().hasPrefix(typedText) }
    }

    /// True when the message starts like "/name". A path such as "/Users/me" does not.
    public static func mayUseSkill(_ message: String) -> Bool {
        return split(message) != nil
    }

    /// What to send to the agent. A message that uses no known skill stays the same,
    /// because the agent can have a command with that name.
    public static func prepare(_ message: String, for harness: HarnessKind, from allSkills: [Skill]) throws -> String {
        guard let (name, request) = split(message) else {
            return message
        }
        // The full name, such as "tools:pdf", can mean another skill than the short one.
        let usableSkills = skills(for: harness, from: allSkills)
        let skill = allSkills.first { $0.harness == harness && isSame($0.name, name) }
            ?? usableSkills.first { isSame($0.shortName, name) || isSame($0.name, name) }
        guard let skill else {
            return message
        }
        // Muse Code ignores the skills of a project until the user trusts it in the terminal.
        // Kiro only knows "/name" in its own terminal screen. From here, it reads that as ordinary text.
        let mayIgnoreSkill = harness == .kiro || (harness == .museCode && skill.origin == .project)
        if skill.harness == harness && !mayIgnoreSkill {
            return startOwnSkill(skill, request: request)
        }
        return try includeInstructions(of: skill, request: request)
    }

    private static func isSame(_ first: String, _ second: String) -> Bool {
        return first.lowercased() == second.lowercased()
    }

    /// Splits "/grill-me about this" into "grill-me" and "about this".
    private static func split(_ message: String) -> (name: String, request: String)? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines)
        guard text.hasPrefix("/") else {
            return nil
        }
        let textAfterSlash = text.dropFirst()
        let name = textAfterSlash.prefix { !$0.isWhitespace }
        if name.isEmpty || name.contains("/") {
            return nil
        }
        let request = textAfterSlash.dropFirst(name.count).trimmingCharacters(in: .whitespacesAndNewlines)
        return (String(name), request)
    }

    private static func startOwnSkill(_ skill: Skill, request: String) -> String {
        // Codex starts a skill with "$" in front of its name. The others use "/".
        let firstCharacter = skill.harness == .codex ? "$" : "/"
        let start = firstCharacter + skill.name
        return request.isEmpty ? start : start + " " + request
    }

    private static func includeInstructions(of skill: Skill, request: String) throws -> String {
        guard let file = skill.file else {
            throw CrosscodeError("Crosscode can't find the file of the skill \"\(skill.name)\".")
        }
        let text: String
        do {
            text = try String(contentsOfFile: file, encoding: .utf8)
        } catch {
            throw CrosscodeError("Crosscode can't read the skill \"\(skill.name)\": \(error.localizedDescription)")
        }
        // Skills can have this mark in the place where the user's request belongs.
        let instructions = SkillFile.instructions(in: text).replacingOccurrences(of: "$ARGUMENTS", with: request)
        let folder = URL(fileURLWithPath: file).deletingLastPathComponent().path
        var parts = [
            "I want you to use the skill \"\(skill.shortName)\". Follow the instructions in it now. "
                + "Other files that it mentions are in \(folder)",
            "<skill>\n\(instructions)\n</skill>"
        ]
        if !request.isEmpty {
            parts.append("My request: " + request)
        }
        return parts.joined(separator: "\n\n")
    }
}

import Foundation

/// The file of a skill, while the user reads or edits it.
public struct SkillDocument: Equatable, Sendable {
    /// Another app changed the file while the user was editing it.
    public struct OtherVersionError: Error {}

    public internal(set) var skill: Skill
    /// The path of the file.
    public internal(set) var file: String
    public var text: SkillText
    /// The text as it was on disk when it was last read or saved.
    public private(set) var savedText: SkillText

    public init(skill: Skill) throws {
        guard let file = skill.file else {
            throw CrosscodeError("Crosscode could not find the file of this skill, so it can't show or change it.")
        }
        self.skill = skill
        self.file = file
        text = try SkillDocument.read(file)
        savedText = text
    }

    public var hasUnsavedEdits: Bool { return text != savedText }

    private static func read(_ file: String) throws -> SkillText {
        let text = try String(contentsOfFile: file, encoding: .utf8)
        // Files from Windows have two characters at the end of each line.
        return SkillText(text.replacingOccurrences(of: "\r\n", with: "\n"))
    }

    /// Throws `OtherVersionError` when another app changed the file in the meantime,
    /// unless `replacesOtherVersion` is true.
    mutating func write(replacesOtherVersion: Bool) throws {
        if !replacesOtherVersion {
            let textOnDisk = try SkillDocument.read(file)
            if textOnDisk != savedText && textOnDisk != text {
                throw OtherVersionError()
            }
        }
        // Many people keep their skills in another folder and link to them. Without this,
        // saving would put a separate file in the place of the link.
        let realFile = URL(fileURLWithPath: file).resolvingSymlinksInPath()
        // Writes a new file first and then swaps them, so a crash can't leave half a file.
        try Data(text.wholeFile.utf8).write(to: realFile, options: .atomic)
        savedText = text
    }
}

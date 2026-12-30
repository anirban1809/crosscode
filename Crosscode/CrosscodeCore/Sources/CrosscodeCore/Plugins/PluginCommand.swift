import Foundation

/// A command from plugin.json, as a list of words. The first word is the program.
///
/// The user agrees to the exact command before the plugin can run it. A script can only fill in
/// the blanks, such as "{version}" in ["git", "log", "{version}..HEAD"].
enum PluginCommand {
    /// These run their words as code. A blank could then become any other command.
    private static let programsThatRunCode: Set<String> = [
        "sh", "bash", "zsh", "dash", "ksh", "fish", "env", "xargs", "eval", "sudo", "ssh", "awk", "sed",
        "python", "python3", "node", "deno", "bun", "ruby", "perl", "php", "osascript", "swift"
    ]

    /// Nil when the command can be used.
    static func findProblem(in words: [String]) -> String? {
        guard let program = words.first, !program.isEmpty else {
            return "is empty."
        }
        if program.contains("/") {
            return "has to start with the name of a program, not with a path."
        }
        if !blanks(in: program).isEmpty {
            return "can't have a blank as its program."
        }
        let hasBlanks = words.contains { !blanks(in: $0).isEmpty }
        if hasBlanks && programsThatRunCode.contains(program) {
            return "can't have blanks, because \(program) would run their text as code."
        }
        return nil
    }

    /// The names between braces. Example: "{start}..{end}" gives "start" and "end".
    static func blanks(in word: String) -> [String] {
        var names: [String] = []
        for part in word.components(separatedBy: "{").dropFirst() {
            guard let end = part.firstIndex(of: "}") else {
                continue
            }
            let name = String(part[..<end])
            let isName = !name.isEmpty && name.allSatisfy { $0.isLetter || $0.isNumber }
            if isName {
                names.append(name)
            }
        }
        return names
    }

    /// Puts the values in the blanks. Each word stays one word, whatever is in the value.
    static func fill(_ words: [String], with values: [String: String]) throws -> [String] {
        return try words.map { word in
            var filledWord = ""
            var rest = word[...]
            for name in blanks(in: word) {
                guard let value = values[name], let blank = rest.range(of: "{\(name)}") else {
                    throw CrosscodeError("The command needs a value for \"\(name)\".")
                }
                filledWord += rest[..<blank.lowerBound]
                filledWord += value
                rest = rest[blank.upperBound...]
            }
            filledWord += rest
            // A value such as "--output=file" would otherwise change what the command does.
            if filledWord.hasPrefix("-") && !word.hasPrefix("-") {
                throw CrosscodeError("The value for \"\(word)\" can't start with a dash.")
            }
            return filledWord
        }
    }

    /// The command as the user would type it.
    static func describe(_ words: [String]) -> String {
        return words.map { $0.contains(" ") ? "\"\($0)\"" : $0 }.joined(separator: " ")
    }
}

import Foundation

/// Says in one line what a command did, for agents that don't describe their commands.
/// Only commands with one plain meaning get a description. For all others, this shows the command itself,
/// because a wrong description is worse than none.
enum CommandSummary {
    private static let maxCharacters = 100

    private static let testCommands = [
        "npm test", "npm run test", "yarn test", "pnpm test", "bun test", "go test", "cargo test", "swift test",
        "dotnet test", "make test", "pytest", "python -m pytest", "python3 -m pytest", "jest", "npx jest",
        "vitest", "npx vitest"
    ]
    private static let buildCommands = [
        "npm run build", "yarn build", "pnpm build", "pnpm run build", "bun run build", "go build", "cargo build",
        "swift build", "dotnet build", "make build"
    ]
    private static let installCommands = [
        "npm install", "npm ci", "npm i", "yarn install", "yarn add", "pnpm install", "pnpm add", "bun install",
        "bun add", "pip install", "pip3 install"
    ]

    static func describe(_ command: String) -> String {
        let trimmedCommand = command.trimmingCharacters(in: .whitespacesAndNewlines)
        let meaning = splitWords(trimmedCommand).flatMap { describe(words: $0, command: trimmedCommand) }
        return shorten(meaning ?? "Ran \(trimmedCommand)", to: maxCharacters)
    }

    private static func describe(words: [String], command: String) -> String? {
        guard let program = words.first else {
            return nil
        }
        if startsWithOne(of: testCommands, words) {
            return "Ran the tests with \(command)"
        }
        if startsWithOne(of: buildCommands, words) {
            return "Built the project with \(command)"
        }
        if startsWithOne(of: installCommands, words) {
            return "Installed packages with \(command)"
        }

        let arguments = Array(words.dropFirst())
        let values = arguments.filter { !$0.hasPrefix("-") }
        switch program {
        case "cat", "nl", "head", "tail":
            // A number says how many lines to show, as in "head -n 20 main.js".
            return describeReading(values.filter { Int($0) == nil })
        case "sed":
            // "sed -n 5,20p main.js" only shows lines. Other forms can change the file.
            guard arguments.first == "-n", values.count > 1, values[0].hasSuffix("p") else {
                return nil
            }
            return arguments.count == values.count + 1 ? describeReading(Array(values.dropFirst())) : nil
        case "rg", "grep":
            return findPattern(in: arguments).map { "Searched for \($0)" }
        case "ls":
            return values.isEmpty ? "Listed the files" : "Listed the files in \(EditSummary.join(values))"
        case "git":
            return describeGit(arguments)
        case "mkdir":
            return values.isEmpty ? nil : "Created the folder \(EditSummary.join(values))"
        case "rm":
            return values.isEmpty ? nil : "Deleted \(EditSummary.join(values))"
        case "mv" where arguments.count == 2 && values.count == 2:
            return "Moved \(values[0]) to \(values[1])"
        case "cp" where values.count == 2:
            return "Copied \(values[0]) to \(values[1])"
        default:
            return nil
        }
    }

    private static func startsWithOne(of commands: [String], _ words: [String]) -> Bool {
        return commands.contains { command in
            words.starts(with: command.components(separatedBy: " "))
        }
    }

    private static func describeReading(_ paths: [String]) -> String? {
        if paths.isEmpty {
            return nil
        }
        let names = paths.map { ($0 as NSString).lastPathComponent }
        return "Read \(EditSummary.join(names))"
    }

    private static func describeGit(_ arguments: [String]) -> String? {
        switch arguments.first {
        case "status": return "Checked which files have changes"
        case "diff": return "Looked at the changes"
        case "log": return "Looked at the latest commits"
        default: return nil
        }
    }

    /// The text that "rg" or "grep" looks for. Nil when an option makes it unclear which part that is.
    private static func findPattern(in arguments: [String]) -> String? {
        let optionsWithValue: Set<String> = [
            "-g", "--glob", "-t", "--type", "-A", "-B", "-C", "-m", "--max-count", "--max-depth"
        ]
        // With these, the first value is not the text to look for.
        let otherUses: Set<String> = ["-e", "-f", "--regexp", "--file", "--files", "--type-list"]
        var isOptionValue = false
        for argument in arguments {
            if otherUses.contains(argument) {
                return nil
            }
            if isOptionValue {
                isOptionValue = false
            } else if optionsWithValue.contains(argument) {
                isOptionValue = true
            } else if !argument.hasPrefix("-") {
                return argument
            }
        }
        return nil
    }

    /// Splits a command into its words, without their quotes. Nil when it is more than one plain command,
    /// such as "cd app && rm a.txt", or when the shell would still replace a part of it.
    static func splitWords(_ command: String) -> [String]? {
        var words: [String] = []
        var word = ""
        var hasWord = false
        /// The quote that is open. Nil outside of quotes.
        var openQuote: Character?
        var isAfterBackslash = false

        for character in command {
            if isAfterBackslash && (character == " " || character == "\"" || character == "'") {
                // The backslash gives this character another meaning.
                return nil
            }
            isAfterBackslash = character == "\\" && openQuote != "'"

            let isReplaced = character == "$" || character == "`"
            if isReplaced && openQuote != "'" {
                return nil
            }
            if let quote = openQuote {
                if character == quote {
                    openQuote = nil
                } else {
                    word.append(character)
                }
            } else if character == "\"" || character == "'" {
                openQuote = character
                hasWord = true
            } else if character.isNewline || ";|&<>()".contains(character) {
                return nil
            } else if character == " " || character == "\t" {
                if hasWord {
                    words.append(word)
                }
                word = ""
                hasWord = false
            } else {
                word.append(character)
                hasWord = true
            }
        }
        if openQuote != nil {
            return nil
        }
        if hasWord {
            words.append(word)
        }
        return words
    }
}

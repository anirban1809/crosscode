namespace Crosscode.Core;

/// <summary>
/// Says in one line what a command did, for agents that don't describe their commands.
/// Only commands with one plain meaning get a description. For all others, this shows the command itself,
/// because a wrong description is worse than none.
/// </summary>
internal static class CommandSummary
{
    private const int MaxCharacters = 100;

    private static readonly string[] TestCommands =
    [
        "npm test", "npm run test", "yarn test", "pnpm test", "bun test", "go test", "cargo test", "swift test",
        "dotnet test", "make test", "pytest", "python -m pytest", "python3 -m pytest", "jest", "npx jest",
        "vitest", "npx vitest"
    ];

    private static readonly string[] BuildCommands =
    [
        "npm run build", "yarn build", "pnpm build", "pnpm run build", "bun run build", "go build", "cargo build",
        "swift build", "dotnet build", "make build"
    ];

    private static readonly string[] InstallCommands =
    [
        "npm install", "npm ci", "npm i", "yarn install", "yarn add", "pnpm install", "pnpm add", "bun install",
        "bun add", "pip install", "pip3 install"
    ];

    /// <summary>Options of "rg" and "grep" that are followed by a value.</summary>
    private static readonly HashSet<string> SearchOptionsWithValue =
        ["-g", "--glob", "-t", "--type", "-A", "-B", "-C", "-m", "--max-count", "--max-depth"];

    /// <summary>With these, the first value is not the text to look for.</summary>
    private static readonly HashSet<string> OtherSearchOptions =
        ["-e", "-f", "--regexp", "--file", "--files", "--type-list"];

    public static string Describe(string command)
    {
        string trimmedCommand = command.Trim();
        List<string>? words = SplitWords(trimmedCommand);
        string? meaning = words is null ? null : DescribeWords(words, trimmedCommand);
        return TextTools.Shorten(meaning ?? $"Ran {trimmedCommand}", MaxCharacters);
    }

    private static string? DescribeWords(List<string> words, string command)
    {
        if (words.Count == 0)
        {
            return null;
        }
        if (StartsWithOneOf(TestCommands, words))
        {
            return $"Ran the tests with {command}";
        }
        if (StartsWithOneOf(BuildCommands, words))
        {
            return $"Built the project with {command}";
        }
        if (StartsWithOneOf(InstallCommands, words))
        {
            return $"Installed packages with {command}";
        }

        List<string> arguments = words[1..];
        List<string> values = [.. arguments.Where(argument => !argument.StartsWith('-'))];
        switch (words[0])
        {
            // The second line has the names that Windows and PowerShell use.
            case "cat" or "nl" or "head" or "tail":
            case "type" or "Get-Content":
                // A number says how many lines to show, as in "head -n 20 main.js".
                return DescribeReading([.. values.Where(value => !int.TryParse(value, out _))]);
            case "sed":
                // "sed -n 5,20p main.js" only shows lines. Other forms can change the file.
                bool onlyShowsLines = values.Count > 1 && arguments[0] == "-n" && values[0].EndsWith('p')
                    && arguments.Count == values.Count + 1;
                return onlyShowsLines ? DescribeReading(values[1..]) : null;
            case "rg" or "grep":
                return FindPattern(arguments) is { } pattern ? $"Searched for {pattern}" : null;
            case "ls" or "Get-ChildItem":
                return values.Count == 0 ? "Listed the files" : $"Listed the files in {EditSummary.Join(values)}";
            case "git":
                return DescribeGit(arguments);
            case "mkdir":
                return values.Count == 0 ? null : $"Created the folder {EditSummary.Join(values)}";
            case "rm":
                return values.Count == 0 ? null : $"Deleted {EditSummary.Join(values)}";
            case "mv" when arguments.Count == 2 && values.Count == 2:
                return $"Moved {values[0]} to {values[1]}";
            case "cp" when values.Count == 2:
                return $"Copied {values[0]} to {values[1]}";
            default:
                return null;
        }
    }

    private static bool StartsWithOneOf(string[] commands, List<string> words)
    {
        foreach (string command in commands)
        {
            string[] commandWords = command.Split(' ');
            if (words.Take(commandWords.Length).SequenceEqual(commandWords))
            {
                return true;
            }
        }
        return false;
    }

    private static string? DescribeReading(List<string> paths)
    {
        return paths.Count == 0 ? null : $"Read {EditSummary.Join([.. paths.Select(PathTools.LastPart)])}";
    }

    private static string? DescribeGit(List<string> arguments)
    {
        return arguments.FirstOrDefault() switch
        {
            "status" => "Checked which files have changes",
            "diff" => "Looked at the changes",
            "log" => "Looked at the latest commits",
            _ => null
        };
    }

    /// <summary>
    /// The text that "rg" or "grep" looks for. Null when an option makes it unclear which part that is.
    /// </summary>
    private static string? FindPattern(List<string> arguments)
    {
        bool isOptionValue = false;
        foreach (string argument in arguments)
        {
            if (OtherSearchOptions.Contains(argument))
            {
                return null;
            }
            if (isOptionValue)
            {
                isOptionValue = false;
            }
            else if (SearchOptionsWithValue.Contains(argument))
            {
                isOptionValue = true;
            }
            else if (!argument.StartsWith('-'))
            {
                return argument;
            }
        }
        return null;
    }

    /// <summary>
    /// Splits a command into its words, without their quotes. Null when it is more than one plain command,
    /// such as "cd app &amp;&amp; rm a.txt", or when the shell would still replace a part of it.
    /// </summary>
    private static List<string>? SplitWords(string command)
    {
        List<string> words = [];
        string word = "";
        bool hasWord = false;
        // The quote that is open. Null outside of quotes.
        char? openQuote = null;
        bool isAfterBackslash = false;

        foreach (char character in command)
        {
            if (isAfterBackslash && character is (' ' or '"' or '\''))
            {
                // The backslash gives this character another meaning.
                return null;
            }
            isAfterBackslash = character == '\\' && openQuote != '\'';

            bool isReplaced = character is '$' or '`';
            if (isReplaced && openQuote != '\'')
            {
                return null;
            }
            if (openQuote is not null)
            {
                if (character == openQuote)
                {
                    openQuote = null;
                }
                else
                {
                    word += character;
                }
            }
            else if (character is '"' or '\'')
            {
                openQuote = character;
                hasWord = true;
            }
            else if (";|&<>()\r\n".Contains(character))
            {
                return null;
            }
            else if (character is ' ' or '\t')
            {
                if (hasWord)
                {
                    words.Add(word);
                }
                word = "";
                hasWord = false;
            }
            else
            {
                word += character;
                hasWord = true;
            }
        }
        if (openQuote is not null)
        {
            return null;
        }
        if (hasWord)
        {
            words.Add(word);
        }
        return words;
    }
}

namespace Crosscode.Core;

/// <summary>
/// Finds the names of functions and types in code, by the words that such lines start with.
/// It knows the usual forms of many languages, but not every form.
/// A name that it misses only makes a summary plainer.
/// </summary>
internal static class CodeNames
{
    /// <summary>Words that can stand before the word that says what is declared.</summary>
    private static readonly HashSet<string> Modifiers =
    [
        "export", "default", "public", "private", "internal", "fileprivate", "protected", "static", "async",
        "final", "override", "open", "abstract", "sealed", "partial", "mutating", "virtual", "pub", "unsafe",
        "inline", "suspend", "data", "declare", "indirect", "nonisolated"
    ];

    private static readonly HashSet<string> DeclaringWords =
    [
        "function", "function*", "func", "fn", "fun", "def", "class", "struct", "enum", "interface", "protocol",
        "extension", "trait", "impl", "type", "record", "namespace", "module", "actor"
    ];

    private static readonly HashSet<string> VariableWords = ["const", "let", "var"];

    /// <summary>These also stand before a bracket, but don't name a function.</summary>
    private static readonly HashSet<string> ControlWords =
    [
        "if", "else", "for", "foreach", "while", "switch", "catch", "return", "await", "new", "throw", "using",
        "lock", "do", "try", "case", "function", "super", "this", "base"
    ];

    /// <summary>Languages where a function can start with only its name, such as "render(items) {".</summary>
    private static readonly HashSet<string> LanguagesWithBareFunctions =
    [
        ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".java", ".cs", ".dart", ".c", ".h", ".cpp", ".hpp", ".cc", ".php"
    ];

    /// <summary>
    /// In these files, a line that starts with "type" or "class" is an ordinary sentence or a setting.
    /// </summary>
    private static readonly HashSet<string> FilesWithoutCode =
    [
        "", ".md", ".markdown", ".txt", ".rst", ".json", ".yaml", ".yml", ".toml", ".html", ".xml", ".css", ".csv"
    ];

    /// <summary>The function or type that starts on this line. Null when there is none.</summary>
    public static string? DeclaredOn(string line, string fileName)
    {
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (FilesWithoutCode.Contains(extension))
        {
            return null;
        }
        string[] allWords = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] words = [.. allWords.SkipWhile(IsModifier)];
        if (words.Length < 2)
        {
            return null;
        }
        string rest = string.Join(' ', words[1..]);

        if (DeclaringWords.Contains(words[0]))
        {
            return FirstName(WithoutReceiver(rest));
        }
        if (VariableWords.Contains(words[0]))
        {
            // Such as: const loadTasks = async () => {
            bool holdsFunction = rest.Contains("=>") || rest.Contains("= function") || rest.Contains("= async function");
            return holdsFunction ? FirstName(rest) : null;
        }
        if (LanguagesWithBareFunctions.Contains(extension))
        {
            return NameOfBareFunction(string.Join(' ', words), hasModifier: words.Length < allWords.Length);
        }
        return null;
    }

    /// <summary>The function or type that this line belongs to. Null when the lines don't show it.</summary>
    public static string? Around(int lineIndex, List<string> lines, string fileName)
    {
        if (DeclaredOn(lines[lineIndex], fileName) is { } ownName)
        {
            return ownName;
        }
        // What a line belongs to starts above it, and further to the left.
        int indentation = Indentation.Leading(lines[lineIndex]).Length;
        for (int i = lineIndex - 1; i >= 0; i--)
        {
            int lineIndentation = Indentation.Leading(lines[i]).Length;
            bool isEmpty = lineIndentation == lines[i].Length;
            if (isEmpty || lineIndentation >= indentation)
            {
                continue;
            }
            if (DeclaredOn(lines[i], fileName) is { } name)
            {
                return name;
            }
            indentation = lineIndentation;
        }
        return null;
    }

    private static bool IsModifier(string word)
    {
        return Modifiers.Contains(word)
            || word.StartsWith('@')
            || word.StartsWith("pub(", StringComparison.Ordinal);
    }

    /// <summary>Go puts the type of a method first: "(c *Client) Track(id string)" becomes "Track(id string)".</summary>
    private static string WithoutReceiver(string text)
    {
        int end = text.IndexOf(')');
        return text.StartsWith('(') && end > 0 ? text[(end + 1)..].Trim() : text;
    }

    private static string? FirstName(string text)
    {
        string name = string.Concat(text.TakeWhile(IsPartOfName));
        return name.Length == 0 ? null : name;
    }

    private static bool IsPartOfName(char character)
    {
        return char.IsLetterOrDigit(character) || character == '_' || character == '$';
    }

    /// <summary>
    /// Such as "render(items) {" or "void Save(string path) {".
    /// C# has the "{" on the next line. A word such as "public" then shows that this is not a call.
    /// </summary>
    private static string? NameOfBareFunction(string line, bool hasModifier)
    {
        int bracket = line.IndexOf('(');
        bool startsFunction = line.EndsWith('{') || (hasModifier && line.EndsWith(')'));
        if (!startsFunction || bracket < 0)
        {
            return null;
        }
        // A call that gets a function, such as "test('x', () => {", still has an open bracket at the end.
        int openCount = line.Count(character => character == '(');
        int closeCount = line.Count(character => character == ')');
        string textBefore = line[..bracket];
        bool hasOnlyNames = textBefore.All(character => IsPartOfName(character) || " <>[]*&?,".Contains(character));
        string[] words = textBefore.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (openCount != closeCount || !hasOnlyNames || words.Length == 0 || words.Any(ControlWords.Contains))
        {
            return null;
        }
        return words[^1].All(IsPartOfName) ? words[^1] : null;
    }
}

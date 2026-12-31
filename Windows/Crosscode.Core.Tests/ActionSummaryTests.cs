using Xunit;

namespace Crosscode.Core.Tests;

public sealed class EditSummaryTests
{
    private const string Load = "function loadTasks() {\n  const read = () => 1\n}\n";
    private const string Save = "async function saveTasks() {\n}\n";
    private const string Nested = "function loadTasks() {\n  if (ready) {\n    const limit = 20\n  }\n}\n";
    private const string NestedAfter = "function loadTasks() {\n  if (ready) {\n    const limit = 50\n  }\n}\n";

    [Theory]
    // Functions that come and go.
    [InlineData("start()\n", Load + "start()\n", "Added loadTasks to main.js")]
    [InlineData("start()\n", Load + Save + "start()\n", "Added loadTasks and saveTasks to main.js")]
    [InlineData(Load + "start()\n", "start()\n", "Removed loadTasks from main.js")]
    [InlineData(Load, Save, "Replaced loadTasks with saveTasks in main.js")]
    // Single lines.
    [InlineData(Nested, NestedAfter, "Changed loadTasks in main.js: const limit = 50")]
    [InlineData("const limit = 20", "const limit = 50", "Changed main.js: const limit = 50")]
    [InlineData("a()\n", "import b\na()\n", "Added to main.js: import b")]
    [InlineData("log(x)\r\na()\r\n", "a()\r\n", "Removed from main.js: log(x)")]
    [InlineData("log(x)", "", "Removed from main.js: log(x)")]
    // Lines that only moved.
    [InlineData("save()\nclose()", "if (isOpen) {\n  save()\n  close()\n}", "Added to main.js: if (isOpen) {")]
    [InlineData("a()\nb()", "  a()\n\n  b()", "Changed the spacing in main.js")]
    [InlineData("a()\nb()", "b()\na()", "Moved lines in main.js")]
    // Whole files.
    [InlineData("", "a\nb\n", "Wrote main.js, 2 lines")]
    [InlineData("", "a", "Wrote main.js, 1 line")]
    [InlineData("a", "a", "Edited main.js")]
    public void SaysWhatAnEditDid(string oldText, string newText, string expected)
    {
        Assert.Equal(expected, EditSummary.Describe("main.js", oldText, newText));
    }

    [Fact]
    public void DoesNotShowSecrets()
    {
        Assert.Equal("Edited .env.local", EditSummary.Describe(".env.local", "KEY=1", "KEY=2"));
    }

    [Fact]
    public void DoesNotFindNamesInOrdinaryText()
    {
        Assert.Equal(
            "Added to README.md: type your name", EditSummary.Describe("README.md", "a", "a\ntype your name"));
    }

    [Theory]
    [InlineData("func (c *Client) Track(id string) error {", "client.go", "Track")]
    [InlineData("    public static async Task<int> LoadAsync(string path)", "a.cs", "LoadAsync")]
    [InlineData("    Save(path)", "a.cs", null)]
    [InlineData("    void Save(string path) {", "a.java", "Save")]
    [InlineData("export default class TaskList extends List {", "a.ts", "TaskList")]
    [InlineData("export const loadTasks = async () => {", "a.ts", "loadTasks")]
    [InlineData("const limit = 20", "a.ts", null)]
    [InlineData("  render(items) {", "a.js", "render")]
    [InlineData("  if (isReady) {", "a.js", null)]
    [InlineData("  } else if (isReady) {", "a.js", null)]
    [InlineData("test('loads', () => {", "a.js", null)]
    [InlineData("app.get(path) {", "a.js", null)]
    [InlineData("    @MainActor private func load<Item>(_ item: Item) {", "a.swift", "load")]
    [InlineData("VStack(spacing: 8) {", "a.swift", null)]
    [InlineData("def load_tasks(self):", "a.py", "load_tasks")]
    [InlineData("pub(crate) fn load() {", "a.rs", "load")]
    public void FindsNames(string line, string fileName, string? expected)
    {
        Assert.Equal(expected, CodeNames.DeclaredOn(line, fileName));
    }
}

public sealed class CommandSummaryTests
{
    [Theory]
    [InlineData("cat src/main.js", "Read main.js")]
    [InlineData("sed -n '1,200p' src/main.js", "Read main.js")]
    [InlineData("head -n 20 a.js b.js", "Read a.js and b.js")]
    [InlineData("Get-Content src\\main.js -TotalCount 20", "Read main.js")]
    [InlineData("rg -n -g '*.js' \"load|save\" src", "Searched for load|save")]
    [InlineData("ls -la", "Listed the files")]
    [InlineData("ls src", "Listed the files in src")]
    [InlineData("git status --short", "Checked which files have changes")]
    [InlineData("npm test -- tasks", "Ran the tests with npm test -- tasks")]
    [InlineData("npm run build", "Built the project with npm run build")]
    [InlineData("npm install left-pad", "Installed packages with npm install left-pad")]
    [InlineData("rm -rf build", "Deleted build")]
    [InlineData("mv a.js b.js", "Moved a.js to b.js")]
    [InlineData("cat <<EOF\nhello\nEOF", "Ran cat <<EOF hello EOF")]
    public void DescribesPlainCommands(string command, string expected)
    {
        Assert.Equal(expected, CommandSummary.Describe(command));
    }

    /// <summary>These do more than their first word says, or something else.</summary>
    [Theory]
    [InlineData("cat a.js && rm a.js")]
    [InlineData("cat a.js > b.js")]
    [InlineData("cat a.js | sh")]
    [InlineData("cat $(rm a.js)")]
    [InlineData("cat \"$(rm a.js)\"")]
    [InlineData("cat a.js; rm a.js")]
    [InlineData("sed -i s/a/b/ a.js")]
    [InlineData("sed -n -i 1p a.js")]
    [InlineData("rg -e load src")]
    [InlineData("rg --files")]
    [InlineData("cat 'a.js")]
    [InlineData("node main.js")]
    [InlineData("git push")]
    [InlineData("cat a\\ b.js")]
    public void ShowsOtherCommandsAsTheyAre(string command)
    {
        Assert.Equal($"Ran {command}", CommandSummary.Describe(command));
    }
}

import Testing
@testable import CrosscodeCore

@Suite struct EditSummaryTests {
    private func describe(_ oldText: String, _ newText: String, in fileName: String = "main.js") -> String {
        return EditSummary.describe(fileName: fileName, oldText: oldText, newText: newText)
    }

    @Test func namesFunctionsThatComeAndGo() {
        let load = "function loadTasks() {\n  const read = () => 1\n}\n"
        let save = "async function saveTasks() {\n}\n"
        #expect(describe("start()\n", load + "start()\n") == "Added loadTasks to main.js")
        #expect(describe("start()\n", load + save + "start()\n") == "Added loadTasks and saveTasks to main.js")
        #expect(describe(load + "start()\n", "start()\n") == "Removed loadTasks from main.js")
        #expect(describe(load, save) == "Replaced loadTasks with saveTasks in main.js")
    }

    @Test func saysWhereALineChanged() {
        let old = "function loadTasks() {\n  if (ready) {\n    const limit = 20\n  }\n}\n"
        let new = old.replacingOccurrences(of: "20", with: "50")
        #expect(describe(old, new) == "Changed loadTasks in main.js: const limit = 50")
        #expect(describe("const limit = 20", "const limit = 50") == "Changed main.js: const limit = 50")
        #expect(describe("a()\n", "import b\na()\n") == "Added to main.js: import b")
        #expect(describe("log(x)\na()\n", "a()\n") == "Removed from main.js: log(x)")
        #expect(describe("log(x)", "") == "Removed from main.js: log(x)")
    }

    @Test func leavesOutLinesThatOnlyMovedToTheRight() {
        #expect(describe("save()\nclose()", "if (isOpen) {\n  save()\n  close()\n}") == "Added to main.js: if (isOpen) {")
        #expect(describe("a()\nb()", "  a()\n\n  b()") == "Changed the spacing in main.js")
        #expect(describe("a()\nb()", "b()\na()") == "Moved lines in main.js")
    }

    @Test func countsTheLinesOfAWholeFile() {
        #expect(describe("", "a\nb\n") == "Wrote main.js, 2 lines")
        #expect(describe("", "a") == "Wrote main.js, 1 line")
        #expect(describe("a", "a") == "Edited main.js")
    }

    @Test func doesNotShowSecrets() {
        #expect(describe("KEY=1", "KEY=2", in: ".env.local") == "Edited .env.local")
    }

    @Test func doesNotFindNamesInOrdinaryText() {
        #expect(describe("a", "a\ntype your name", in: "README.md") == "Added to README.md: type your name")
    }

    @Test(arguments: [
        ("func (c *Client) Track(id string) error {", "client.go", "Track"),
        ("    public static async Task<int> LoadAsync(string path)", "a.cs", "LoadAsync"),
        ("    Save(path)", "a.cs", nil),
        ("    void Save(string path) {", "a.java", "Save"),
        ("export default class TaskList extends List {", "a.ts", "TaskList"),
        ("export const loadTasks = async () => {", "a.ts", "loadTasks"),
        ("const limit = 20", "a.ts", nil),
        ("  render(items) {", "a.js", "render"),
        ("  if (isReady) {", "a.js", nil),
        ("  } else if (isReady) {", "a.js", nil),
        ("test('loads', () => {", "a.js", nil),
        ("app.get(path) {", "a.js", nil),
        ("    @MainActor private func load<Item>(_ item: Item) {", "a.swift", "load"),
        ("VStack(spacing: 8) {", "a.swift", nil),
        ("def load_tasks(self):", "a.py", "load_tasks"),
        ("pub(crate) fn load() {", "a.rs", "load")
    ] as [(String, String, String?)])
    func findsNames(line: String, fileName: String, name: String?) {
        #expect(CodeNames.name(declaredOn: line, fileName: fileName) == name)
    }
}

@Suite struct CommandSummaryTests {
    @Test(arguments: [
        ("cat src/main.js", "Read main.js"),
        ("sed -n '1,200p' src/main.js", "Read main.js"),
        ("head -n 20 a.js b.js", "Read a.js and b.js"),
        ("rg -n -g '*.js' \"load|save\" src", "Searched for load|save"),
        ("ls -la", "Listed the files"),
        ("ls src", "Listed the files in src"),
        ("git status --short", "Checked which files have changes"),
        ("npm test -- tasks", "Ran the tests with npm test -- tasks"),
        ("npm run build", "Built the project with npm run build"),
        ("npm install left-pad", "Installed packages with npm install left-pad"),
        ("rm -rf build", "Deleted build"),
        ("mv a.js b.js", "Moved a.js to b.js")
    ])
    func describesPlainCommands(command: String, summary: String) {
        #expect(CommandSummary.describe(command) == summary)
    }

    /// These do more than their first word says, or something else.
    @Test(arguments: [
        "cat a.js && rm a.js", "cat a.js > b.js", "cat a.js | sh", "cat $(rm a.js)", "cat \"$(rm a.js)\"",
        "cat a.js; rm a.js", "sed -i s/a/b/ a.js", "sed -n -i 1p a.js", "rg -e load src", "rg --files",
        "cat 'a.js", "node main.js", "git push", "cat a\\ b.js"
    ])
    func showsOtherCommandsAsTheyAre(command: String) {
        #expect(CommandSummary.describe(command) == "Ran \(command)")
    }

    @Test func fitsOnOneLine() {
        #expect(CommandSummary.describe("cat <<EOF\nhello\nEOF") == "Ran cat <<EOF hello EOF")
    }
}

using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public class LanguageServerAnswerTests
{
    private const string FirstCharacter =
        """{"start":{"line":0,"character":0},"end":{"line":0,"character":1}}""";

    [Fact]
    public void PutsMessagesTogether()
    {
        byte[] bytes = [.. MessageSplitter.Pack("{\"a\":\"\u00FC\"}"), .. MessageSplitter.Pack("{}")];
        var splitter = new MessageSplitter();
        List<string> messages = [];
        // One byte at a time is the hardest case.
        foreach (byte value in bytes)
        {
            messages.AddRange(splitter.Add([value]));
        }
        Assert.Equal(["{\"a\":\"\u00FC\"}", "{}"], messages);
        Assert.Equal(2, new MessageSplitter().Add(bytes).Count);
        // The length counts bytes, and the letter has two of them.
        Assert.StartsWith("Content-Length: 10\r\n\r\n{", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void ReadsCompletions()
    {
        JsonNode? json = JsonNode.Parse("""
            {"isIncomplete":true,"items":[
              {"label":"readAll","sortText":"2","detail":"func()"},
              {"label":" Print","sortText":"1","filterText":"Print","textEdit":{"range":
                {"start":{"line":1,"character":2},"end":{"line":1,"character":4}},"newText":"Print()"}},
              {"label":"loop","sortText":"3","insertTextFormat":2,"insertText":"for ${1:x} in"}
            ]}
            """);
        ValueList<Completion> completions = Completion.ReadList(json);
        Assert.Equal(["Print", "readAll", "loop"], completions.Select(completion => completion.Label));
        Assert.Equal(["Print()", "readAll", "loop"], completions.Select(completion => completion.NewText));
        Assert.Equal(new TextPosition(1, 4), completions[0].Range?.End);
        Assert.Equal("readAll", Assert.Single(Completion.Matching("rdall", completions)).Label);
        Assert.Equal(3, Completion.Matching("", completions).Count);
        Assert.Empty(Completion.Matching("x", completions));
        Assert.Empty(Completion.ReadList(null));
    }

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("""{"kind":"markdown","value":"**a**"}""", "**a**")]
    [InlineData("""[{"language":"go","value":"x"},"","y"]""", "```go\nx\n```\n\ny")]
    [InlineData("null", "")]
    public void ReadsExplanations(string json, string text)
    {
        Assert.Equal(text, HoverText.Read(JsonNode.Parse(json)));
    }

    [Fact]
    public void ReadsOtherAnswers()
    {
        JsonNode? place = JsonNode.Parse($$"""[{"uri":"file:///a%20b/c.go","range":{{FirstCharacter}}}]""");
        Assert.Equal("/a b/c.go", CodeLocation.FirstIn(place)?.File);
        JsonNode? otherForm = JsonNode.Parse(
            $$"""{"targetUri":"file:///c%3A/work/c.go","targetSelectionRange":{{FirstCharacter}}}""");
        Assert.Equal(@"C:\work\c.go", CodeLocation.FirstIn(otherForm)?.File);
        Assert.Null(CodeLocation.FirstIn(null));

        var hint = (JsonObject)JsonNode.Parse($$"""{"range":{{FirstCharacter}},"message":"m","severity":4}""")!;
        Assert.Null(CodeProblem.Read(hint));
        hint["severity"] = 2;
        Assert.Equal(CodeProblemSeverity.Warning, CodeProblem.Read(hint)?.Severity);
    }

    [Theory]
    [InlineData(@"C:\work\a b.go", "file:///C:/work/a%20b.go")]
    [InlineData(@"c:\work\50%#1.go", "file:///C:/work/50%25%231.go")]
    [InlineData(@"\\server\work\a.go", "file://server/work/a.go")]
    [InlineData("/work/a b/c.go", "file:///work/a%20b/c.go")]
    public void WritesAddressesOfFiles(string path, string address)
    {
        Assert.Equal(address, LanguageServer.AddressOfPath(path));
    }

    [Theory]
    [InlineData("file:///C:/work/a%20b.go", @"C:\work\a b.go")]
    [InlineData("file:///c%3A/work/a%20b.go", @"C:\work\a b.go")]
    [InlineData("file:///c:/work/%C3%BC.go", "C:\\work\\\u00FC.go")]
    [InlineData("file://localhost/C:/work/a.go", @"C:\work\a.go")]
    [InlineData("file://server/work/a.go", @"\\server\work\a.go")]
    [InlineData("file:///work/a%23b.go", "/work/a#b.go")]
    [InlineData("untitled:Untitled-1", null)]
    [InlineData("https://example.com/a.go", null)]
    public void ReadsAddressesOfFiles(string address, string? path)
    {
        Assert.Equal(path, LanguageServer.PathOfAddress(address));
    }

    [Fact]
    public void FindsTheServerAndItsFolder()
    {
        Assert.Equal(
            "typescriptreact", LanguageServerKind.FindForPath("src/App.TSX")?.LanguageIdForPath("App.tsx"));
        Assert.Null(LanguageServerKind.FindForPath("notes.txt"));

        using var folder = new TestFolder();
        string core = Path.Combine(folder.Path, "core");
        Directory.CreateDirectory(Path.Combine(core, "src"));
        File.WriteAllText(Path.Combine(core, "Cargo.toml"), "");
        LanguageServerKind rust = LanguageServerKind.FindForPath("a.rs")!;
        Assert.Equal(core, rust.RootFolderForPath("core/src/a.rs", folder.Path));
        Assert.Equal(folder.Path, rust.RootFolderForPath("a.rs", folder.Path));
    }
}

/// <summary>None of these run a real install command.</summary>
public class LanguageServerInstallTests
{
    /// <summary>On Windows, a .cmd file is a program that a test can write.</summary>
    private static string MakeProgram(TestFolder folder, string name, string windowsScript, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            string commandFile = Path.Combine(folder.Path, name + ".cmd");
            File.WriteAllText(commandFile, $"@echo off\r\n{windowsScript}\r\n");
            return commandFile;
        }
        string file = Path.Combine(folder.Path, name);
        File.WriteAllText(file, $"#!/bin/sh\n{script}\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    /// <summary>
    /// Rust puts a copy of rustup named "rust-analyzer" on the computer, even when the server itself is missing.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SeesThroughTheRustStandIn(int exitCode)
    {
        using var folder = new TestFolder();
        string rustup = MakeProgram(
            folder, "rustup",
            $"if \"%~1 %~2\"==\"which rust-analyzer\" exit /b {exitCode}\r\nexit /b 9",
            $"[ \"$1 $2\" = 'which rust-analyzer' ] && exit {exitCode}; exit 9");
        string standIn = Path.Combine(folder.Path, "rust-analyzer" + Path.GetExtension(rustup));
        File.Copy(rustup, standIn);
        Assert.Equal(exitCode == 0, await LanguageServerKind.IsReallyInstalled(standIn, folder.Path));
        // Another program in the same folder is not a stand-in.
        string other = MakeProgram(folder, "gopls", "exit /b 1", "exit 1");
        Assert.True(await LanguageServerKind.IsReallyInstalled(other, folder.Path));
    }

    [Fact]
    public async Task ListsOnlyInstalledServers()
    {
        // Every computer has this program, so it takes the place of a server that is installed.
        string program = OperatingSystem.IsWindows() ? "cmd" : "sh";
        LanguageServerKind installed = LanguageServerKind.FindForPath("a.go")! with
        {
            Commands = [
                new LanguageServerKindCommand("crosscode-missing-server"), new LanguageServerKindCommand(program)
            ]
        };
        LanguageServerKind missing = LanguageServerKind.FindForPath("a.py")! with
        {
            Commands = [new LanguageServerKindCommand("crosscode-missing-server")]
        };

        ValueList<InstalledLanguageServer> servers = await LanguageServerKind.FindInstalled([missing, installed]);
        string path = ToolFinder.Shared.PathOf(program)!;
        Assert.Equal<ValueList<InstalledLanguageServer>>([new InstalledLanguageServer(program, "Go", path)], servers);
    }

    [Theory]
    [InlineData("a.ts")]
    [InlineData("a.py")]
    [InlineData("a.go")]
    public void KeepsServersAwayFromOtherPrograms(string language)
    {
        string command = LanguageServerKind.FindForPath(language)!.Installation.Command;
        Assert.Contains("'" + LanguageServerKind.OwnFolder.Replace("'", "''"), command);
    }

    /// <summary>Nobody could answer a question of winget. Accepting an agreement is up to the user.</summary>
    [Fact]
    public void WingetNeitherAsksNorAccepts()
    {
        foreach (LanguageServerKind kind in LanguageServerKind.All)
        {
            LanguageServerKindInstallation installation = kind.Installation;
            bool usesWinget = installation.Command.StartsWith("winget ", StringComparison.Ordinal);
            Assert.Equal(usesWinget, installation.NeededProgram.Program == "winget");
            Assert.Equal(usesWinget, installation.Command.Contains("--disable-interactivity"));
            Assert.DoesNotContain("--accept", installation.Command);
        }
    }

    /// <summary>The settings of a project must not change what gets downloaded.</summary>
    [Fact]
    public void OnlyRustInstallsInsideTheProject()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (LanguageServerKind kind in LanguageServerKind.All)
        {
            string folder = InstallRecipe.OfficialFor(kind, rootFolder: "/project").Folder;
            Assert.Equal(kind.LanguageName == "Rust" ? "/project" : home, folder);
        }
    }
}

/// <summary>Talks to real servers. Each test only runs when its server is on this computer.</summary>
public class RealLanguageServerTests
{
    public static bool HasGopls => ToolFinder.Shared.PathOf("gopls") is not null;

    [Fact(Skip = "gopls is not on this computer.", SkipUnless = nameof(HasGopls))]
    public async Task HelpsWithGo()
    {
        const string code =
            "package main\n\nfunc greet() string { return \"hi\" }\n\nfunc main() {\n\tprintln(greet())\n}\n";
        using var folder = new TestFolder();
        // gopls answers with the real path, and the folder for temporary files can be a link.
        string project = Path.Combine(PathTools.ResolveLinks(folder.Path), "a b");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "go.mod"), "module example.com/test\n\ngo 1.21\n");
        string path = Path.Combine(project, "main.go");
        File.WriteAllText(path, code);

        LanguageServerKind kind = LanguageServerKind.FindForPath(path)!;
        var server = new LanguageServer(kind, kind.Commands[0], ToolFinder.Shared.PathOf("gopls")!, project);
        try
        {
            ValueList<CodeProblem> problems = [];
            server.OnProblems = (problemPath, newProblems) =>
            {
                if (string.Equals(problemPath, path, PathTools.Comparison))
                {
                    Volatile.Write(ref problems, newProblems);
                }
            };
            await server.WaitUntilReady();
            server.Open(path, code);

            var callOfGreet = new TextPosition(5, 11);
            Assert.Contains("func greet() string", await server.Hover(path, callOfGreet));
            CodeLocation? definition = await server.Definition(path, callOfGreet);
            Assert.Equal(path, definition?.File, ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal(2, definition?.Range.Start.Line);

            // An edit that is not saved. It has a mistake, and asks for a name from a package that is not imported yet.
            string edited = code.Replace("\tprintln(greet())", "\tgreet(1)\n\tstrings.ToUpp");
            server.Change(path, edited);
            ValueList<Completion> completions = await server.Completions(path, new TextPosition(6, 14), typed: "p");
            Completion toUpper = completions.First(completion => completion.Label == "ToUpper");
            ValueList<TextEdit> otherEdits = await server.OtherEditsFor(toUpper);
            Assert.Contains(otherEdits, edit => edit.NewText.Contains("\"strings\""));

            const int maxChecks = 100;
            for (int i = 0; i < maxChecks && !HasMistake(Volatile.Read(ref problems)); i++)
            {
                await Task.Delay(100);
            }
            Assert.True(HasMistake(Volatile.Read(ref problems)));
        }
        finally
        {
            server.Stop();
        }
        await Assert.ThrowsAsync<CrosscodeError>(() => server.Hover(path, new TextPosition(0, 0)));
    }

    private static bool HasMistake(ValueList<CodeProblem> problems)
    {
        return problems.Any(problem => problem.LineNumber == 6 && problem.Severity == CodeProblemSeverity.Error);
    }

    private static LanguageServer MakeServer(string windowsScript, string script)
    {
        LanguageServerKind kind = LanguageServerKind.FindForPath("a.go")!;
        CommandRequest request = OperatingSystem.IsWindows()
            ? new CommandRequest(CommandShell.WindowsShell, ["/d", "/c", windowsScript], Path.GetTempPath())
            : new CommandRequest("/bin/sh", ["-c", script], Path.GetTempPath());
        var command = new LanguageServerKindCommand("server") { Arguments = request.Arguments.ToValueList() };
        return new LanguageServer(kind, command, request.Program, request.Folder);
    }

    [Theory]
    [InlineData("(echo not installed)1>&2& exit 1", "echo 'not installed' >&2; exit 1")]
    // The messages end before the error arrives. A script on Windows can't close its own output.
    [InlineData("(echo not installed)1>&2& exit 1 ", "exec 1>&-; sleep 0.2; echo 'not installed' >&2; exit 1")]
    // Another program keeps the error output open after the server has stopped.
    [InlineData(
        "(start /b ping -n 20 127.0.0.1 >nul)& (echo not installed)1>&2& exit 1",
        "sleep 20 >/dev/null & echo 'not installed' >&2; exit 1")]
    public async Task TellsWhyAServerStopped(string windowsScript, string script)
    {
        LanguageServer server = MakeServer(windowsScript, script);
        var stopped = new TaskCompletionSource<string>();
        server.OnStop = stopped.SetResult;
        var error = await Assert.ThrowsAsync<CrosscodeError>(() => server.WaitUntilReady());
        Assert.Equal("server stopped: not installed", error.Message);
        Assert.Equal(error.Message, await stopped.Task);
    }

    [Fact]
    public async Task StopsWaitingWhenAsked()
    {
        // This server never answers.
        LanguageServer server = MakeServer("ping -n 20 127.0.0.1 >nul", "sleep 20");
        bool didReportStop = false;
        server.OnStop = _ => didReportStop = true;
        using var cancelling = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.WaitUntilReady(cancelling.Token));

        server.Stop();
        await Assert.ThrowsAsync<CrosscodeError>(() => server.WaitUntilReady());
        // The user stopped it, so that is nothing to report.
        Assert.False(didReportStop);
    }
}

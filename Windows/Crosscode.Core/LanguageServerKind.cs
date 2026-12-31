using System.Security.Cryptography;

namespace Crosscode.Core;

/// <summary>One way to start a language server.</summary>
public sealed record LanguageServerKindCommand(string Program)
{
    public ValueList<string> Arguments { get; init; } = [];
}

/// <summary>How to get a language server. The command is for PowerShell.</summary>
public sealed record LanguageServerKindInstallation(
    string Command, Uri InstructionsPage, LanguageServerKindNeededProgram NeededProgram)
{
    /// <summary>
    /// A Rust project can ask for its own version of Rust, and the server has to be added to that
    /// version. Other commands stay out of the project, because npm would follow the settings it
    /// finds there, and those can make it download from somewhere else.
    /// </summary>
    public bool RunsInProject { get; init; }
}

/// <summary>A program that has to be on this computer before the install command can work.</summary>
public sealed record LanguageServerKindNeededProgram(string Program, string Name, Uri Page)
{
    public bool IsMissing => ToolFinder.Shared.PathOf(Program) is null;
}

/// <summary>
/// A program that understands one or more programming languages. It finds mistakes,
/// suggests names and knows where things are defined. Editors talk to all of them in
/// the same way, called the Language Server Protocol.
/// </summary>
public sealed record LanguageServerKind
{
    public required string LanguageName { get; init; }
    /// <summary>The first one that is on this computer gets used.</summary>
    public required ValueList<LanguageServerKindCommand> Commands { get; init; }
    /// <summary>The endings of file names, each with the name that the protocol uses for the language.</summary>
    public required ValueMap<string, string> LanguageIds { get; init; }
    /// <summary>
    /// The server starts in the closest folder with one of these files.
    /// When empty, it starts in the project folder and finds its way from there.
    /// </summary>
    public ValueList<string> RootFiles { get; init; } = [];
    public required LanguageServerKindInstallation Installation { get; init; }

    // MARK: The known servers

    /// <summary>
    /// Servers that Crosscode installs go here. The user can have other versions of the same
    /// programs, such as TypeScript, and those must stay the way they are.
    /// </summary>
    internal static readonly string OwnFolder = Path.Combine(Storage.Standard().Folder, "language-servers");
    /// <summary>Programs that were made with Go.</summary>
    private static readonly string OwnProgramFolder = Path.Combine(OwnFolder, "bin");
    /// <summary>npm puts the programs of its packages here.</summary>
    private static readonly string OwnNodeProgramFolder = Path.Combine(OwnFolder, "node_modules", ".bin");

    /// <summary>
    /// Everything after the name of the package. Nobody could answer a question of winget here. It does not
    /// accept agreements either, because that is up to the user. Winget then stops and says what is missing.
    /// </summary>
    private const string WingetOptions = "--exact --source winget --disable-interactivity";

    /// <summary>Installs programs. It is a part of Windows, but some computers do not have it.</summary>
    private static readonly LanguageServerKindNeededProgram Winget = new(
        "winget", "App Installer", new Uri("https://learn.microsoft.com/windows/package-manager/winget/"));

    private static readonly LanguageServerKindNeededProgram Node = new("npm", "Node.js", new Uri("https://nodejs.org"));

    // In PowerShell, "npm" is a script that older versions of Windows refuse to run. "npm.cmd" always works.
    private static readonly string NpmInstall = $"npm.cmd install --engine-strict --prefix {Quoted(OwnFolder)}";

    public static readonly ValueList<LanguageServerKind> All = [
        new LanguageServerKind
        {
            LanguageName = "Go",
            Commands = [new LanguageServerKindCommand("gopls")],
            LanguageIds = SameId("go", ["go"]),
            Installation = new LanguageServerKindInstallation(
                $"$env:GOBIN = {Quoted(OwnProgramFolder)}; go install golang.org/x/tools/gopls@latest",
                new Uri("https://go.dev/gopls/"),
                new LanguageServerKindNeededProgram("go", "Go", new Uri("https://go.dev/dl/")))
        },
        new LanguageServerKind
        {
            LanguageName = "Rust",
            Commands = [new LanguageServerKindCommand("rust-analyzer")],
            LanguageIds = SameId("rust", ["rs"]),
            RootFiles = ["Cargo.toml"],
            Installation = new LanguageServerKindInstallation(
                "rustup component add rust-analyzer",
                new Uri("https://rust-analyzer.github.io"),
                new LanguageServerKindNeededProgram("rustup", "rustup", new Uri("https://rustup.rs")))
            {
                RunsInProject = true
            }
        },
        new LanguageServerKind
        {
            LanguageName = "Swift",
            Commands = [new LanguageServerKindCommand("sourcekit-lsp")],
            LanguageIds = SameId("swift", ["swift"]),
            RootFiles = ["Package.swift"],
            Installation = new LanguageServerKindInstallation(
                $"winget install --id Swift.Toolchain {WingetOptions}",
                new Uri("https://www.swift.org/install/windows/"), Winget)
        },
        new LanguageServerKind
        {
            LanguageName = "C",
            Commands = [new LanguageServerKindCommand("clangd")],
            LanguageIds = SameId("cpp", ["h", "cc", "cpp", "cxx", "hpp"])
                .Setting("c", "c").Setting("m", "objective-c").Setting("mm", "objective-cpp"),
            Installation = new LanguageServerKindInstallation(
                $"winget install --id LLVM.LLVM {WingetOptions}",
                new Uri("https://clangd.llvm.org/installation"), Winget)
        },
        new LanguageServerKind
        {
            LanguageName = "TypeScript",
            Commands = [new LanguageServerKindCommand("typescript-language-server") { Arguments = ["--stdio"] }],
            LanguageIds = SameId("typescript", ["ts", "mts", "cts"]).Setting("tsx", "typescriptreact")
                .Setting("js", "javascript").Setting("mjs", "javascript").Setting("cjs", "javascript")
                .Setting("jsx", "javascriptreact"),
            // TypeScript 7 no longer has the part that this server needs.
            Installation = new LanguageServerKindInstallation(
                $"{NpmInstall} typescript-language-server typescript@6",
                new Uri("https://github.com/typescript-language-server/typescript-language-server"), Node)
        },
        new LanguageServerKind
        {
            LanguageName = "Python",
            Commands = [
                new LanguageServerKindCommand("pyright-langserver") { Arguments = ["--stdio"] },
                new LanguageServerKindCommand("basedpyright-langserver") { Arguments = ["--stdio"] },
                new LanguageServerKindCommand("pylsp")
            ],
            LanguageIds = SameId("python", ["py", "pyi"]),
            Installation = new LanguageServerKindInstallation(
                $"{NpmInstall} pyright", new Uri("https://microsoft.github.io/pyright/"), Node)
        },
        new LanguageServerKind
        {
            LanguageName = "Ruby",
            Commands = [new LanguageServerKindCommand("ruby-lsp")],
            LanguageIds = SameId("ruby", ["rb"]),
            Installation = new LanguageServerKindInstallation(
                "gem install ruby-lsp",
                new Uri("https://shopify.github.io/ruby-lsp/"),
                new LanguageServerKindNeededProgram("gem", "Ruby", new Uri("https://rubyinstaller.org")))
        }
    ];

    /// <summary>For endings that all belong to the same language.</summary>
    private static ValueMap<string, string> SameId(string languageId, string[] endings)
    {
        ValueMap<string, string> languageIds = ValueMap<string, string>.Empty;
        foreach (string ending in endings)
        {
            languageIds = languageIds.Setting(ending, languageId);
        }
        return languageIds;
    }

    /// <summary>PowerShell reads everything between these quotes as plain text. Two quotes mean a real one.</summary>
    private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

    // MARK: Files

    /// <summary>Null when Crosscode knows no server for this kind of file.</summary>
    public static LanguageServerKind? FindForPath(string path)
    {
        string ending = FileEndingOf(path);
        return All.FirstOrDefault(kind => kind.LanguageIds.ContainsKey(ending));
    }

    public string LanguageIdForPath(string path)
    {
        return LanguageIds.TryGetValue(FileEndingOf(path), out string? languageId) ? languageId : "";
    }

    private static string FileEndingOf(string path)
    {
        return Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
    }

    /// <summary>The folder to start the server in, for a file at this path inside the project.</summary>
    public string RootFolderForPath(string path, string projectFolder)
    {
        foreach (string folder in FileTree.FoldersAbove(path))
        {
            string fullFolder = FilePaths.InFolder(projectFolder, folder);
            if (RootFiles.Any(rootFile => File.Exists(Path.Combine(fullFolder, rootFile))))
            {
                return fullFolder;
            }
        }
        return projectFolder;
    }

    // MARK: Finding the program

    /// <summary>
    /// The first of the commands that works on this computer, with the full path of its program.
    /// Null when there is none. This can take a moment, because it may have to ask other programs.
    /// </summary>
    public async Task<FoundLanguageServer?> FindOnThisComputer(
        string rootFolder, CancellationToken cancellationToken = default)
    {
        foreach (LanguageServerKindCommand command in Commands)
        {
            // A server that the user chose and installed comes before the one from Crosscode.
            string?[] programs = [
                ToolFinder.Shared.PathOf(command.Program),
                ToolFinder.FindProgram(OwnProgramFolder, command.Program),
                ToolFinder.FindProgram(OwnNodeProgramFolder, command.Program)
            ];
            foreach (string? program in programs)
            {
                if (program is not null && await IsReallyInstalled(program, rootFolder, cancellationToken))
                {
                    return new FoundLanguageServer(command, program);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The servers that are on this computer, in the same order as `kinds`. Without kinds, it looks for all of them.
    /// Outside a project, the home folder decides which version of Rust counts.
    /// </summary>
    public static async Task<ValueList<InstalledLanguageServer>> FindInstalled(
        ValueList<LanguageServerKind>? kinds = null, CancellationToken cancellationToken = default)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<InstalledLanguageServer> installedServers = [];
        foreach (LanguageServerKind kind in kinds ?? All)
        {
            if (await kind.FindOnThisComputer(home, cancellationToken) is { } found)
            {
                installedServers.Add(new InstalledLanguageServer(found.Command.Program, kind.LanguageName, found.Program));
            }
        }
        return installedServers.ToValueList();
    }

    /// <summary>
    /// Rust puts small stand-ins on the computer for programs that may not be there yet.
    /// A stand-in looks like the real program, but only shows an error when it runs.
    /// </summary>
    internal static async Task<bool> IsReallyInstalled(
        string program, string rootFolder, CancellationToken cancellationToken = default)
    {
        string? rustup = ToolFinder.FindProgram(Path.GetDirectoryName(program)!, "rustup");
        // Every stand-in is the same file as rustup itself, under another name.
        if (rustup is null || !await HaveSameContent(program, rustup, cancellationToken))
        {
            return true;
        }
        string name = Path.GetFileNameWithoutExtension(program);
        var request = new CommandRequest(rustup, ["which", name], rootFolder);
        try
        {
            CommandResult result = await CommandRunner.Run(request, cancellationToken: cancellationToken);
            return result.ExitCode == 0;
        }
        catch (CrosscodeError)
        {
            // When rustup can't even start, its stand-ins don't work either.
            return false;
        }
    }

    private static async Task<bool> HaveSameContent(string firstFile, string secondFile, CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream first = File.OpenRead(firstFile);
            await using FileStream second = File.OpenRead(secondFile);
            // Most programs have another size, which saves reading them.
            if (first.Length != second.Length)
            {
                return false;
            }
            byte[] firstHash = await SHA256.HashDataAsync(first, cancellationToken);
            byte[] secondHash = await SHA256.HashDataAsync(second, cancellationToken);
            return firstHash.AsSpan().SequenceEqual(secondHash);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A file that can't be read is not known to be a stand-in.
            return false;
        }
    }
}

/// <summary>A way to start a language server that works on this computer. The program is a full path.</summary>
public sealed record FoundLanguageServer(LanguageServerKindCommand Command, string Program);

/// <summary>A language server that was found on this computer. Example of a name: "gopls". The path is a full one.</summary>
public sealed record InstalledLanguageServer(string Name, string LanguageName, string Path)
{
    public string Id => LanguageName;
}

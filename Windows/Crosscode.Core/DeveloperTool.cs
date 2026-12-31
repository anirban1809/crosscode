using System.Text.RegularExpressions;

namespace Crosscode.Core;

/// <summary>A program that has to be on this computer before an install command can work.</summary>
public sealed record NeededProgram(string Program, string Name, Uri Page)
{
    public bool IsMissing => Program == VisualCpp.Compiler
        ? VisualCpp.Find() is null
        : ToolFinder.Shared.PathOf(Program) is null;

    /// <summary>What Crosscode can install to get the program. Null when the user has to do that.</summary>
    public DeveloperTool? Tool => DeveloperTool.All.FirstOrDefault(tool => tool.Programs.Contains(Program));
}

/// <summary>A tool that was found on this computer. The path is the full one of its program.</summary>
public sealed record InstalledTool(string Version, string Path);

/// <summary>
/// Git, or everything that is needed to use one programming language.
/// Crosscode can find it and install it. The installers add it to the search path by themselves.
/// </summary>
/// <param name="Name">Example: "Node.js"</param>
/// <param name="Command">How to install it, for PowerShell.</param>
public sealed partial record DeveloperTool(string Name, string Command, Uri InstructionsPage)
{
    /// <summary>What it is for, when the name does not say that. Example: "For JavaScript and TypeScript"</summary>
    public string Purpose { get; init; } = "";
    /// <summary>The programs that it brings. The first one tells its version.</summary>
    public required ValueList<string> Programs { get; init; }
    public ValueList<string> VersionArguments { get; init; } = ["--version"];
    /// <summary>A project with one of these files uses the tool. "*.sln" means every file with that ending.</summary>
    public ValueList<string> ProjectFiles { get; init; } = [];
    /// <summary>The language server for it, by the name of its language. Null when Crosscode knows none.</summary>
    public string? ServerLanguage { get; init; }
    /// <summary>What the command needs. The first one that is missing has to be installed first.</summary>
    public ValueList<NeededProgram> NeededPrograms { get; init; } = [];

    public LanguageServerKind? LanguageServer =>
        LanguageServerKind.All.FirstOrDefault(kind => kind.LanguageName == ServerLanguage);

    // MARK: The known tools

    /// <summary>
    /// Everything after the name of the package. Nobody could answer a question of winget here. It does not
    /// accept agreements either, because that is up to the user. Winget then stops and says what is missing.
    /// </summary>
    internal const string WingetOptions = "--exact --source winget --disable-interactivity";

    /// <summary>Installs programs. It is a part of Windows, but some computers do not have it.</summary>
    internal static readonly NeededProgram Winget = new(
        "winget", "App Installer", new Uri("https://learn.microsoft.com/windows/package-manager/winget/"));

    /// <summary>Rust and Swift use the linker and the Windows libraries that come with it.</summary>
    private static readonly NeededProgram CppTools = new(
        VisualCpp.Compiler, "C and C++", new Uri("https://visualstudio.microsoft.com/visual-cpp-build-tools/"));

    private const string CppParts =
        "--custom '--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended'";

    private static string WingetCommand(string package) => $"winget install --id {package} {WingetOptions}";

    public static readonly DeveloperTool Git = new(
        "Git", WingetCommand("Git.Git"), new Uri("https://git-scm.com/install/windows"))
    {
        Purpose = "Keeps track of every change",
        Programs = ["git"],
        NeededPrograms = [Winget]
    };

    // The names of some packages have a version in them. Those are the newest ones with long-term support.
    public static readonly ValueList<DeveloperTool> All = [
        Git,
        new DeveloperTool(
            "C and C++", $"{WingetCommand("Microsoft.VisualStudio.BuildTools")} {CppParts}",
            new Uri("https://visualstudio.microsoft.com/visual-cpp-build-tools/"))
        {
            Purpose = "Microsoft's build tools, which Rust and Swift also need",
            Programs = [VisualCpp.Compiler],
            ProjectFiles = ["CMakeLists.txt", "*.vcxproj"],
            ServerLanguage = "C",
            NeededPrograms = [Winget]
        },
        new DeveloperTool("Go", WingetCommand("GoLang.Go"), new Uri("https://go.dev/doc/install"))
        {
            Programs = ["go", "gofmt"],
            VersionArguments = ["version"],
            ProjectFiles = ["go.mod", "go.work"],
            ServerLanguage = "Go",
            NeededPrograms = [Winget]
        },
        new DeveloperTool(
            "Java", WingetCommand("EclipseAdoptium.Temurin.25.JDK"),
            new Uri("https://adoptium.net/installation/windows"))
        {
            Programs = ["java", "javac"],
            VersionArguments = ["-version"],
            ProjectFiles = ["pom.xml", "build.gradle", "build.gradle.kts"],
            NeededPrograms = [Winget]
        },
        new DeveloperTool(
            ".NET", WingetCommand("Microsoft.DotNet.SDK.10"),
            new Uri("https://learn.microsoft.com/dotnet/core/install/windows"))
        {
            Purpose = "For C#",
            Programs = ["dotnet"],
            ProjectFiles = ["*.csproj", "*.fsproj", "*.sln", "*.slnx"],
            NeededPrograms = [Winget]
        },
        new DeveloperTool("Node.js", WingetCommand("OpenJS.NodeJS.LTS"), new Uri("https://nodejs.org/en/download"))
        {
            Purpose = "For JavaScript and TypeScript",
            Programs = ["node", "npm", "npx"],
            ProjectFiles = ["package.json"],
            ServerLanguage = "TypeScript",
            NeededPrograms = [Winget]
        },
        new DeveloperTool(
            "PHP", WingetCommand("PHP.PHP.8.5"), new Uri("https://www.php.net/manual/en/install.windows.php"))
        {
            Programs = ["php"],
            ProjectFiles = ["composer.json"],
            NeededPrograms = [Winget]
        },
        // Every package of Python in winget is for one version. This one always gets the newest.
        new DeveloperTool(
            "Python",
            "irm https://astral.sh/uv/install.ps1 | iex\n& \"$HOME\\.local\\bin\\uv.exe\" python install --default",
            new Uri("https://docs.astral.sh/uv/guides/install-python/"))
        {
            Programs = ["python"],
            ProjectFiles = ["pyproject.toml", "requirements.txt", "setup.py", "Pipfile"],
            ServerLanguage = "Python"
        },
        new DeveloperTool(
            "Ruby", WingetCommand("RubyInstallerTeam.RubyWithDevKit.4.0"), new Uri("https://rubyinstaller.org"))
        {
            Programs = ["ruby", "gem"],
            ProjectFiles = ["Gemfile"],
            ServerLanguage = "Ruby",
            NeededPrograms = [Winget]
        },
        new DeveloperTool("Rust", WingetCommand("Rustlang.Rustup"), new Uri("https://rust-lang.org/tools/install/"))
        {
            Programs = ["rustc", "cargo", "rustup"],
            ProjectFiles = ["Cargo.toml"],
            ServerLanguage = "Rust",
            NeededPrograms = [Winget, CppTools]
        },
        new DeveloperTool(
            "Swift", WingetCommand("Swift.Toolchain"), new Uri("https://www.swift.org/install/windows/"))
        {
            Programs = ["swift"],
            ProjectFiles = ["Package.swift"],
            ServerLanguage = "Swift",
            NeededPrograms = [Winget, CppTools]
        }
    ];

    // MARK: Finding tools

    /// <summary>Null when it is not on this computer, or does not work.</summary>
    public async Task<InstalledTool?> FindOnThisComputer(CancellationToken cancellationToken = default)
    {
        if (Programs[0] == VisualCpp.Compiler)
        {
            return VisualCpp.Find();
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? path = ToolFinder.Shared.PathOf(Programs[0]);
        if (path is null || !await LanguageServerKind.IsReallyInstalled(path, home, cancellationToken))
        {
            return null;
        }
        try
        {
            var request = new CommandRequest(path, VersionArguments, home);
            CommandResult result = await CommandRunner.Run(request, cancellationToken: cancellationToken);
            // Windows has a "python" that only opens the Microsoft Store. It fails here, like a broken program.
            // Java writes its version where other programs write their errors.
            return result.ExitCode == 0
                ? new InstalledTool(ReadVersion(result.Output + "\n" + result.ErrorOutput), path)
                : null;
        }
        catch (CrosscodeError)
        {
            // A program that can't even start is of no use.
            return null;
        }
    }

    /// <summary>The tools that are on this computer, by their names. Without tools, it looks for all of them.</summary>
    public static async Task<ValueMap<string, InstalledTool>> FindInstalled(
        ValueList<DeveloperTool>? tools = null, CancellationToken cancellationToken = default)
    {
        ValueList<DeveloperTool> wantedTools = tools ?? All;
        InstalledTool?[] results = await Task.WhenAll(
            wantedTools.Select(tool => tool.FindOnThisComputer(cancellationToken)));
        ValueMap<string, InstalledTool> found = ValueMap<string, InstalledTool>.Empty;
        for (int index = 0; index < results.Length; index++)
        {
            if (results[index] is { } installedTool)
            {
                found = found.Setting(wantedTools[index].Name, installedTool);
            }
        }
        return found;
    }

    /// <summary>The first number in a text. Example: "1.27.5" for "go version go1.27.5 windows/amd64".</summary>
    internal static string ReadVersion(string text) => VersionPattern().Match(text).Value;

    [GeneratedRegex(@"[0-9]+(\.[0-9]+)*")]
    private static partial Regex VersionPattern();

    /// <summary>The languages that a project uses, from the files at the top of its folder.</summary>
    public static ValueList<DeveloperTool> LanguagesOfProject(string folder)
    {
        List<string> files = [];
        try
        {
            files.AddRange(Directory.GetFiles(folder).Select(file => Path.GetFileName(file)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A folder that was moved or deleted uses nothing.
        }
        return All.Where(tool => tool.ProjectFiles.Any(projectFile => HasFile(files, projectFile))).ToValueList();
    }

    private static bool HasFile(List<string> files, string projectFile)
    {
        // Windows does not care about upper and lower case in the names of files.
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return projectFile.StartsWith('*')
            ? files.Any(file => file.EndsWith(projectFile[1..], comparison))
            : files.Any(file => file.Equals(projectFile, comparison));
    }
}

/// <summary>
/// Microsoft's compiler for C and C++. It comes with Visual Studio or with its build tools, and is never
/// in the search path. Other programs look for it in these folders too.
/// </summary>
internal static class VisualCpp
{
    public const string Compiler = "cl";

    public static InstalledTool? Find()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        // The build tools are a 32-bit program, so they go in the second folder.
        string[] programFolders = [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];
        return programFolders.Select(folder => FindIn(Path.Combine(folder, "Microsoft Visual Studio")))
            .FirstOrDefault(found => found is not null);
    }

    /// <summary>Example of a folder with the compiler: "18\BuildTools\VC\Tools\MSVC\14.50.35717".</summary>
    internal static InstalledTool? FindIn(string studioFolder)
    {
        foreach (string release in SubfoldersOf(studioFolder))
        {
            foreach (string edition in SubfoldersOf(release))
            {
                string compilers = Path.Combine(edition, "VC", "Tools", "MSVC");
                string? newest = SubfoldersOf(compilers).LastOrDefault(
                    folder => Directory.Exists(Path.Combine(folder, "bin")));
                if (newest is not null)
                {
                    return new InstalledTool(Path.GetFileName(newest), newest);
                }
            }
        }
        return null;
    }

    private static List<string> SubfoldersOf(string folder)
    {
        try
        {
            return [.. Directory.GetDirectories(folder).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Most computers do not have all of these folders.
            return [];
        }
    }
}

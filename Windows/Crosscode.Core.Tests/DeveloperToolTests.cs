using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>None of these run a real install command.</summary>
public class DeveloperToolTests
{
    private static readonly Uri Page = new("https://example.com");

    [Theory]
    [InlineData("go version go1.27.5 windows/amd64", "1.27.5")]
    [InlineData("openjdk version \"25\" 2025-09-16", "25")]
    [InlineData("git version 2.56.1.windows.1", "2.56.1")]
    [InlineData("no number", "")]
    public void ReadsVersions(string text, string version)
    {
        Assert.Equal(version, DeveloperTool.ReadVersion(text));
    }

    [Fact]
    public void SeesWhichLanguagesAProjectUses()
    {
        using var folder = new TestFolder();
        Assert.Empty(DeveloperTool.LanguagesOfProject(folder.Path));
        foreach (string file in (string[])["go.mod", "package.json", "Shop.csproj", "notes.txt"])
        {
            File.WriteAllText(Path.Combine(folder.Path, file), "");
        }
        Assert.Equal(
            ["Go", ".NET", "Node.js"], DeveloperTool.LanguagesOfProject(folder.Path).Select(tool => tool.Name));
        Assert.Empty(DeveloperTool.LanguagesOfProject(Path.Combine(folder.Path, "missing")));
    }

    [Fact]
    public async Task FindsOnlyToolsThatWork()
    {
        // These tests need .NET, so it is always here.
        DeveloperTool working = DeveloperTool.Git with { Name = "Working", Programs = ["dotnet"] };
        DeveloperTool broken = working with { Name = "Broken", VersionArguments = ["crosscode-missing-command"] };
        DeveloperTool missing = working with { Name = "Missing", Programs = ["crosscode-missing-tool"] };

        ValueMap<string, InstalledTool> found = await DeveloperTool.FindInstalled([working, broken, missing]);
        Assert.Equal(["Working"], found.Keys);
        Assert.NotEmpty(found["Working"].Version);
    }

    [Fact]
    public void KnowsWhatBringsANeededProgram()
    {
        foreach (LanguageServerKind kind in LanguageServerKind.All)
        {
            NeededProgram neededProgram = kind.Installation.NeededProgram;
            Assert.Equal(neededProgram.Program == "winget", neededProgram.Tool is null);
        }
        Assert.Equal("Node.js", new NeededProgram("npm", "Node.js", Page).Tool?.Name);
        // A name that is wrong would hide the offer to add the server.
        foreach (DeveloperTool tool in DeveloperTool.All.Where(tool => tool.ServerLanguage is not null))
        {
            Assert.NotNull(tool.LanguageServer);
        }
    }

    /// <summary>Nobody could answer a question of winget. Accepting an agreement is up to the user.</summary>
    [Fact]
    public void WingetNeitherAsksNorAccepts()
    {
        foreach (DeveloperTool tool in DeveloperTool.All)
        {
            bool usesWinget = tool.Command.StartsWith("winget ", StringComparison.Ordinal);
            Assert.Equal(usesWinget, tool.NeededPrograms.Contains(DeveloperTool.Winget));
            Assert.Equal(usesWinget, tool.Command.Contains("--disable-interactivity"));
            Assert.DoesNotContain("--accept", tool.Command);
        }
    }

    [Fact]
    public void FindsTheCompilerOfVisualStudio()
    {
        using var folder = new TestFolder();
        Assert.Null(VisualCpp.FindIn(folder.Path));
        // Visual Studio without the parts for C++ has no such folder.
        Directory.CreateDirectory(Path.Combine(folder.Path, "18", "Community", "Common7"));
        Assert.Null(VisualCpp.FindIn(folder.Path));

        string compilers = Path.Combine(folder.Path, "18", "BuildTools", "VC", "Tools", "MSVC");
        Directory.CreateDirectory(Path.Combine(compilers, "14.44.35207", "bin"));
        Directory.CreateDirectory(Path.Combine(compilers, "14.50.35717", "bin"));
        Assert.Equal("14.50.35717", VisualCpp.FindIn(folder.Path)?.Version);
    }

    /// <summary>The "python" in that folder only opens the Microsoft Store.</summary>
    [Fact]
    public void TheStoreFolderComesLast()
    {
        const string store = @"C:\Users\sam\AppData\Local\Microsoft\WindowsApps\";
        Assert.Equal(
            [@"C:\Windows", @"C:\Python", store],
            ToolFinder.MoveStoreFolderToEnd([@"C:\Windows", store, @"C:\Python"]));
    }
}

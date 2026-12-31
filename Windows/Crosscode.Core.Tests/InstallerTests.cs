using Crosscode.AcpTestHelper;
using Xunit;

namespace Crosscode.Core.Tests;

/// <summary>These use harmless commands. They never run a real installer.</summary>
public class InstallerTests
{
    private static InstallRecipe MakeRecipe(string command)
    {
        return new InstallRecipe(
            new InstallTarget.Harness(HarnessKind.Codex), command, new Uri("https://example.com"));
    }

    [Fact]
    public async Task RunsTheCommandAndPassesSettings()
    {
        using var folder = new TestFolder();
        string file = Path.Combine(folder.Path, "result.txt");
        // The real commands also hand a script from one program to the next.
        string command = OperatingSystem.IsWindows()
            ? $"\"Set-Content -Path '{file}' -Value `$env:QUIET\" | iex"
            : $"echo \"echo $QUIET > '{file}'\" | bash";
        InstallRecipe recipe = MakeRecipe(command) with
        {
            ExtraEnvironment = ValueMap<string, string>.Empty.Setting("QUIET", "yes")
        };
        await ProgramInstaller.Install(recipe, _ => { });
        Assert.Equal("yes", File.ReadAllText(file).Trim());
    }

    [Fact]
    public async Task ReportsAFailedDownload()
    {
        string command = OperatingSystem.IsWindows()
            ? "& { throw 'no network' } | iex"
            : "{ echo 'no network' >&2; false; } | bash";
        CrosscodeError error = await Assert.ThrowsAsync<CrosscodeError>(
            () => ProgramInstaller.Install(MakeRecipe(command), _ => { }));
        Assert.Equal("The installer stopped with an error. no network", error.Message);
    }

    /// <summary>For commands that start a program, such as npm, instead of a script.</summary>
    [Fact]
    public async Task ReportsAProgramThatFailed()
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(
            folder, new LoginScenario(null, [new LoginStep(PrintError: "no such package", ExitCode: 3)]));
        string command = OperatingSystem.IsWindows() ? $"& '{program}'" : $"'{program}'";
        List<string> output = [];
        CrosscodeError error = await Assert.ThrowsAsync<CrosscodeError>(
            () => ProgramInstaller.Install(MakeRecipe(command), output.Add));
        Assert.Equal("The installer stopped with an error. no such package", error.Message);
        Assert.Equal(["no such package"], output);
    }

    [Fact]
    public void EveryAgentHasAnOfficialCommand()
    {
        foreach (HarnessKind harness in HarnessKinds.All)
        {
            InstallRecipe recipe = InstallRecipe.OfficialFor(harness);
            Assert.Equal(new InstallTarget.Harness(harness.ProgramOwner()), recipe.Target);
            Assert.NotEmpty(recipe.Command);
            // The commands for the Mac need bash.
            Assert.DoesNotContain("bash", recipe.Command);
        }
    }

    [Fact]
    public void RemovesColorCodes()
    {
        Assert.Equal("Done now", ProgramInstaller.RemoveColorCodes("\u001B[1;32mDone\u001B[0m now"));
    }

    [Fact]
    public void NamesTheDefaultModel()
    {
        const string line =
            """
            {"response":{"response":{"models":[{"value":"default","resolvedModel":"m1","displayName":"Default (recommended)"},{"value":"opus","resolvedModel":"m1","displayName":"Opus 5.6"}]}}}
            """;
        Assert.Equal(["Opus 5.6", "Opus 5.6"], HarnessChecker.ReadClaudeModels(line).Select(model => model.ShortName));
    }

    /// <summary>Stopping must also stop programs that the check command started.</summary>
    [Fact]
    public async Task StoppingAlsoStopsChildPrograms()
    {
        using var folder = new TestFolder();
        string program = HelperProgram.MakeLogin(
            folder, new LoginScenario(null, [new LoginStep(PrintsProcessId: true), new LoginStep(ReadsLine: true)]));
        // The second command keeps the shell from handing over to the program completely.
        string separator = OperatingSystem.IsWindows() ? "&" : ";";
        CommandRequest request = CommandShell.Request($"\"{program}\" {separator} echo a", folder.Path);
        using var stop = new CancellationTokenSource();
        int? processId = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CommandRunner.Run(request, new LiveInput(), keepsOutput: true, line =>
            {
                processId = HelperProgram.ReadProcessId(line);
                stop.Cancel();
            }, stop.Token));
        Assert.NotNull(processId);
        Assert.True(await HelperProgram.HasEnded(processId.Value));
    }
}

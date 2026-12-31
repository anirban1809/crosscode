using Xunit;

namespace Crosscode.Core.Tests;

public class BranchTests
{
    /// <summary>A project with "main" open, and a branch "other" where notes.txt is different.</summary>
    private static async Task<TestProject> MakeProject()
    {
        TestProject test = await TestProject.Make();
        var git = new Git(test.ProjectPath);
        await git.Run(["switch", "--quiet", "-c", "other"]);
        WriteNotes("other\n", test.ProjectPath);
        await git.Run(["commit", "--quiet", "--all", "--message", "Other", "--date", "2030-01-01T00:00:00"]);
        await git.Run(["switch", "--quiet", "main"]);
        return test;
    }

    private static void WriteNotes(string text, string folder)
    {
        File.WriteAllText(Path.Combine(folder, "notes.txt"), text);
    }

    private static string ReadNotes(string folder) => File.ReadAllText(Path.Combine(folder, "notes.txt"));

    [Fact]
    public async Task ListsTheCurrentBranchFirst()
    {
        using TestProject test = await MakeProject();
        var git = new Git(test.ProjectPath);
        Assert.Equal([new Branch("main", IsCurrent: true), new Branch("other")], await git.Branches());

        Workspace workspace = await Workspace.Create("Try", test.ProjectPath, test.Storage);
        ValueList<Branch> branches = await git.Branches();
        Assert.Equal(new Branch("main", IsCurrent: true), branches[0]);
        Assert.Contains(new Branch(workspace.BranchName, IsOpenElsewhere: true), branches);

        // Without an open branch, there is no current one.
        await git.Run(["switch", "--quiet", "--detach"]);
        Assert.DoesNotContain(await git.Branches(), branch => branch.IsCurrent);
    }

    [Fact]
    public async Task StartsAWorktreeFromTheChosenBranch()
    {
        using TestProject test = await MakeProject();
        var git = new Git(test.ProjectPath);
        // A tag with the same name must not be used instead.
        await git.Run(["tag", "other", "main"]);

        Workspace workspace = await Workspace.Create(
            "Try", test.ProjectPath, test.Storage, startBranch: "other");
        Assert.Equal("other\n", ReadNotes(workspace.Folder));
        Assert.NotEqual("other", workspace.BranchName);
        Assert.Equal("one\ntwo\nthree\n", ReadNotes(test.ProjectPath));
        Assert.Equal("main", await git.CurrentBranch());
    }

    [Fact]
    public async Task SwitchesTheProjectFolderWithoutLosingEdits()
    {
        using TestProject test = await MakeProject();
        var git = new Git(test.ProjectPath);

        WriteNotes("my edit\n", test.ProjectPath);
        await Assert.ThrowsAsync<CrosscodeError>(() => git.SwitchBranch("other"));
        Assert.Equal("my edit\n", ReadNotes(test.ProjectPath));
        Assert.Equal("main", await git.CurrentBranch());

        WriteNotes("one\ntwo\nthree\n", test.ProjectPath);
        await git.SwitchBranch("other");
        Assert.Equal("other\n", ReadNotes(test.ProjectPath));
        Assert.Equal("other", await git.CurrentBranch());
    }

    [Fact]
    public async Task NoticesFilesThatDifferOnTheChosenBranch()
    {
        using TestProject test = await MakeProject();
        var code = new CodeFolder(test.ProjectPath, UsesGit: true);
        Assert.False(await code.HasUncommittedEdits("notes.txt"));
        Assert.False(await code.HasUncommittedEdits("notes.txt", startBranch: "main"));
        Assert.True(await code.HasUncommittedEdits("notes.txt", startBranch: "other"));
    }
}

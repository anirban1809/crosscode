using Xunit;

namespace Crosscode.Core.Tests;

public class RecycleBinTests
{
    [Fact]
    public void KeepsBothWhenTwoHaveTheSameName()
    {
        using var files = new SkillTestFiles();
        files.Write("1", "first/notes/a.txt");
        files.Write("2", "second/notes/a.txt");
        string bin = files.PathOf("bin");
        string firstPlace = RecycleBin.MoveIntoFolder(files.PathOf("first/notes"), bin);
        string secondPlace = RecycleBin.MoveIntoFolder(files.PathOf("second/notes"), bin);
        Assert.Equal("1", File.ReadAllText(Path.Combine(firstPlace, "a.txt")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(secondPlace, "a.txt")));
    }

    /// <summary>This one leaves a small folder in the Recycle Bin, because nothing else shows that it works.</summary>
    [Fact]
    public void MovesAFolderToTheRecycleBinOfWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has this Recycle Bin.");
        using var files = new SkillTestFiles();
        files.Write("x", "crosscode-test/a.txt");
        Assert.Null(RecycleBin.Move(files.PathOf("crosscode-test")));
        Assert.False(Path.Exists(files.PathOf("crosscode-test")));
    }
}

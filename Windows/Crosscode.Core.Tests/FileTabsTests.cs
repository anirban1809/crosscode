using Xunit;

namespace Crosscode.Core.Tests;

public class FileTabsTests
{
    private static FileTabs MakeTabs(params string[] paths)
    {
        var tabs = new FileTabs();
        foreach (string path in paths)
        {
            tabs = tabs.Open(path);
        }
        return tabs;
    }

    [Fact]
    public void OpensEachFileOnce()
    {
        FileTabs tabs = MakeTabs("a.ts", "b.ts", "c.ts");
        Assert.Equal("c.ts", tabs.SelectedPath);
        tabs = tabs.Open("a.ts");
        Assert.Equal<ValueList<string>>(["a.ts", "b.ts", "c.ts"], tabs.Paths);
        Assert.Equal("a.ts", tabs.SelectedPath);
    }

    [Fact]
    public void ShowsANeighborAfterClosing()
    {
        FileTabs tabs = MakeTabs("a.ts", "b.ts", "c.ts").Open("b.ts");
        tabs = tabs.Close("b.ts");
        Assert.Equal("c.ts", tabs.SelectedPath);
        tabs = tabs.Close("c.ts");
        Assert.Equal("a.ts", tabs.SelectedPath);
        tabs = tabs.Close("a.ts");
        Assert.Equal(new FileTabs(), tabs);
    }

    [Fact]
    public void KeepsTheFileOnScreenWhenAnotherOneCloses()
    {
        FileTabs tabs = MakeTabs("a.ts", "b.ts", "c.ts").Close("a.ts").Close("not open.ts");
        Assert.Equal<ValueList<string>>(["b.ts", "c.ts"], tabs.Paths);
        Assert.Equal("c.ts", tabs.SelectedPath);
        Assert.Equal(MakeTabs("b.ts"), tabs.CloseOthers("b.ts"));
    }

    [Fact]
    public void GoesAroundInBothDirections()
    {
        FileTabs tabs = MakeTabs("a.ts", "b.ts", "c.ts");
        Assert.Equal("a.ts", tabs.NextPath);
        Assert.Equal("b.ts", tabs.PreviousPath);
        Assert.Equal("c.ts", tabs.Open("a.ts").PreviousPath);
        Assert.Null(new FileTabs().NextPath);
    }

    [Fact]
    public void FindsFilesWithTheSameName()
    {
        FileTabs tabs = MakeTabs("web/index.ts", "api/index.ts", "main.ts");
        Assert.True(tabs.SharesItsName("web/index.ts"));
        Assert.False(tabs.SharesItsName("main.ts"));
    }
}

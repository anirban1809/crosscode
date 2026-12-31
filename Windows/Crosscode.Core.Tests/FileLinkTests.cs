using Xunit;

namespace Crosscode.Core.Tests;

public class FileLinkTests
{
    private static readonly string[] Files = [
        "README.md", "Makefile", "frontend/README.md", "docs/api-contract.md", "src/app.ts",
        "web/index.ts", "server/index.ts", ".gitignore"
    ];

    private readonly FileNames names = new("/not/on/disk", Files);
    private readonly FileNames windowsNames = new(@"C:\work\app", Files);

    /// <summary>The linked parts of a text, and the first file that each one opens.</summary>
    private static ValueList<string> LinksIn(string text, FileNames names)
    {
        return names.LinksIn(text)
            .Select(match => $"{text.Substring(match.Range.Start, match.Range.Length)} -> {match.Link.Paths[0]}")
            .ToValueList();
    }

    [Theory]
    [InlineData("docs/api-contract.md", "docs/api-contract.md")]
    [InlineData("./docs/api-contract.md", "docs/api-contract.md")]
    [InlineData("/not/on/disk/src/app.ts", "src/app.ts")]
    [InlineData("api-contract.md", "docs/api-contract.md")]
    [InlineData("Makefile", "Makefile")]
    // The file at the top of the project goes before others with the same name.
    [InlineData("README.md", "README.md")]
    [InlineData("index.ts", "web/index.ts", "server/index.ts")]
    public void FindsFilesByPathOrName(string text, params string[] paths)
    {
        Assert.Equal(new FileLink(paths.ToValueList()), names.LinkFor(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("docs")]
    [InlineData("docs/")]
    [InlineData("missing.ts")]
    [InlineData("contract.md")]
    [InlineData("../README.md")]
    [InlineData("corepack pnpm dev")]
    [InlineData("/")]
    public void LeavesOtherTextAlone(string text)
    {
        Assert.Null(names.LinkFor(text));
    }

    [Theory]
    [InlineData("src/app.ts:12", 12, 12)]
    [InlineData("src/app.ts:12:5", 12, 12)]
    [InlineData("app.ts:12-20", 12, 20)]
    [InlineData("app.ts:20-12", 20, 20)]
    [InlineData("app.ts#L12-L20", 12, 20)]
    public void ReadsLineNumbers(string text, int first, int last)
    {
        Assert.Equal(new FileLink(["src/app.ts"], new LineRange(first, last)), names.LinkFor(text));
    }

    [Theory]
    [InlineData("app.ts:0")]
    [InlineData("app.ts:99999999999999999999")]
    public void RefusesImpossibleLineNumbers(string text)
    {
        Assert.Null(names.LinkFor(text));
    }

    [Fact]
    public void FindsFilesInSentences()
    {
        Assert.Equal<ValueList<string>>(
            ["README.md -> README.md", "src/app.ts:3 -> src/app.ts", ".gitignore -> .gitignore"],
            LinksIn("See README.md, (src/app.ts:3) and \u201C.gitignore\u201D.", names));
        Assert.Equal<ValueList<string>>(
            ["app.ts -> src/app.ts", "docs/api-contract.md -> docs/api-contract.md"],
            LinksIn("Is it in app.ts? Look:\u2028docs/api-contract.md:", names));
        // Only code says "Makefile" without anything that makes it look like a file.
        Assert.Empty(LinksIn("A Makefile, e.g. 1.5 or https://example.com/README.md ...", names));
    }

    [Fact]
    public void ReadsAddresses()
    {
        Assert.Equal(new FileLink(["src/app.ts"], new LineRange(7, 7)), names.LinkForAddress("src/app.ts:7"));
        Assert.Null(names.LinkForAddress("https://example.com/README.md"));
    }

    [Fact]
    public void FindsFilesThatAreNotListed()
    {
        using var folder = new TestFolder();
        string data = Path.Combine(folder.Path, "backend", ".data");
        Directory.CreateDirectory(data);
        string fullPath = Path.Combine(data, "my db.json");
        File.WriteAllText(fullPath, "{}");

        var folderNames = new FileNames(folder.Path, []);
        Assert.Equal(new FileLink(["backend/.data/my db.json"]), folderNames.LinkFor("backend/.data/my db.json"));
        Assert.Null(folderNames.LinkFor("backend/.data"));

        var outside = new FileNames("/not/on/disk", []);
        Assert.Equal(new FileLink([fullPath]), outside.LinkFor(fullPath));
        Assert.Equal(new FileLink([fullPath]), outside.LinkForAddress(new Uri(fullPath).AbsoluteUri));
    }

    // MARK: Windows

    [Theory]
    [InlineData(@"C:\work\app\src\app.ts:12")]
    [InlineData("C:/work/app/src/app.ts:12")]
    [InlineData(@"c:\Work\app\src\App.ts:12:3")]
    [InlineData(@"src\app.ts:12")]
    [InlineData(@".\src\app.ts:12")]
    [InlineData("src/app.ts#L12")]
    public void FindsFilesByWindowsPath(string text)
    {
        Assert.Equal(new FileLink(["src/app.ts"], new LineRange(12, 12)), windowsNames.LinkFor(text));
    }

    [Theory]
    // The colon after the drive is not in front of a line number.
    [InlineData(@"C:\work\app\src\app.ts")]
    [InlineData("file:///C:/work/app/src/app.ts")]
    [InlineData("file:///c%3A/work/app/src/app.ts")]
    [InlineData(@"C:\work\app\src\app%2Ets")]
    public void ReadsWindowsAddresses(string address)
    {
        Assert.Equal(new FileLink(["src/app.ts"]), windowsNames.LinkForAddress(address));
    }

    [Fact]
    public void FindsWindowsPathsInSentences()
    {
        Assert.Equal<ValueList<string>>(
            [@"C:\work\app\src\app.ts:3 -> src/app.ts", @"docs\api-contract.md -> docs/api-contract.md"],
            LinksIn(@"I changed C:\work\app\src\app.ts:3, and (docs\api-contract.md).", windowsNames));
    }

    [Theory]
    [InlineData(@"C:\other\app.ts")]
    [InlineData(@"..\app\README.md")]
    [InlineData("C:")]
    [InlineData(@"C:\")]
    // Only looking for this file would make Windows connect to that server.
    [InlineData(@"\\server\share\app.ts")]
    [InlineData("//example.com/app.ts")]
    public void LeavesOtherWindowsTextAlone(string text)
    {
        Assert.Null(windowsNames.LinkFor(text));
    }
}

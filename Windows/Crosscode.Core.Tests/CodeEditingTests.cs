using System.Runtime.Versioning;
using System.Text;
using Xunit;

namespace Crosscode.Core.Tests;

public class CodeEditingTests
{
    private static CodeFolder MakeCode(TestFolder folder, Dictionary<string, byte[]> files)
    {
        foreach ((string path, byte[] data) in files)
        {
            File.WriteAllBytes(Path.Combine(folder.Path, path), data);
        }
        return new CodeFolder(folder.Path, UsesGit: false);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    // MARK: Saving

    [Fact]
    public void SavesExactlyWhatWasEdited()
    {
        using var folder = new TestFolder();
        CodeFolder code = MakeCode(folder, new()
        {
            ["mac.txt"] = Bytes("one\ntwo\n"),
            ["windows.txt"] = Bytes("one\r\ntwo")
        });

        CodeFile macFile = code.Open("mac.txt");
        Assert.Equal("one\ntwo\n", macFile.Text);
        Assert.Null(macFile.ReadOnlyReason);
        macFile = macFile.ReplaceText("one\n2\n\n");
        Assert.Equal<ValueList<string>>(["one", "2", ""], macFile.Lines);
        code.Save(macFile);
        Assert.Equal(Bytes("one\n2\n\n"), File.ReadAllBytes(Path.Combine(folder.Path, "mac.txt")));
        Assert.Equal(macFile, code.Open("mac.txt"));

        CodeFile windowsFile = code.Open("windows.txt").ReplaceText("one\n2\r\n3");
        code.Save(windowsFile);
        Assert.Equal(Bytes("one\r\n2\r\n3"), File.ReadAllBytes(Path.Combine(folder.Path, "windows.txt")));
        // The new files that were swapped with the old ones are gone.
        Assert.Equal(2, Directory.GetFiles(folder.Path).Length);
    }

    [Fact]
    public void KeepsTheByteOrderMark()
    {
        using var folder = new TestFolder();
        CodeFolder code = MakeCode(folder, new() { ["a.cs"] = Bytes("\uFEFFone\r\ntwo\r\n") });
        CodeFile file = code.Open("a.cs");
        Assert.Null(file.ReadOnlyReason);
        Assert.Equal("one\ntwo\n", file.Text);
        code.Save(file.ReplaceText("new\n"));
        Assert.Equal(Bytes("\uFEFFnew\r\n"), File.ReadAllBytes(Path.Combine(folder.Path, "a.cs")));
    }

    [Fact]
    public void SavesAFileThatAnotherAppHasOpen()
    {
        using var folder = new TestFolder();
        CodeFolder code = MakeCode(folder, new() { ["a.txt"] = Bytes("one\n") });
        CodeFile file = code.Open("a.txt").ReplaceText("two\n");
        string path = Path.Combine(folder.Path, "a.txt");
        // Windows does not allow to swap such a file for another one.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            code.Save(file);
        }
        Assert.Equal("two\n", File.ReadAllText(path));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void KeepsPermissionsAndLinks()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such permissions, and rarely allows such links.");
        using var folder = new TestFolder();
        CodeFolder code = MakeCode(folder, new() { ["run.sh"] = Bytes("old\n") });
        string script = Path.Combine(folder.Path, "run.sh");
        string link = Path.Combine(folder.Path, "link.sh");
        UnixFileMode mode = File.GetUnixFileMode(script) | UnixFileMode.UserExecute;
        File.SetUnixFileMode(script, mode);
        File.CreateSymbolicLink(link, "run.sh");

        code.Save(code.Open("link.sh").ReplaceText("new\n"));
        Assert.Equal("new\n", File.ReadAllText(script));
        Assert.Equal(mode, File.GetUnixFileMode(script));
        Assert.Equal("run.sh", new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void DoesNotEditFilesItWouldDamage()
    {
        using var folder = new TestFolder();
        using var otherFolder = new TestFolder();
        CodeFolder code = MakeCode(folder, new()
        {
            ["latin.txt"] = [0x63, 0x61, 0x66, 0xE9],
            ["mixed.txt"] = Bytes("one\r\ntwo\nthree"),
            ["protected.txt"] = Bytes("one\n")
        });
        string outsideFile = Path.Combine(otherFolder.Path, "library.txt");
        File.WriteAllText(outsideFile, "one\n");
        string protectedFile = Path.Combine(folder.Path, "protected.txt");
        File.SetAttributes(protectedFile, File.GetAttributes(protectedFile) | FileAttributes.ReadOnly);

        foreach (string path in new[] { "latin.txt", "mixed.txt", "protected.txt", outsideFile })
        {
            CodeFile file = code.Open(path);
            Assert.NotNull(file.ReadOnlyReason);
            Assert.Throws<CrosscodeError>(() => code.Save(file));
        }
    }

    [Fact]
    public void FindsFilesThatOtherAppsChanged()
    {
        using var folder = new TestFolder();
        CodeFolder code = MakeCode(folder, new() { ["same"] = [], ["edited"] = [], ["removed"] = [] });
        IReadOnlyDictionary<string, DateTimeOffset> before = code.ChangeDates(["same", "edited", "removed"]);
        File.SetLastWriteTimeUtc(Path.Combine(folder.Path, "edited"), DateTime.UnixEpoch.AddSeconds(1_000));
        File.WriteAllBytes(Path.Combine(folder.Path, "new"), []);
        IReadOnlyDictionary<string, DateTimeOffset> after = code.ChangeDates(["same", "edited", "new", "missing"]);

        string project = Path.GetFullPath("/p");
        Assert.Equal<IEnumerable<OutsideChange>>(
            [
                new OutsideChange(Path.Combine(project, "edited"), OutsideChangeKind.Changed),
                new OutsideChange(Path.Combine(project, "new"), OutsideChangeKind.Created),
                new OutsideChange(Path.Combine(project, "removed"), OutsideChangeKind.Deleted)
            ],
            OutsideChange.Find(before, after, project).OrderBy(change => change.Path, StringComparer.Ordinal));
    }

    // MARK: Lines

    [Fact]
    public void GoesFromPlacesToLinesAndBack()
    {
        // The smiley counts as two characters.
        var lines = new TextLines("ab\n\U0001F600c\n");
        Assert.Equal(3, lines.Count);
        Assert.Equal([1, 1, 2, 2, 3], new[] { 0, 2, 3, 6, 7 }.Select(lines.LineNumberAt));
        Assert.Equal(new TextPosition(1, 2), lines.PositionAt(5));
        Assert.Equal(5, lines.PlaceOf(new TextPosition(1, 2)));
        // Too far to the right, and too far down.
        Assert.Equal(2, lines.PlaceOf(new TextPosition(0, 99)));
        Assert.Equal(2, lines.PlaceOf(new TextPosition(0, int.MaxValue)));
        Assert.Equal(7, lines.PlaceOf(new TextPosition(99, 0)));
        Assert.Equal(new TextSpan(3, 4), lines.RangeOfLine(2));
        Assert.Equal(1, new TextLines("").Count);
        Assert.Equal(new TextLines("a\nb"), new TextLines("c\nd"));
    }

    [Fact]
    public void FollowsTheIndentationOfTheFile()
    {
        Assert.Equal("\t", Indentation.UnitIn(["a {", "\tb"], "a.c"));
        Assert.Equal("  ", Indentation.UnitIn(["/*", " * text", " */", "a {", "  b"], "a.ts"));
        Assert.Equal("\t", Indentation.UnitIn([""], "a.go"));
        Assert.Equal("    ", Indentation.UnitIn([""], "a.py"));
        Assert.Equal("    ", Indentation.AfterReturn("  if (a) {", "  "));
        Assert.Equal("  ", Indentation.AfterReturn("  b", "  "));
        Assert.Equal("  a", Indentation.RemovingOneLevel("      a", "    "));
        Assert.Equal("a", Indentation.RemovingOneLevel(" a", "\t"));
        Assert.Equal("\ta", Indentation.RemovingOneLevel("\t\ta", "\t"));
    }
}

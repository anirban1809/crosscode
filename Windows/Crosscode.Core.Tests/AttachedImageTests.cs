using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Crosscode.Core.Tests;

public class AttachedImageTests
{
    static AttachedImageTests()
    {
        DraftImage.PictureConverter = new FakePictureConverter();
    }

    [Theory]
    [InlineData(TestPictureKind.Png, ImageFileType.Png)]
    [InlineData(TestPictureKind.Jpeg, ImageFileType.Jpeg)]
    [InlineData(TestPictureKind.Gif, ImageFileType.Gif)]
    [InlineData(TestPictureKind.Webp, ImageFileType.Webp)]
    internal void KeepsASmallPictureAsItIs(TestPictureKind kind, ImageFileType fileType)
    {
        byte[] data = TestPicture.Make(width: 300, height: 20, kind);
        var draft = new DraftImage("a", data);
        Assert.Same(data, draft.Data);
        Assert.Equal(fileType, draft.FileType);
        Assert.Equal((300, 20), (draft.Width, draft.Height));
    }

    [Fact]
    public void MakesALargePictureSmaller()
    {
        var draft = new DraftImage("a.png", TestPicture.Make(width: 4_000, height: 1_000));
        Assert.Equal((2_000, 500), (draft.Width, draft.Height));
    }

    [Fact]
    public void ChangesKindsThatAgentsCannotRead()
    {
        byte[] data = TestPicture.Make(width: 30, height: 20, TestPictureKind.Tiff);
        Assert.Equal(ImageFileType.Png, new DraftImage("a.tiff", data).FileType);
    }

    [Fact]
    public void TurnsAPhotoUpright()
    {
        const int quarterTurn = 6;
        byte[] data = TestPicture.Make(width: 30, height: 20, TestPictureKind.Jpeg, quarterTurn);
        var draft = new DraftImage("a.jpg", data);
        Assert.Equal((20, 30), (draft.Width, draft.Height));
    }

    [Fact]
    public void RefusesOtherFiles()
    {
        Assert.Throws<CrosscodeError>(() => new DraftImage("notes.png", Encoding.UTF8.GetBytes("hello")));
    }

    /// <summary>A file can end anywhere, for example when a download stopped halfway.</summary>
    [Theory]
    [InlineData(TestPictureKind.Png)]
    [InlineData(TestPictureKind.Jpeg)]
    [InlineData(TestPictureKind.Gif)]
    [InlineData(TestPictureKind.Webp)]
    internal void SurvivesAPictureThatIsCutOff(TestPictureKind kind)
    {
        byte[] data = TestPicture.Make(width: 30, height: 20, kind);
        for (int i = 0; i < data.Length; i++)
        {
            // This only must not throw. What is left can still be enough to know the size.
            PictureHeader.Read(data.AsSpan(0, i));
        }
        Assert.Null(PictureHeader.Read(data.AsSpan(0, 9)));
    }

    [Fact]
    public void SavesSendsAndRemovesPictures()
    {
        using var folder = new TestFolder();
        var storage = new Storage(folder.Path);
        byte[] data = TestPicture.Make(width: 30, height: 20);
        ValueList<AttachedImage> images = storage.SaveImages([new DraftImage("login page.png", data)]);
        string path = images[0].Path;
        Assert.Equal("login page.png", images[0].Name);
        Assert.Equal(data, Assert.Single(storage.ReadImages(images)).Data);

        string input = ClaudeCodeAgent.MakeInput("What is this?", [path]);
        Assert.EndsWith("}\n", input);
        List<JsonObject> parts = Json.ReadObject(input).Object("message").Objects("content");
        JsonObject? source = parts[0].Object("source");
        Assert.Equal("base64", source.Text("type"));
        Assert.Equal("image/png", source.Text("media_type"));
        Assert.Equal(Convert.ToBase64String(data), source.Text("data"));
        Assert.Equal("What is this?", parts[1].Text("text"));
        Assert.Equal("Plain", ClaudeCodeAgent.MakeInput("Plain", []));

        ValueList<ChatItem> items = [new ChatItem(new ChatItemContent.Images(images))];
        Assert.Contains("login page.png", items.Transcript(maxCharacters: 500));
        Assert.Equal(items, SavedCopy.Of(items));
        storage.RemoveImages(items);
        Assert.False(File.Exists(path));
        Assert.Empty(storage.ReadImages(images));
    }

    [Fact]
    public void AddsPicturesToTheCommand()
    {
        var turn = new ChatTurn("x", CanEditFiles: true, Path.GetTempPath(), ModelId: null, SessionId: null)
        {
            ImagePaths = ["/a.png", "/b.png"]
        };
        Assert.Contains("--input-format", ClaudeCodeAgent.ChatArguments(turn));
        List<string> codex = CodexAgent.ChatArguments(turn);
        // The last picture must be followed by an option. Otherwise Codex takes the "-" at the end as a picture.
        Assert.Equal(["--image", "/a.png", "--image", "/b.png", "--json"], codex[2..7]);
    }
}

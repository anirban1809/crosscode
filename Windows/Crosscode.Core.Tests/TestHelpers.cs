using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Crosscode.Core.Tests;

/// <summary>One answer of a ScriptedAgent, and the files that it writes before it answers.</summary>
internal sealed record ScriptedAgentReply(string Answer)
{
    /// <summary>The content of each file, by its path in the agent's folder.</summary>
    public Dictionary<string, string> Files { get; init; } = [];
}

/// <summary>Stands in for a real agent: changes files and gives answers written in the test.</summary>
internal sealed class ScriptedAgent(params ScriptedAgentReply[] replies) : IAgent
{
    private readonly Queue<ScriptedAgentReply> replies = new(replies);

    /// <summary>What the agent was asked so far.</summary>
    public List<AgentTurn> Turns { get; } = [];

    public Task<AgentReply> Run(
        AgentTurn turn, Action<string> onActivity, CancellationToken cancellationToken = default)
    {
        Turns.Add(turn);
        if (replies.Count == 0)
        {
            throw new CrosscodeError("The script has no more replies");
        }
        ScriptedAgentReply reply = replies.Dequeue();
        foreach ((string path, string content) in reply.Files)
        {
            string file = Path.Combine(turn.Folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
        return Task.FromResult(new AgentReply(Encoding.UTF8.GetBytes(reply.Answer), "session-1"));
    }
}

/// <summary>A folder for the files of one test. It is deleted at the end of the test.</summary>
internal sealed class TestFolder : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"crosscode-test-{Guid.NewGuid()}");

    public TestFolder()
    {
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            PathTools.DeleteFolder(Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Windows can still be busy with a file. That does not make the test itself fail.
        }
    }
}

/// <summary>A temporary git project, plus a storage folder for Crosscode's own files.</summary>
internal sealed class TestProject : IDisposable
{
    private readonly TestFolder testFolder = new();

    public string Folder => testFolder.Path;
    public string ProjectPath { get; }
    public Storage Storage { get; }

    private TestProject()
    {
        ProjectPath = Path.Combine(Folder, "project");
        Storage = new Storage(Path.Combine(Folder, "home"));
    }

    public static async Task<TestProject> Make()
    {
        var project = new TestProject();
        Directory.CreateDirectory(project.ProjectPath);
        File.WriteAllText(Path.Combine(project.ProjectPath, "notes.txt"), "one\ntwo\nthree\n");
        var git = new Git(project.ProjectPath);
        await git.Run(["init", "--quiet", "--initial-branch", "main"]);
        await git.Run(["config", "user.name", "Test"]);
        await git.Run(["config", "user.email", "test@example.com"]);
        await git.Run(["config", "commit.gpgsign", "false"]);
        // Git for Windows would otherwise change the ends of the lines.
        await git.Run(["config", "core.autocrlf", "false"]);
        await git.Run(["add", "--all"]);
        await git.Run(["commit", "--quiet", "--message", "Start"]);
        return project;
    }

    /// <param name="check">Null means a check that always passes.</param>
    public async Task<CodingTask> MakeTask(string? check = null, ValueMap<string, string>? variables = null)
    {
        Workspace workspace = await Workspace.Create("Change the notes!", ProjectPath, Storage);
        return new CodingTask(
            "Change the notes", "Change the notes!", workspace.Folder, workspace.BranchName,
            new AgentChoice(HarnessKind.ClaudeCode), check ?? TestCommands.Succeed)
        {
            Variables = variables ?? ValueMap<string, string>.Empty
        };
    }

    public void Dispose() => testFolder.Dispose();
}

/// <summary>The kinds of pictures that TestPicture can make.</summary>
internal enum TestPictureKind
{
    Png,
    Jpeg,
    Gif,
    Webp,
    /// <summary>Agents can't read this kind.</summary>
    Tiff
}

/// <summary>
/// Makes picture files. The PNG ones are complete, and show a red rectangle.
/// The others only have the first part of a real file, which is all that the core reads.
/// </summary>
internal static class TestPicture
{
    public static byte[] Make(int width, int height, TestPictureKind kind = TestPictureKind.Png, int orientation = 1)
    {
        return kind switch
        {
            TestPictureKind.Png => MakePng(width, height),
            TestPictureKind.Jpeg => MakeJpeg(width, height, orientation),
            TestPictureKind.Gif => [.. "GIF89a"u8, .. SmallFirst(width), .. SmallFirst(height), 0, 0, 0],
            TestPictureKind.Webp => MakeWebp(width, height),
            TestPictureKind.Tiff => [.. "II"u8, 42, 0, .. SmallFirst(width), .. SmallFirst(height)],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private static byte[] SmallFirst(int number) => [(byte)number, (byte)(number >> 8)];
    private static byte[] LargeFirst(int number) => [(byte)(number >> 8), (byte)number];

    private static byte[] MakePng(int width, int height)
    {
        const byte bitsPerColor = 8;
        const byte redGreenBlue = 2;
        byte[] sizes = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(sizes, width);
        BinaryPrimitives.WriteInt32BigEndian(sizes.AsSpan(4), height);

        // Each row starts with one byte that says how it is stored. 0 means: as it is.
        byte[] row = new byte[1 + width * 3];
        for (int i = 1; i < row.Length; i += 3)
        {
            row[i] = 255;
        }
        using var pixels = new MemoryStream();
        using (var packer = new ZLibStream(pixels, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int i = 0; i < height; i++)
            {
                packer.Write(row);
            }
        }
        return
        [
            0x89, .. "PNG"u8, 0x0D, 0x0A, 0x1A, 0x0A,
            .. PngPart("IHDR", [.. sizes, bitsPerColor, redGreenBlue, 0, 0, 0]),
            .. PngPart("IDAT", pixels.ToArray()),
            .. PngPart("IEND", [])
        ];
    }

    private static byte[] PngPart(string name, byte[] content)
    {
        byte[] nameAndContent = [.. Encoding.ASCII.GetBytes(name), .. content];
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, content.Length);
        byte[] checksum = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, Checksum(nameAndContent));
        return [.. length, .. nameAndContent, .. checksum];
    }

    /// <summary>The checksum that the description of PNG asks for, called CRC-32.</summary>
    private static uint Checksum(byte[] data)
    {
        const uint divisor = 0xEDB88320;
        uint checksum = uint.MaxValue;
        foreach (byte value in data)
        {
            checksum ^= value;
            for (int i = 0; i < 8; i++)
            {
                bool isOdd = checksum % 2 == 1;
                checksum >>= 1;
                if (isOdd)
                {
                    checksum ^= divisor;
                }
            }
        }
        return ~checksum;
    }

    private static byte[] MakeJpeg(int width, int height, int orientation)
    {
        // The notes of a camera, with only one entry: how to turn the picture.
        byte[] notes =
        [
            .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, .. LargeFirst(orientation), 0, 0, 0, 0, 0, 0
        ];
        byte[] frame = [8, .. LargeFirst(height), .. LargeFirst(width), 1, 1, 0x11, 0];
        return
        [
            0xFF, 0xD8,
            0xFF, 0xE1, .. LargeFirst(notes.Length + 2), .. notes,
            0xFF, 0xC0, .. LargeFirst(frame.Length + 2), .. frame,
            0xFF, 0xD9
        ];
    }

    private static byte[] MakeWebp(int width, int height)
    {
        byte[] content = [0, 0, 0, 0, .. SmallFirst(width - 1), 0, .. SmallFirst(height - 1), 0];
        return [.. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8X"u8, (byte)content.Length, 0, 0, 0, .. content];
    }
}

/// <summary>
/// Stands in for the part of the app that changes pictures. It works out the right size,
/// and gives a red picture of that size.
/// </summary>
internal sealed class FakePictureConverter : IPictureConverter
{
    /// <summary>From this number on, a photo is stored on its side.</summary>
    private const int FirstSidewaysOrientation = 5;

    public ConvertedPicture? Convert(byte[] data, int maxSidePixels, ImageFileType fileType, double quality)
    {
        if (ReadSize(data) is not { } size)
        {
            return null;
        }
        double scale = Math.Min(1, (double)maxSidePixels / Math.Max(size.Width, size.Height));
        int width = (int)Math.Round(size.Width * scale);
        int height = (int)Math.Round(size.Height * scale);
        TestPictureKind kind = fileType == ImageFileType.Jpeg ? TestPictureKind.Jpeg : TestPictureKind.Png;
        return new ConvertedPicture(TestPicture.Make(width, height, kind), width, height);
    }

    /// <summary>The size of the upright picture. Null when this is not a picture.</summary>
    private static (int Width, int Height)? ReadSize(byte[] data)
    {
        if (data.AsSpan().StartsWith("II"u8))
        {
            return (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)),
                BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)));
        }
        if (PictureHeader.Read(data) is not { } header)
        {
            return null;
        }
        bool isSideways = header.Orientation >= FirstSidewaysOrientation;
        return isSideways ? (header.Height, header.Width) : (header.Width, header.Height);
    }
}

/// <summary>
/// Stands in for an agent program that reads and prints lines. The steps run in the shell of
/// the system: sh, or PowerShell on Windows.
/// </summary>
internal static class LineScript
{
    public static CommandRequest Request(string input, params string[] steps)
    {
        string script = string.Join("\n", steps);
        string folder = Path.GetTempPath();
        CommandRequest request = OperatingSystem.IsWindows()
            ? CommandShell.PowerShellRequest(script, folder)
            : new CommandRequest("/bin/sh", ["-c", script], folder);
        return request with { Input = input };
    }

    public static string ReadLine()
    {
        return OperatingSystem.IsWindows() ? "$line = [Console]::In.ReadLine()" : "read -r line";
    }

    /// <summary>The text can't have single quotes in it.</summary>
    public static string Print(string text)
    {
        return OperatingSystem.IsWindows() ? $"[Console]::Out.WriteLine('{text}')" : $"printf '%s\\n' '{text}'";
    }

    public static string PrintLineThatWasRead()
    {
        return OperatingSystem.IsWindows() ? "[Console]::Out.WriteLine($line)" : "printf '%s\\n' \"$line\"";
    }

    /// <summary>Only prints the text when the last line that was read has this word in it.</summary>
    public static string PrintWhenAsked(string word, string text)
    {
        return OperatingSystem.IsWindows()
            ? $"if ($line.Contains('{word}')) {{ {Print(text)} }}"
            : $"case \"$line\" in *{word}*) {Print(text)};; esac";
    }

    public static string WaitUntilInputCloses()
    {
        return OperatingSystem.IsWindows() ? "[Console]::In.ReadToEnd() | Out-Null" : "cat > /dev/null";
    }
}

/// <summary>Answers of agents that several tests use.</summary>
internal static class TestAnswers
{
    public const string TwoStepPlan =
        """{"title":"Change notes","steps":[{"title":"Edit two","goal":"Change line two"},{"title":"Add file","goal":"Add a file"}]}""";

    public const string ExplainedStep =
        """{"summary":"Changed line two.","explanations":[{"file":"notes.txt","line":2,"title":"New line two","why":"It was wrong.","notChosen":""}]}""";
}

/// <summary>Turns what a program printed into the entries of a conversation.</summary>
internal static class ChatReading
{
    public delegate void LineReader(string line, ReplyBuilder builder, Action<ChatEvent> onEvent);

    public static ValueList<ChatItem> ReadAll(LineReader reader, params string[] lines)
    {
        List<ChatEvent> events = [];
        var builder = new ReplyBuilder();
        foreach (string line in lines)
        {
            reader(line, builder, events.Add);
        }
        return ApplyAll([], events);
    }

    public static ValueList<ChatItem> ApplyAll(ValueList<ChatItem> items, IReadOnlyList<ChatEvent> events)
    {
        ValueList<ChatItem> result = items;
        bool isMessageOpen = false;
        foreach (ChatEvent chatEvent in events)
        {
            result = result.Apply(chatEvent, ref isMessageOpen);
        }
        return result;
    }
}

/// <summary>Saves a value as it is saved to disk, and reads it again.</summary>
internal static class SavedCopy
{
    public static T Of<T>(T value) => Read<T>(TextOf(value));

    public static string TextOf<T>(T value) => JsonSerializer.Serialize(value, Json.Options);

    public static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Json.Options)!;
}

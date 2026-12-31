using System.Text.Json;

namespace Crosscode.Core;

/// <summary>Saves sessions and projects to disk, and knows where Crosscode keeps its files.</summary>
public sealed partial record Storage(string Folder)
{
    /// <summary>Set CROSSCODE_HOME to keep test data away from real sessions.</summary>
    public static Storage Standard()
    {
        string? customFolder = Environment.GetEnvironmentVariable("CROSSCODE_HOME");
        if (!string.IsNullOrEmpty(customFolder))
        {
            return new Storage(Path.GetFullPath(customFolder));
        }
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new Storage(Path.Combine(appData, "Crosscode"));
    }

    public string WorktreesFolder => Path.Combine(Folder, "worktrees");

    /// <summary>Records of changes, for sessions that work in the project folder itself.</summary>
    public string ChangeRecordsFolder => Path.Combine(Folder, "change-records");

    private string LibraryFile => Path.Combine(Folder, "library.json");

    public void Save(Library library)
    {
        Directory.CreateDirectory(Folder);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(library, Json.Options);
        PathTools.WriteWholeFile(LibraryFile, data);
    }

    public Library Load()
    {
        if (!File.Exists(LibraryFile))
        {
            return new Library();
        }
        byte[] data = File.ReadAllBytes(LibraryFile);
        return JsonSerializer.Deserialize<Library>(data, Json.Options) ?? new Library();
    }
}

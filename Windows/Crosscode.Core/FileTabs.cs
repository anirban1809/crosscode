namespace Crosscode.Core;

/// <summary>The files that are open next to each other. One of them is on screen.</summary>
public sealed record FileTabs
{
    /// <summary>In the order that the user opened them.</summary>
    public ValueList<string> Paths { get; private init; } = [];

    /// <summary>Null only when no file is open.</summary>
    public string? SelectedPath { get; private init; }

    /// <summary>Goes to the tab of this file. Adds a tab when the file does not have one yet.</summary>
    public FileTabs Open(string path)
    {
        ValueList<string> newPaths = Paths.Contains(path) ? Paths : Paths.Adding(path);
        return this with { Paths = newPaths, SelectedPath = path };
    }

    /// <summary>After closing the tab on screen, the tab to its right is next, or else the one to its left.</summary>
    public FileTabs Close(string path)
    {
        int? index = Paths.IndexWhere(openPath => openPath == path);
        if (index is null)
        {
            return this;
        }
        ValueList<string> newPaths = Paths.RemovingAt(index.Value);
        if (path != SelectedPath)
        {
            return this with { Paths = newPaths };
        }
        if (newPaths.IsEmpty)
        {
            return new FileTabs();
        }
        int lastIndex = newPaths.Count - 1;
        return this with { Paths = newPaths, SelectedPath = newPaths[Math.Min(index.Value, lastIndex)] };
    }

    public FileTabs CloseOthers(string path)
    {
        return Paths.Contains(path) ? this with { Paths = [path], SelectedPath = path } : this;
    }

    /// <summary>After the last tab comes the first one again.</summary>
    public string? NextPath => PathAtDistance(1);

    /// <summary>Before the first tab comes the last one.</summary>
    public string? PreviousPath => PathAtDistance(-1);

    private string? PathAtDistance(int distance)
    {
        int? index = Paths.IndexWhere(path => path == SelectedPath);
        if (index is null)
        {
            return null;
        }
        // Adding the count keeps the number above zero when going left from the first tab.
        int newIndex = (index.Value + distance + Paths.Count) % Paths.Count;
        return Paths[newIndex];
    }

    /// <summary>True when another tab has a file with the same name, such as "index.ts" in two folders.</summary>
    public bool SharesItsName(string path)
    {
        string name = FileTree.NameOf(path);
        return Paths.Any(otherPath => otherPath != path && FileTree.NameOf(otherPath) == name);
    }
}

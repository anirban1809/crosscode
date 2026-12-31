namespace Crosscode;

/// <summary>
/// Keeps the terminals of all sessions. There is one for each folder, so sessions that
/// work in the same folder also share a terminal.
/// </summary>
public sealed class TerminalStore : Observable
{
    // Windows does not care about upper and lower case in the names of folders.
    private readonly Dictionary<string, TerminalSession> sessions = new(StringComparer.OrdinalIgnoreCase);

    public bool IsShown { get => Get(field); set => Set(ref field, value); }

    /// <summary>True until the terminal has taken the keyboard.</summary>
    public bool IsFocusRequested { get => Get(field); set => Set(ref field, value); }

    public TerminalPlace Place
    {
        get => Get(field);
        set
        {
            Set(ref field, value);
            if (SampleOutput is null)
            {
                AppSettings.TerminalPlace = value;
            }
        }
    } = AppSettings.TerminalPlace;

    /// <summary>Shown instead of a real shell in screenshots.</summary>
    public string? SampleOutput { get; set; }

    public void Show()
    {
        IsShown = true;
        IsFocusRequested = true;
    }

    public void ShowOrHide()
    {
        if (IsShown)
        {
            IsShown = false;
        }
        else
        {
            Show();
        }
    }

    public void Move(TerminalPlace newPlace)
    {
        Place = newPlace;
        Show();
    }

    /// <summary>The terminal of this folder. Its shell only starts once it is on screen.</summary>
    public TerminalSession Session(string folder, IReadOnlyDictionary<string, string> variables)
    {
        if (sessions.TryGetValue(folder, out TerminalSession? existingSession))
        {
            return existingSession;
        }
        var session = new TerminalSession(folder, variables, SampleOutput);
        sessions[folder] = session;
        return session;
    }

    public void Stop(string folder)
    {
        if (sessions.Remove(folder, out TerminalSession? session))
        {
            session.Stop();
        }
    }

    public void StopAll()
    {
        foreach (TerminalSession session in sessions.Values)
        {
            session.Stop();
        }
        sessions.Clear();
    }
}

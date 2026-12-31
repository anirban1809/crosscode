using System.ComponentModel;
using System.Diagnostics;

namespace Crosscode;

/// <summary>Keeps or discards what an agent changed, and shows files in File Explorer.</summary>
public sealed partial class AppModel
{
    // MARK: Keeping or discarding changes

    public void CommitChanges(Guid sessionId)
    {
        if (Session(sessionId) is not { Workspace: { } workspace } session)
        {
            return;
        }
        string activity = workspace.IsProjectFolder ? "Keeping the changes" : "Committing";
        Run(sessionId, activity, async cancellationToken =>
        {
            await Task.Run(
                () => new Worktree(workspace, Storage).CommitAll(session.Title, cancellationToken),
                CancellationToken.None);
            UpdateSession(sessionId, current => current with { HasChanges = false });
            string notice = workspace.IsProjectFolder
                ? "Changes kept."
                : $"Changes committed to {workspace.BranchName}.";
            Append(new ChatItemContent.Notice(notice), sessionId);
        });
    }

    public void DiscardChanges(Guid sessionId)
    {
        if (Session(sessionId)?.Workspace is not { } workspace)
        {
            return;
        }
        Run(sessionId, "Discarding", async cancellationToken =>
        {
            if (CurrentPlan(sessionId) is { CurrentStepIndex: { } stepIndex } plan)
            {
                CodingTask newPlan = await Task.Run(
                    () => engine.DiscardStep(plan, stepIndex, cancellationToken), CancellationToken.None);
                ReplacePlan(sessionId, newPlan);
            }
            else
            {
                await Task.Run(
                    () => new Worktree(workspace, Storage).Reset("HEAD", cancellationToken), CancellationToken.None);
            }
            UpdateSession(sessionId, session => session with { HasChanges = false });
            Append(new ChatItemContent.Notice("Changes discarded."), sessionId);
        }, recordsFiles: true);
    }

    // MARK: File Explorer

    public string StorageFolder => Storage.Folder;

    public void ShowStorageInExplorer()
    {
        try
        {
            // The folder does not exist until something is saved.
            Directory.CreateDirectory(Storage.Folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = error.Message;
            return;
        }
        OpenFolder(Storage.Folder);
    }

    /// <summary>Opens the folder where an agent works.</summary>
    public void ShowInExplorer(Workspace workspace) => OpenFolder(workspace.Folder);

    public void ShowInExplorer(CodeFile file)
    {
        if (Code.Place is { } place)
        {
            ShowInExplorer(FullPath(place.Folder.Folder, file.Path));
        }
    }

    /// <summary>Opens the folder of a file or folder, with that file or folder selected.</summary>
    public void ShowInExplorer(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!Path.Exists(fullPath))
        {
            // File Explorer would open the Documents folder instead.
            ErrorMessage = $"{fullPath} is not there any more.";
            return;
        }
        // File Explorer needs the quotes in exactly this place. A path on Windows never has a quote in it.
        StartFileExplorer(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{fullPath}\"" });
    }

    private void OpenFolder(string folder)
    {
        string fullPath = Path.GetFullPath(folder);
        if (!Directory.Exists(fullPath))
        {
            ErrorMessage = $"{fullPath} is not there any more.";
            return;
        }
        StartFileExplorer(new ProcessStartInfo("explorer.exe") { ArgumentList = { fullPath } });
    }

    private void StartFileExplorer(ProcessStartInfo start)
    {
        try
        {
            // Only this object is thrown away. The window of File Explorer stays open.
            using Process? explorer = Process.Start(start);
        }
        catch (Win32Exception error)
        {
            ErrorMessage = $"File Explorer could not be opened: {error.Message}";
        }
    }
}

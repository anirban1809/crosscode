namespace Crosscode;

/// <summary>Runs the work of each session, and makes sure that a session does one thing at a time.</summary>
public sealed partial class AppModel
{
    /// <summary>Stops the work of each busy session.</summary>
    private readonly Dictionary<Guid, CancellationTokenSource> runningWork = [];

    // MARK: Running work

    private void Append(ChatItemContent content, Guid sessionId)
    {
        UpdateSession(sessionId, session => session with
        {
            Items = session.Items.Adding(new ChatItem(content)),
            UpdatedAt = DateTimeOffset.Now
        });
    }

    /// <summary>Does nothing when the session is gone. This does not save anything to disk.</summary>
    private void UpdateSession(Guid sessionId, Func<ChatSession, ChatSession> change)
    {
        if (Library.Sessions.IndexWhere(session => session.Id == sessionId) is { } index)
        {
            Library = Library with { Sessions = Library.Sessions.Updating(index, change) };
        }
    }

    /// <summary>Shows what an agent reports. It can be called on any thread.</summary>
    private Action<string> ActivityHandlerFor(Guid sessionId)
    {
        return text => WindowThread.Post(() =>
        {
            // A late report must not make a finished session look busy.
            if (IsWorking(sessionId))
            {
                Activity[sessionId] = text;
            }
        });
    }

    /// <summary>Runs one piece of work for a session, and shows any error in its chat.</summary>
    /// <param name="sessionId">Nothing happens when this session is busy already.</param>
    /// <param name="firstActivity">What the session shows until the work reports something else.</param>
    /// <param name="work">Runs on the window's thread. The token is cancelled when the user presses Stop.</param>
    /// <param name="recordsFiles">True for work whose changes belong to the latest message.</param>
    private void Run(
        Guid sessionId, string firstActivity, Func<CancellationToken, Task> work, bool recordsFiles = false)
    {
        if (IsWorking(sessionId))
        {
            return;
        }
        ClearSuggestions(sessionId);
        // Newer work takes the place of a message that still waited.
        workWaitingForSignIn.Remove(sessionId);
        Activity[sessionId] = firstActivity;
        Save();

        var stopping = new CancellationTokenSource();
        runningWork[sessionId] = stopping;
        WindowThread.Start(() => DoWork(sessionId, firstActivity, work, recordsFiles, stopping.Token));
    }

    private async Task DoWork(
        Guid sessionId, string firstActivity, Func<CancellationToken, Task> work, bool recordsFiles,
        CancellationToken cancellationToken)
    {
        // The code that asked for this work finishes first, so the work sees everything that it changes.
        await Task.Yield();
        await fileReading;
        try
        {
            await work(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Append(new ChatItemContent.Notice("You stopped this."), sessionId);
            await FindUnfinishedChanges(sessionId);
        }
        catch (SignInNeededError error)
        {
            AskToSignIn(error, sessionId, firstActivity, work);
            await FindUnfinishedChanges(sessionId);
        }
        catch (Exception error)
        {
            // Whatever went wrong, the session must not look busy forever.
            Append(new ChatItemContent.Problem(error.Message), sessionId);
            await FindUnfinishedChanges(sessionId);
        }
        if (recordsFiles)
        {
            await RecordFilesAfterAnswer(sessionId);
        }
        UpdateSession(sessionId, session => session with { Items = session.Items.CloseOpenWork() });
        DenyAllRequests(sessionId);
        Activity[sessionId] = null;
        runningWork.Remove(sessionId);
        Save();
        ReloadFiles();
    }

    /// <summary>Shows a button to sign in, and keeps the work for afterwards.</summary>
    private void AskToSignIn(
        SignInNeededError error, Guid sessionId, string firstActivity, Func<CancellationToken, Task> work)
    {
        if (Session(sessionId) is not { } session)
        {
            return;
        }
        ValueList<ChatItem> items = session.Items.AddSignInNeeded(error, out Guid itemId);
        UpdateSession(sessionId, _ => session with { Items = items, UpdatedAt = DateTimeOffset.Now });
        workWaitingForSignIn[sessionId] = new WaitingWork(error.Harness, itemId, firstActivity, work);
    }

    /// <summary>
    /// An agent that stopped halfway may have changed files. The user must be able to see and discard those.
    /// </summary>
    private async Task FindUnfinishedChanges(Guid sessionId)
    {
        if (Session(sessionId)?.Workspace is not { } workspace)
        {
            return;
        }
        if (ReasonToWait(sessionId) is not null)
        {
            // The changes in the folder belong to another session.
            return;
        }
        try
        {
            // This work may be stopped already, and then git would not run. So this does not get its token.
            ValueList<FileDiff> changes = await ReadUncommittedDiff(workspace, CancellationToken.None);
            UpdateSession(sessionId, session => session with { HasChanges = !changes.IsEmpty });
        }
        catch (Exception)
        {
            // The user has already been told what went wrong, so a second error adds nothing.
        }
    }
}

namespace Crosscode;

/// <summary>Goes back to an earlier message, and keeps the records of the files that this needs.</summary>
public sealed partial class AppModel
{
    // MARK: Going back to an earlier message

    /// <summary>
    /// "Step by step" has a plan that depends on the commits of its steps, so it can't go back this way.
    /// </summary>
    public bool CanRewind(ChatSession session) => session.Mode != SessionMode.Steps && !IsWorking(session.Id);

    /// <summary>
    /// The files that would go back to how they were before this message.
    /// Throws an error that says why when the files can't go back.
    /// </summary>
    public async Task<ValueList<string>> FilesToRewind(
        Guid messageId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        if (Session(sessionId) is not { Workspace: { } workspace } session
            || session.FileRecords?.ContainsKey(messageId) != true)
        {
            throw new CrosscodeError("Crosscode has no record of the files from before this message.");
        }
        if (ReasonToWait(sessionId) is { } reason)
        {
            throw new CrosscodeError(reason);
        }
        // Git refuses to read the same folder twice at once.
        await fileReading;
        ValueList<FileRecord> records = session.FileRecordsStartingAt(messageId);
        return await Task.Run(
            () => new Worktree(workspace, Storage).FilesToRestore(records, cancellationToken), CancellationToken.None);
    }

    /// <summary>
    /// Takes a message and everything after it out of the chat, and puts the message back in the box.
    /// </summary>
    public void Rewind(Guid messageId, Guid sessionId, bool restoresFiles)
    {
        if (Session(sessionId) is not { } session || !CanRewind(session))
        {
            return;
        }
        if (!restoresFiles)
        {
            ClearSuggestions(sessionId);
            RewindChat(messageId, sessionId);
            Save();
            return;
        }
        if (session.Workspace is not { } workspace)
        {
            return;
        }
        // Another session may have started since the user was asked.
        if (ReasonToWait(sessionId) is { } reason)
        {
            ErrorMessage = reason;
            return;
        }
        // Edits that are still only in the editor must not overwrite the restored files later.
        Code.Save();
        Run(sessionId, "Rewinding", async cancellationToken =>
        {
            await RecordFilesBeforeChange(sessionId, workspace, cancellationToken);
            ValueList<FileRecord> records = session.FileRecordsStartingAt(messageId);
            await Task.Run(
                () => new Worktree(workspace, Storage).RestoreFiles(records, cancellationToken),
                CancellationToken.None);
            ValueList<FileDiff> changes = await ReadUncommittedDiff(workspace, cancellationToken);
            UpdateSession(sessionId, current => current with { HasChanges = !changes.IsEmpty });
            // Only now, so that the chat stays complete when the files could not go back.
            RewindChat(messageId, sessionId);
            ReloadCode();
        });
    }

    private void RewindChat(Guid messageId, Guid sessionId)
    {
        if (Session(sessionId)?.RewindTo(messageId) is not { } rewound)
        {
            return;
        }
        UpdateSession(sessionId, _ => rewound.Session with { UpdatedAt = DateTimeOffset.Now });
        RewoundMessage message = rewound.Message;
        // Text that the user already typed stays, below the old message.
        string typedText = Drafts[sessionId] ?? "";
        Drafts[sessionId] = typedText.Length == 0 ? message.Text : $"{message.Text}\n\n{typedText}";
        ValueList<DraftImage> images =
            Storage.ReadImages(message.Images).AddingAll(DraftImages[sessionId] ?? []);
        DraftImages[sessionId] = images.Take(DraftImage.MaxImagesPerMessage).ToValueList();
        Storage.RemoveImages(message.RemovedItems);
        Plugins.CloseInChat(message.RemovedItems);
        AttachedText[sessionId] = message.Quote;
        RewoundCode[sessionId] = message.Code;
        ClearSelectedText(sessionId);
        workWaitingForSignIn.Remove(sessionId);
        sentFiles.Remove(sessionId);
    }

    public void DetachRewoundCode(Guid sessionId) => RewoundCode[sessionId] = null;

    /// <summary>Lets the user go back to how the files were before this message.</summary>
    private async Task RecordFilesBeforeAnswer(
        Guid messageId, Guid sessionId, Workspace workspace, CancellationToken cancellationToken)
    {
        // After signing in, the same message is sent again. The first record is the right one.
        if (Session(sessionId)?.FileRecords?.ContainsKey(messageId) == true)
        {
            return;
        }
        string files;
        try
        {
            files = await Task.Run(
                () => new Worktree(workspace, Storage).RecordFiles($"{messageId}-before", cancellationToken),
                CancellationToken.None);
        }
        catch (CrosscodeError)
        {
            // The agent can answer without a record. Rewinding then only changes the chat.
            return;
        }
        SetFileRecord(new FileRecord(files), messageId, sessionId);
    }

    private async Task RecordFilesAfterAnswer(Guid sessionId)
    {
        if (Session(sessionId) is not { Workspace: { } workspace, FileRecords: { } records } session)
        {
            return;
        }
        ChatItem? message = session.Items.LastOrDefault(item => records.ContainsKey(item.Id));
        if (message is null)
        {
            return;
        }
        try
        {
            // This work may be stopped already, and then git would not run. So this does not get its token.
            string files = await Task.Run(
                () => new Worktree(workspace, Storage).RecordFiles($"{message.Id}-after"));
            SetFileRecord(records[message.Id] with { After = files }, message.Id, sessionId);
        }
        catch (Exception)
        {
            // Without this record, rewinding compares with the files as they are at that time.
        }
    }

    private void SetFileRecord(FileRecord record, Guid messageId, Guid sessionId)
    {
        UpdateSession(sessionId, session => session with
        {
            FileRecords = (session.FileRecords ?? ValueMap<Guid, FileRecord>.Empty).Setting(messageId, record)
        });
    }
}

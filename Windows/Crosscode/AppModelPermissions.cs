namespace Crosscode;

/// <summary>Asks the user when an agent needs permission.</summary>
public sealed partial class AppModel
{
    /// <summary>
    /// The agents that wait for an answer, by their session and the id of their request.
    /// Two agents can use the same id.
    /// </summary>
    private readonly Dictionary<(Guid SessionId, string RequestId), TaskCompletionSource<PermissionAnswer>>
        waitingAgents = [];

    // MARK: Asking for permission

    private TurnPermissions PermissionsFor(ChatSession session)
    {
        Guid sessionId = session.Id;
        return new TurnPermissions(
            session.PermissionMode ?? PermissionModes.Standard,
            (request, cancellationToken) => AskUser(request, sessionId, cancellationToken));
    }

    /// <summary>
    /// Shows the request above the message box, and waits until the user answers.
    /// Agents call this on any thread. The token is cancelled when the agent takes its request back.
    /// </summary>
    private async Task<PermissionAnswer> AskUser(
        PermissionRequest request, Guid sessionId, CancellationToken cancellationToken)
    {
        // The agent must not go on in the middle of the click that gives the answer.
        var waitingAgent =
            new TaskCompletionSource<PermissionAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        WindowThread.Post(() =>
        {
            // Nobody would answer a request that comes after the work has ended.
            if (cancellationToken.IsCancellationRequested || !IsWorking(sessionId))
            {
                waitingAgent.TrySetResult(PermissionAnswer.Deny);
                return;
            }
            waitingAgents[(sessionId, request.Id)] = waitingAgent;
            PermissionRequests[sessionId] = (PermissionRequests[sessionId] ?? []).Adding(request);
        });
        using CancellationTokenRegistration takingBack = cancellationToken.Register(
            () => WindowThread.Post(() => Answer(request, PermissionAnswer.Deny, sessionId)));
        return await waitingAgent.Task;
    }

    /// <summary>Does nothing when the request already has an answer.</summary>
    public void Answer(PermissionRequest request, PermissionAnswer answer, Guid sessionId)
    {
        bool isWaiting = waitingAgents.Remove(
            (sessionId, request.Id), out TaskCompletionSource<PermissionAnswer>? waitingAgent);
        if (!isWaiting)
        {
            return;
        }
        PermissionRequests[sessionId] = PermissionRequests[sessionId]?.RemovingWhere(other => other.Id == request.Id);
        if (request.Kind == PermissionRequestKind.Plan && answer == PermissionAnswer.Allow)
        {
            // The plan is done, so the next message is about the work itself.
            SetPermissionMode(PermissionMode.AcceptEdits, sessionId);
        }
        waitingAgent!.TrySetResult(answer);
    }

    private void DenyAllRequests(Guid sessionId)
    {
        foreach (PermissionRequest request in PermissionRequests[sessionId] ?? [])
        {
            Answer(request, PermissionAnswer.Deny, sessionId);
        }
        PermissionRequests[sessionId] = null;
    }

    /// <summary>What to show for a busy session. Null when it is not working.</summary>
    public string? VisibleActivityOf(Guid sessionId)
    {
        bool isWaitingForUser = PermissionRequests[sessionId] is { IsEmpty: false };
        if (IsWorking(sessionId) && isWaitingForUser)
        {
            return "Waiting for your permission";
        }
        return Activity[sessionId];
    }
}

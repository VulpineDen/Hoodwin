// Page readiness admits one local message while the existing operation gate still
// belongs exclusively to the service exchange. No second browser sender is started.
internal sealed partial class SetupController
{
    string? _handshakeContext;
    string? _sessionChatScope;
    bool _drainingQueued;
    string? _cancelledQueuedNotice;

    public string? InteractionChat => manageLifecycle ? _sessionChatScope ?? Settings.ConversationId : Settings.ConversationId;
    public string? HistoryChat => Settings.ConversationId ?? InteractionChat;
    public bool BackgroundHandshake => _handshakeContext != null && games?.Current?.ContextKey == _handshakeContext;
    public bool HasQueuedMessage => conversation?.Waiting != null;
    public bool CanQueueMessage => BackgroundHandshake && State == ConnectionState.Ready && _sessionAvailable &&
        !_resettingHistory && !_preparingExit && !_releasingBrowser && conversation?.HistoryBusy != true && Recovery?.NeedsRecovery != true;
    bool HandshakeReady => games?.Current is { } game && services?.NeedsGame(Settings.ConversationId, game) == false;
    public string WaitingText(ChatTurn turn) => turn.SubmissionError ?? "Waiting for " + (turn.AgentName ?? AgentName) + "…";

    async Task DrainQueuedAsync()
    {
        if (!manageLifecycle || _lifetime.IsCancellationRequested) return;
        await PollGameAsync();
        if (_reconnecting || Busy || _drainingQueued || conversation?.Waiting is not { } queued) return;
        if (queued.Turn.Complete || queued.Turn.Submitted)
        {
            conversation.RetireWaiting();
            Changed?.Invoke();
            return;
        }
        if (games?.Current?.ContextKey != queued.Context) return;
        if (!HandshakeReady || State != ConnectionState.Ready)
        {
            if (State is ConnectionState.ServiceError or ConnectionState.Error or ConnectionState.Unavailable or ConnectionState.SignInRequired)
            {
                conversation.SetWaitingError("Not sent. Connection setup failed. Reconnect before attaching again; your next draft is kept.");
                conversation.RefreshPresentation();
                Changed?.Invoke();
            }
            return;
        }
        _drainingQueued = true;
        conversation.BindWaiting(Settings.ConversationId!, AgentName);
        conversation.RefreshPresentation();
        try { await SendOrdinaryAsync(queued.Turn.Text, queued.Image, queued.Turn); }
        finally
        {
            // A persisted ordinary receipt now owns recovery. A pre-journal failure
            // keeps the local payload instead, without accepting a second message.
            bool keepUnsentImage = queued.Image != null && conversation.Pending is { MayHaveSent: false, ImageName: not null } unsent && unsent.Id == queued.Turn.Id;
            if (!keepUnsentImage && (conversation.Pending?.Id == queued.Turn.Id || queued.Turn.Submitted || queued.Turn.Complete)) conversation.RetireWaiting();
            else conversation.SetWaitingError("Not sent. " + Message);
            _drainingQueued = false;
            if (games?.Current?.ContextKey != queued.Context && conversation.Pending == null) CancelQueuedAtGameExit();
            conversation.RefreshPresentation();
            Changed?.Invoke();
        }
        await ContinueLifecycleAsync();
    }

    public async Task DiscardQueuedMessageAsync()
    {
        if (Busy || _drainingQueued || conversation?.Waiting is not { } queued) return;
        if (conversation.Pending?.Id == queued.Turn.Id && !await DiscardImageAsync()) return;
        await conversation.DiscardWaitingAsync();
        Changed?.Invoke();
    }

    void CancelQueuedAtGameExit()
    {
        if (_drainingQueued || conversation?.Waiting == null) return;
        _cancelledQueuedNotice = "The waiting message was not sent because the game ended.";
        // Never overwrite work typed after Send, or carry a game image into another
        // session. EndSessionAsync clears this unsent history row as before.
        conversation.CancelWaitingAtGameExit();
    }
}

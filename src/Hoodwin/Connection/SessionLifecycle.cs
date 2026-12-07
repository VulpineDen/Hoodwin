internal sealed partial class SetupController
{
    bool _releasingBrowser;
    bool _cleanupRequested;
    public bool SessionLifecycleEnabled => manageLifecycle;
    public bool CanDiscardIdleImage => manageLifecycle && !Busy && games?.Current == null && !GameplayNeedsRecovery && conversation?.Pending is { ImageName: not null, MayHaveSent: false };
    public event Action? SessionResourcesReleased;

    void ReleaseGameAttachment()
    {
        games?.Detach(notifyLegacy: false);
        _attachmentId = null;
        _gamePageReady = false;
        _gameError = null;
        _sessionChatScope = null;
        _cleanupRequested = false;
        SessionResourcesReleased?.Invoke();
    }

    async Task ResetGameSessionAsync(bool attachmentReleased = false)
    {
        _resettingHistory = true;
        try
        {
            if (!attachmentReleased) ReleaseGameAttachment();
            if (conversation != null) await conversation.EndSessionAsync();
            services?.Invalidate();
        }
        finally { _resettingHistory = false; }
    }

    internal Task CheckLostWindowAsync(GameProcess? lostTarget = null)
    {
        if (lostTarget != null && games?.Current?.ProcessKey != lostTarget.Key) return Task.CompletedTask;
        if (manageLifecycle) return PollGameAsync(detachCurrent: true);
        if (!_preparingExit && !_reconnecting) games?.Detach();
        return Task.CompletedTask;
    }

    async Task PollGameAsync(bool detachCurrent = false)
    {
        if (_preparingExit || _reconnecting) return;
        var ended = detachCurrent ? games?.Detach(notifyLegacy: false) : games?.Poll();
        if (ended == null || !manageLifecycle) return;
        _cleanupRequested = true;
        _attachmentId = null;
        _gameSetup?.Cancel();
        if (conversation?.Pending is { MayHaveSent: false }) _operation?.Cancel();
        CancelQueuedAtGameExit();
        _gamePageReady = false;
        _sessionChatScope = null;
        SessionResourcesReleased?.Invoke();
        await EndHistorySessionAsync();
        await ContinueLifecycleAsync();
    }

    async Task EndHistorySessionAsync()
    {
        if (conversation == null) return;
        try
        {
            await conversation.EndSessionAsync();
        }
        catch (Exception ex)
        {
            Set(ConnectionState.ServiceError, "History could not be saved. Open Preferences > Memory to retry. " + ex.Message);
        }
    }

    void LegacySessionDetached() => _ = EndHistorySessionAsync();

    async Task ContinueLifecycleAsync()
    {
        if (!manageLifecycle || _reconnecting || _preparingExit || _lifetime.IsCancellationRequested || games?.Current != null) return;
        if ((_operation != null && !_connecting) || _gameSetup != null || _drainingQueued || _resettingHistory || conversation?.HistoryBusy == true || !_cleanupRequested) return;
        if (conversation?.ArchiveNotice is { } notice) { Set(ConnectionState.ServiceError, notice); return; }
        if (conversation?.Pending != null)
        {
            if (_operation == null) ConnectionFailed(ConnectionState.ServiceError, "The game ended with an interrupted operation. Press FOX IT!.");
            return;
        }
        _cleanupRequested = false;
        try { await ReleaseGameplayAsync(); }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, "Gameplay browser release failed. " + ex.Message); return; }
        if (HandshakeReady && !_connecting)
            Set(ConnectionState.Idle, _cancelledQueuedNotice ?? "");
    }

    public async Task DiscardIdleImageAsync()
    {
        if (!CanDiscardIdleImage || !await DiscardImageAsync()) return;
        SessionResourcesReleased?.Invoke();
        _cleanupRequested = true;
        await ContinueLifecycleAsync();
    }

    async Task ReleaseConnectionIfIdleAsync()
    {
        if (provider.RetainsConnectionForGameplay && _connectionActive) return;
        if (!manageLifecycle || !_browserTouched || services?.Pending != null ||
            (Settings.ConversationTitlePending && services?.IsVerified(Settings.ConversationId) == true) ||
            State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown) return;
        _releasingBrowser = true;
        try
        {
            await Connection.ReleaseAsync(_lifetime.Token);
            _initialized = false;
            _browserTouched = false;
            _sessionAvailable = false;
            UpdateChats([]);
        }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, "Browser release needs attention. " + ex.Message); }
        finally { _releasingBrowser = false; Changed?.Invoke(); }
    }
}

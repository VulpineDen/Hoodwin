internal sealed partial class SetupController
{
    (ConnectionState State, string Message)? _beforePicker;
    bool PickerOpen => _beforePicker.HasValue;
    bool _releasingBrowser;
    bool _cleanupRequested;
    GameSession? _unsavedEnd;
    public bool SessionLifecycleEnabled => manageLifecycle;
    public bool CanDiscardIdleImage => manageLifecycle && !Busy && games?.Current == null && Recovery?.NeedsRecovery != true && conversation?.Pending is { ImageName: not null, MayHaveSent: false };
    public bool CanOpenChatPicker => !Busy && games?.Current == null && !HasUnresolvedWork;
    bool CanUsePicker => PickerOpen && CanOpenChatPicker;
    public event Action? SessionResourcesReleased;

    public async Task OpenChatPickerAsync()
    {
        if (!CanOpenChatPicker) return;
        _beforePicker ??= (State, Message);
        await CheckAsync(null);
    }
    public async Task CloseChatPickerAsync()
    {
        if (_beforePicker is not { } previous) return;
        Cancel();
        while (_operation != null) await Task.Delay(OperationDrainPollIntervalMs);
        _beforePicker = null;
        if (State == ConnectionState.ChooseChat) Set(previous.State, previous.Message);
        await ReleaseIdleAsync();
    }

    async Task ResetGameSessionAsync()
    {
        _resettingHistory = true;
        try
        {
            games?.Detach(notifyLegacy: false);
            if (conversation != null) await conversation.EndSessionAsync();
            SessionResourcesReleased?.Invoke();
            _handshakeContext = null;
            _sessionChatScope = null;
            _cleanupRequested = false;
            _unsavedEnd = null;
            _beforePicker = null;
            services?.Invalidate();
            services?.RefreshGameIdentity();
        }
        finally { _resettingHistory = false; }
    }

    internal Task CheckLostWindowAsync()
    {
        if (manageLifecycle) return PollGameAsync();
        if (!_preparingExit && !_reconnecting) games?.Detach();
        return Task.CompletedTask;
    }

    async Task PollGameAsync()
    {
        if (_preparingExit || _reconnecting) return;
        if (games?.Poll() is not { } ended || !manageLifecycle) return;
        _cleanupRequested = true;
        CancelQueuedAtGameExit();
        _handshakeContext = null;
        _sessionChatScope = null;
        try
        {
            services?.QueueEnd(ended, Settings.ConversationId);
        }
        catch (Exception ex)
        {
            _unsavedEnd = ended;
            Set(ConnectionState.ServiceError, "The session-end report could not be saved. Retry before attaching again. " + ex.Message);
        }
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
            Set(ConnectionState.ServiceError, "History could not be saved. Open Settings > Memory to retry. " + ex.Message);
        }
    }

    void LegacySessionDetached() => _ = EndHistorySessionAsync();

    async Task ContinueLifecycleAsync()
    {
        if (!manageLifecycle || _reconnecting || Busy || _lifetime.IsCancellationRequested || PickerOpen || games?.Current != null) return;
        if (conversation?.ArchiveNotice is { } notice) { Set(ConnectionState.ServiceError, notice); return; }
        if (_cleanupRequested)
        {
            _cleanupRequested = false;
            try
            {
                if (_unsavedEnd is { } ended) { services?.QueueEnd(ended, Settings.ConversationId); _unsavedEnd = null; }
                // Failed/uncertain ordinary requests require explicit recovery, never
                // an automatic second Send. Their browser and receipt stay resident.
                if (conversation?.Pending != null || services?.Pending != null)
                {
                    Set(ConnectionState.ServiceError, "The game ended with an interrupted operation. Use Reconnect; the previous response will not be read or resent."); return;
                }
                if (services?.HasEndings == true) await CheckAsync(Settings.SelectedChat, allowExchange: true);
            }
            catch (Exception ex) { Set(ConnectionState.ServiceError, "Session cleanup needs attention. " + ex.Message); return; }
        }
        await ReleaseIdleAsync();
    }

    public async Task DiscardIdleImageAsync()
    {
        if (!CanDiscardIdleImage || !await DiscardImageAsync()) return;
        SessionResourcesReleased?.Invoke();
        _cleanupRequested = true;
        await ContinueLifecycleAsync();
    }

    async Task ReleaseIdleAsync()
    {
        if (!manageLifecycle || Busy || PickerOpen || games?.Current != null || HasUnresolvedWork ||
            conversation?.ArchiveNotice != null) return;
        if (State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown) return;
        bool ready = State is ConnectionState.Connected or ConnectionState.Ready or ConnectionState.Idle;
        if ((_initialized || _browserTouched) && browser is IIdleBrowser idle)
        {
            _releasingBrowser = true; Changed?.Invoke();
            try
            {
                using var token = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                const int IdleBrowserReleaseTimeoutSeconds = 25;
                token.CancelAfter(TimeSpan.FromSeconds(IdleBrowserReleaseTimeoutSeconds));
                await idle.ReleaseAsync(token.Token);
                _initialized = false; _browserTouched = false; _sessionAvailable = false; services?.Invalidate(); UpdateChats([]);
            }
            catch (Exception ex) { _initialized = false; _sessionAvailable = false; Set(ConnectionState.Error, "Browser release needs attention. Retry from Settings. " + ex.Message); return; }
            finally { _releasingBrowser = false; Changed?.Invoke(); }
        }
        if (ready) Set(ConnectionState.Idle, (Settings.NewChatPending ? "New chat selected. Attach to a game to create it. Browser released." : "Ready for attachment. Browser released until needed.") + (_cancelledQueuedNotice == null ? "" : " " + _cancelledQueuedNotice));
    }
}

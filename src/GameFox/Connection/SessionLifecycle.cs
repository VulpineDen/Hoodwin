internal sealed partial class SetupController
{
    (ConnectionState State, string Message)? _beforePicker;
    CancellationTokenSource? _pickerOperation;
    bool PickerOpen => _beforePicker.HasValue;
    bool _releasingBrowser;
    bool _cleanupRequested;
    public bool SessionLifecycleEnabled => manageLifecycle;
    public bool CanDiscardIdleImage => manageLifecycle && !Busy && games?.Current == null && !GameplayNeedsRecovery && conversation?.Pending is { ImageName: not null, MayHaveSent: false };
    bool OnlyWaitingForUnavailableChat => (State == ConnectionState.Unavailable || _beforePicker?.State == ConnectionState.Unavailable) &&
        conversation?.Waiting != null && conversation.Pending == null && services?.Pending == null && services?.HasEndings != true;
    public bool CanOpenChatPicker => _connectionCommandsReady && !_reconnecting && !_preparingExit && !_resettingHistory &&
        (!_recoveryStopPending && (!HasUnresolvedWork || _connecting || OnlyWaitingForUnavailableChat)) && (!Busy || _connecting || PickerOpen);
    public event Action? SessionResourcesReleased;

    public async Task OpenChatPickerAsync()
    {
        if (!CanOpenChatPicker) return;
        _beforePicker ??= (State, Message);
        if (_connecting || _gameSetup != null || _operation != null) { Changed?.Invoke(); return; }
        await CheckAsync(null);
    }

    Task SelectForConnectionAsync(string input)
    {
        var id = GameFoxSettings.ParseConversation(input);
        if (id != null) return ReplaceSelectionAsync(new(id, Chats.FirstOrDefault(c => c.Id == id)?.Title ?? id));
        Set(ConnectionState.Error, "Enter an ordinary ChatGPT conversation URL or ID.");
        return Task.CompletedTask;
    }

    async Task ReplaceSelectionAsync(ChatSelection selection)
    {
        if (!CanOpenChatPicker) return;
        if (selection.Id != null && Settings.ConversationId == selection.Id && HandshakeReady)
        {
            await CloseChatPickerAsync();
            return;
        }
        _beforePicker = null;
        await RestartConnectionAsync(selection);
    }

    public async Task CloseChatPickerAsync()
    {
        if (_beforePicker is not { } previous) return;
        _beforePicker = null;
        if (_connecting || _reconnecting) return;
        bool interruptedPicker = _pickerOperation != null;
        _pickerOperation?.Cancel();
        while (_pickerOperation != null) await Task.Delay(OperationDrainPollIntervalMs);
        if (interruptedPicker || State == ConnectionState.ChooseChat)
        {
            if (_gamePageReady) Set(ConnectionState.Ready, "Ready. The gameplay chat is available.");
            else if (HandshakeReady) Set(ConnectionState.Idle, "Connected. Ready for attachment.");
            else Set(previous.State, previous.Message);
        }
        await ReleaseConnectionIfIdleAsync();
    }

    async Task ResetGameSessionAsync()
    {
        _resettingHistory = true;
        try
        {
            games?.Detach(notifyLegacy: false);
            if (conversation != null) await conversation.EndSessionAsync();
            SessionResourcesReleased?.Invoke();
            _attachmentId = null;
            _gamePageReady = false;
            _gameError = null;
            _sessionChatScope = null;
            _cleanupRequested = false;
            _beforePicker = null;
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
            Set(ConnectionState.ServiceError, "History could not be saved. Open Settings > Memory to retry. " + ex.Message);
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
            if (_operation == null) ConnectionFailed(ConnectionState.ServiceError, "The game ended with an interrupted operation. Use Connect.");
            return;
        }
        _cleanupRequested = false;
        try { await ReleaseGameplayAsync(); }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, "Gameplay browser release failed. " + ex.Message); return; }
        if (HandshakeReady && !_connecting && !PickerOpen)
            Set(ConnectionState.Idle, _cancelledQueuedNotice ?? "Connected. Ready for attachment.");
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
        if (!manageLifecycle || !_browserTouched || PickerOpen || services?.Pending != null ||
            (Settings.ConversationTitlePending && services?.IsVerified(Settings.ConversationId) == true) ||
            State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown) return;
        _releasingBrowser = true;
        try
        {
            if (browser is IIdleBrowser idle) await idle.ReleaseAsync(_lifetime.Token);
            _initialized = false;
            _browserTouched = false;
            _sessionAvailable = false;
            UpdateChats([]);
        }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, "Browser release needs attention. " + ex.Message); }
        finally { _releasingBrowser = false; Changed?.Invoke(); }
    }
}

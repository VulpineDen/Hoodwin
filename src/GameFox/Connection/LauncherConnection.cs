internal sealed partial class SetupController
{
    sealed class ManualAttempt(bool create)
    {
        public readonly bool Create = create;
        public bool Cancelled;
        public bool InCreation;
        public string? CreatedId;
    }

    ManualAttempt? _attempt;
    bool AttemptCancelled => _attempt?.Cancelled == true;
    internal bool ConnectingFromLauncher => _attempt != null;
    internal bool CancellingConnection => AttemptCancelled;
    internal bool LauncherConnected => HandshakeReady;
    internal bool LauncherAvailable => _settingsLoaded && CanReconnect && !_resettingHistory;
    internal bool SigningIn { get; private set; }
    internal bool CanEditDestination => LauncherAvailable && _attempt == null && !SigningIn && !_connectionActive;
    internal void SetConnectOnStartup(bool enabled) => ApplySettings(Settings with { ConnectOnStartup = enabled });

    internal void CancelConnectionAttempt()
    {
        if (_attempt is not { Cancelled: false } attempt) return;
        attempt.Cancelled = true;
        // After the introduction can have reached ChatGPT, its receipt is the only
        // reliable way to recover the new chat. Let that one request settle.
        bool awaitingCreation = attempt.InCreation && (provider is not ChatGptProvider ||
            services?.Pending is { Kind: "introduction", MayHaveSent: true });
        if (_connecting && !awaitingCreation) Cancel();
        Changed?.Invoke();
    }

    internal async Task<(string? CreatedId, string? Notice)> ConnectFromLauncherAsync(bool create, string input)
    {
        if (!CanOpenChatPicker || !CanEditDestination || !PickerReady || _pickerProvider == null) return default;
        var id = create ? null : ParsePickerInput(input);
        if (!create && id == null) return default;
        var row = PickerChats.FirstOrDefault(c => c.Id == id);
        var scope = PickerScope;
        var directory = row?.WorkingDirectory;
        if (create && _pickerProvider is CodexProvider local) directory = local.EnsureDefaultWorkingDirectory();
        var savedTitle = Settings.Scope == scope && Settings.ConversationId == id ? Settings.ConversationTitle : null;
        var selection = new ChatSelection(id, create ? "New chat" : row?.Title ?? savedTitle ?? id, scope, directory,
            PickerChoice(id), BackingSessionId: row?.BackingSessionId);
        var previous = Settings.SelectedChat;
        var attempt = _attempt = new(create);
        try
        {
            await RestartConnectionAsync(selection);
            if (attempt.Cancelled && !_preparingExit && !_lifetime.IsCancellationRequested)
                return (attempt.CreatedId, await FinishCancellationAsync(attempt, previous));
            if (create && attempt.CreatedId == null && ConnectionNeedsAttention && previous is { Id: not null } &&
                previous.Scope == Settings.Scope && Settings.NewChatPending)
                SaveSelection(previous);
            return (attempt.CreatedId, LauncherConnected ? null : Message);
        }
        finally
        {
            _attempt = null;
            Changed?.Invoke();
        }
    }

    async Task<string?> FinishCancellationAsync(ManualAttempt attempt, ChatSelection? previous)
    {
        string? error = ConnectionNeedsAttention && !_cancelledByUser ? Message : null;
        if (attempt.Create && attempt.CreatedId == null && services?.Pending is { Kind: "introduction", MayHaveSent: true } pending)
        {
            error = UnconfirmedCreationMessage(pending);
        }
        if (State != ConnectionState.Disconnected) await RestartConnectionAsync(disconnect: true);
        if (State != ConnectionState.Disconnected) return Message;
        if (attempt.Create && attempt.CreatedId == null && Settings.ConversationId == null)
        {
            if (previous is { Id: not null })
            {
                SaveSelection(previous);
                ActivateScope(Settings.Scope);
            }
            else ApplySettings(Settings with { NewChatPending = false, ConversationTitle = null, ConversationTitlePending = false });
        }
        Set(ConnectionState.Disconnected, error ?? (attempt.CreatedId != null ? "Chat created. Disconnected." : "Connection cancelled. Disconnected."));
        return error;
    }

    static string UnconfirmedCreationMessage(ServiceRequest request)
    {
        const string message = "Chat creation could not be confirmed. The request was not repeated.";
        return request.ConversationId == null ? message : message + " Conversation ID: " + request.ConversationId + ".";
    }
}

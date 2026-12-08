internal sealed partial class SetupController
{
    sealed class LauncherAttempt(bool create)
    {
        public readonly bool Create = create;
        public bool Cancelled;
        public bool AnnouncedReadiness;
        public bool Verified;
        public bool InCreation;
        public string? CreatedId;
    }

    LauncherAttempt? _attempt;
    bool AttemptCancelled => _attempt?.Cancelled == true;
    internal bool ConnectingFromLauncher => _attempt != null;
    internal bool CancellingConnection => AttemptCancelled;
    internal bool LauncherConnected => HandshakeReady;
    internal bool LauncherAvailable => _settingsLoaded && CanReconnect && !_resettingHistory;
    internal bool SigningIn { get; private set; }
    internal bool CanEditDestination => LauncherAvailable && _attempt == null && !SigningIn && !SigningOut && !_connectionActive;
    // A partial recovery journal write blocks a new exchange. Browsing an
    // account after sign-out only reads metadata and can proceed independently.
    internal bool CanConfirmLauncherChoice => CanEditDestination && !_recoveryStopPending;
    internal void SetConnectOnStartup(bool enabled) => ApplySettings(Settings with { ConnectOnStartup = enabled });
    internal void SetMinimizeToTrayWhenReady(bool enabled) => ApplySettings(Settings with { MinimizeToTrayWhenReady = enabled });
    internal bool EndingApplication => _preparingExit || _lifetime.IsCancellationRequested;
    internal event Action? ReadyForAttachment;

    void AnnounceHandshakeStart()
    {
        if (_attempt is not { Cancelled: false, AnnouncedReadiness: false } attempt ||
            !_connecting || !_connectionActive || _reconnecting || EndingApplication ||
            _accessibleChat == null || _accessibleChat != Settings.ConversationId) return;
        attempt.AnnouncedReadiness = true;
        ReadyForAttachment?.Invoke();
    }

    internal ITransportProvider LauncherStartProvider => Providers.FirstOrDefault(p => p.DefaultScope.ProviderId == Settings.LastLauncherProvider)
        ?? provider;

    internal void RememberLauncherProvider(string providerId)
    {
        if (Settings.LastLauncherProvider != providerId) Settings = store.Save(Settings with { LastLauncherProvider = providerId });
    }

    internal void RememberLauncherChoice(ProviderDraft choice)
    {
        var previous = Settings.LauncherChoices.GetValueOrDefault(choice.Scope.ProviderId);
        if (choice == previous) return;
        var next = Settings.WithLauncherChoice(choice);
        // The creation toggle and its one-use folder live only for this process.
        Settings = previous != null && choice with { NewChat = previous.NewChat, Folder = previous.Folder } == previous
            ? next : store.Save(next);
    }

    internal void CancelConnectionAttempt()
    {
        if (_attempt is not { Cancelled: false } attempt) return;
        attempt.Cancelled = true;
        // After the introduction can have reached ChatGPT, its receipt is the only
        // reliable way to recover the new chat. Let that one request settle.
        bool awaitingCreation = attempt.InCreation && (provider switch
        {
            OpenClawProvider claw => claw.Channel.CreationDispatched,
            ChatGptProvider => services?.Pending is { Kind: "introduction", MayHaveSent: true },
            _ => true
        });
        if (_connecting && !awaitingCreation) Cancel();
        Changed?.Invoke();
    }

    internal async Task<(string? CreatedId, UiMessage? Notice)> ConnectFromLauncherAsync(bool create, string input,
        CodexModelChoice? modelChoice = null, string? newFolder = null, string? gatewayEffort = null)
    {
        if (!CanOpenChatPicker || !CanConfirmLauncherChoice || !PickerReady || _pickerProvider == null) return default;
        var id = create ? null : ParsePickerInput(input);
        if (!create && id == null) return default;
        var row = PickerChats.FirstOrDefault(c => c.Id == id);
        var scope = PickerScope;
        var directory = row?.WorkingDirectory;
        if (PickerClaw is { } claw)
        {
            if (!claw.CanSend) return (null, UiMessage.Resource("ReadOnlyClaw"));
            if (create && !claw.CanCreate) return (null, UiMessage.Resource("NoClawCreate"));
            var reasoning = create ? claw.AgentReasoning : row?.OpenClawReasoning;
            if (gatewayEffort != null && ((!create && !claw.CanEdit) || reasoning?.Allows(gatewayEffort) != true))
                return (null, UiMessage.Resource("SelectedLevelUnavailable"));
        }
        bool recover = id != null && id == PickerProvisionalId;
        if (_pickerProvider is CodexProvider local)
        {
            if (create) directory = newFolder ?? local.EnsureDefaultWorkingDirectory();
            if (!recover && modelChoice != null && (PickerModelChannel?.FindModel(modelChoice.Model) is not { } model ||
                modelChoice.Effort != null && !model.Efforts.Contains(modelChoice.Effort)))
                return (null, UiMessage.Resource("ChooseModel"));
        }
        var savedTitle = Settings.Scope == scope && Settings.ConversationId == id ? Settings.ConversationTitle : null;
        var selection = new ChatSelection(id, create ? "New chat" : row?.Title ?? savedTitle ?? id, scope, directory,
            modelChoice ?? PickerChoice(id), _pickerProvider is HermesProvider or OpenClawProvider ? gatewayEffort : null, row?.BackingSessionId);
        var previous = Settings.SelectedChat;
        var attempt = _attempt = new(create);
        try
        {
            // A replacement clears the provisional ID. Recovery must reopen that ID first.
            await RestartConnectionAsync(recover ? null : selection);
            if (attempt.Verified) return (attempt.CreatedId, null);
            if (attempt.Cancelled && !_preparingExit && !_lifetime.IsCancellationRequested)
                return (attempt.CreatedId, await FinishCancellationAsync(attempt, previous));
            if (create && attempt.CreatedId == null && ConnectionNeedsAttention && previous is { Id: not null } &&
                previous.Scope == Settings.Scope && Settings.NewChatPending && Settings.ProvisionalCodexThread == null)
                SaveSelection(previous);
            return (attempt.CreatedId ?? (recover ? Settings.ConversationId : null), LauncherConnected ? (UiMessage?)null : CurrentMessage);
        }
        finally
        {
            if (_attempt == attempt)
            {
                _attempt = null;
                Changed?.Invoke();
            }
        }
    }

    async Task<UiMessage?> FinishCancellationAsync(LauncherAttempt attempt, ChatSelection? previous)
    {
        UiMessage? error = ConnectionNeedsAttention && !_cancelledByUser ? CurrentMessage : (UiMessage?)null;
        if (attempt.Create && attempt.CreatedId == null && Settings.ProvisionalCodexThread == null &&
            services?.Pending is { Kind: "introduction", MayHaveSent: true } pending)
        {
            error = UnconfirmedCreationMessage(pending);
        }
        if (State != ConnectionState.Disconnected) await RestartConnectionAsync(disconnect: true);
        if (State != ConnectionState.Disconnected) return CurrentMessage;
        if (attempt.Create && attempt.CreatedId == null && Settings.ConversationId == null && Settings.ProvisionalCodexThread == null)
        {
            if (previous is { Id: not null })
            {
                SaveSelection(previous);
                ActivateScope(Settings.Scope);
            }
            else ApplySettings(Settings with { NewChatPending = false, ConversationTitle = null, ConversationTitlePending = false });
        }
        Set(ConnectionState.Disconnected, error ?? (attempt.CreatedId != null ? UiMessage.Resource("ChatCreatedState") : UiMessage.Resource("ConnectionCancelled")));
        return error;
    }

    static UiMessage UnconfirmedCreationMessage(ServiceRequest request)
    {
        var message = UiMessage.Resource("CreationUnconfirmed");
        return request.ConversationId == null ? message : UiMessage.Resource("MessageDetail", message, UiMessage.Resource("ConversationIdNotice", request.ConversationId));
    }
}

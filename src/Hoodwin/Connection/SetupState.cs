using System.Collections.ObjectModel;
using System.Text.Json;

internal enum ConnectionState { Starting, Checking, SignInRequired, SessionUnknown, ChooseChat, Connected, CheckingExchange, Ready, ServiceError, Unavailable, Error, Idle, Disconnected }

internal sealed partial class SetupController(ProviderCatalog providers, SettingsStore store,
    ServiceCoordinator? services = null, GameSessions? games = null, UserConversation? conversation = null, bool manageLifecycle = false,
    TimeSpan? handshakeTimeout = null, StartupTiming? startupTiming = null, HoodwinProfile? profile = null) : IDisposable
{
    const int OperationDrainTimeoutMs = 10_000;
    const int OperationDrainPollIntervalMs = 20;
    internal StartupTiming Timing { get; } = startupTiming ?? new();
    internal string DataDirectory => store.DataDirectory;
    internal string DiagnosticsDirectory => profile?.Diagnostics ?? store.DataDirectory;
    string RecoveryDirectory => profile?.Recovery ?? store.DataDirectory;
    readonly CancellationTokenSource _lifetime = new();
    CancellationTokenSource? _operation;
    enum MessageOperation { None, Send, DiscardImage }
    MessageOperation _messageOperation;
    bool _initialized;
    bool _browserTouched;
    bool _sessionAvailable;
    bool _cancelledByUser;
    ITransportProvider provider = providers.Providers[0];
    IDestinationChannel Connection => provider.Connection;
    public IReadOnlyList<ITransportProvider> Providers => providers.Providers;
    public string ProviderName => provider.DisplayName;

    void ActivateScope(ProviderScope scope)
    {
        var next = providers.Resolve(scope);
        if (_transportSubscribed)
        {
            Connection.Failed -= BrowserFailed;
            if (provider.Gameplay != Connection) provider.Gameplay.Failed -= GameplayFailed;
        }
        provider = next;
        Connection.Failed += BrowserFailed;
        if (provider.Gameplay != Connection) provider.Gameplay.Failed += GameplayFailed;
        _transportSubscribed = true;
        if (services != null) services.Scope = scope;
        if (conversation != null) conversation.Scope = scope;
    }
    bool _transportSubscribed;
    TaskCompletionSource? _resetFinished;
    bool _reconnecting => _resetFinished != null;
    bool _connectionActive;
    bool _disconnectRequested;
    bool _resettingHistory;
    bool _preparingExit;
    bool _settingsLoaded;
    internal bool SettingsLoaded => _settingsLoaded;
    bool _connectionCommandsReady;
    bool _waitingForGameJournal;
    public HoodwinSettings Settings { get; private set; } = new();
    public ConnectionState State { get; private set; } = ConnectionState.Starting;
    UiMessage statusMessage = UiMessage.Resource("Starting");
    internal UiMessage CurrentMessage => SigningOut ? UiMessage.Resource("SigningOut") : statusMessage;
    public string Message => CurrentMessage.ToString();
    UiMessage? _settingsProgress;
    public bool ConnectionNeedsAttention => !SigningOut && State is (ConnectionState.SignInRequired or ConnectionState.SessionUnknown
        or ConnectionState.Error or ConnectionState.Unavailable or ConnectionState.ServiceError);
    public string SettingsStatus => SettingsNotice.ToString();
    internal UiMessage SettingsNotice
    {
        get
        {
            if (_messageOperation == MessageOperation.Send && !_reconnecting && !_preparingExit &&
                !ConnectionNeedsAttention && conversation?.Pending is { } request)
            {
                if (_operation?.IsCancellationRequested == true) return UiMessage.Resource("CancelOperation");
                if (request.MessageId == null) return UiMessage.Resource("Sending");
                var turn = conversation.History.LastOrDefault(t => t.Id == request.Id);
                return turn != null && (turn.Response.Length > 0 || turn.ResponseImages.Length > 0)
                    ? UiMessage.Resource("Receiving") : UiMessage.Resource("WaitingResponse");
            }
            if (Message.Length > 0) return CurrentMessage;
            if (_settingsProgress is { } progress) return progress;
            if (conversation?.Waiting?.Turn is { Submitted: false, Complete: false }) return UiMessage.Resource("Queued");
            if (HandshakeReady)
                return games?.Current is { } game ? UiMessage.Resource("ConnectedGame", game.Name) : UiMessage.Resource("ReadyAttach");
            return Settings.HasSelection ? UiMessage.Resource("ChatSelected") : UiMessage.Resource("SelectChat");
        }
    }
    public bool CanCancelMessageOperation => CanReconnect && _operation is { IsCancellationRequested: false } &&
        conversation?.Pending != null && (_messageOperation == MessageOperation.DiscardImage ||
        _messageOperation == MessageOperation.Send && !ConnectionNeedsAttention);
    public ReadOnlyCollection<ChatChoice> Chats { get; private set; } = Array.AsReadOnly(Array.Empty<ChatChoice>());
    bool HasActiveWork => _releasingGame || _gameSetup != null || _connecting || _operation != null || _resettingHistory || _releasingBrowser || conversation?.HistoryBusy == true;
    public bool Busy => HasActiveWork || _preparingExit;
    public bool CanSignIn => _initialized && !Busy && !_sessionAvailable &&
        (State == ConnectionState.SignInRequired || !HermesSelected && provider is not OpenClawProvider && State is ConnectionState.SessionUnknown or ConnectionState.Error);
    public bool CanSelectChat => PickerOpen ? PickerReady && CanOpenChatPicker && PickerClaw is not { CanSend: false } : !Busy && (_sessionAvailable || State == ConnectionState.Unavailable);
    public GameSessions? Games => games;
    public UserConversation? Conversation => conversation;
    public string AgentName => manageLifecycle && !HandshakeReady ? "agent" : services?.NameFor(Settings.ConversationId) ?? AgentIdentity.Fallback;
    public bool GameReady => manageLifecycle
        ? _connectionActive && games?.Current != null && (_connecting || HandshakeReady) && _gameError == null
        : State == ConnectionState.Ready && games?.Current is { } game && services?.NeedsGame(Settings.ConversationId, game) == false;
    bool AttachmentCommandsReady => _connectionCommandsReady && !SigningOut && !_releasingGame && !_resettingHistory &&
        !EndingApplication && !_reconnecting && !PickerOpen && conversation?.HistoryBusy != true;
    public bool CanAttach => AttachmentCommandsReady && conversation?.Pending == null && conversation?.Waiting == null &&
        (!Busy || (manageLifecycle && _connecting && _gameSetup == null && !_drainingQueued)) &&
        (!manageLifecycle || (_connectionActive && _accessibleChat != null && _accessibleChat == Settings.ConversationId &&
            !AttemptCancelled && !_cleanupRequested && conversation?.ArchiveNotice == null && (_connecting || HandshakeReady)));
    internal bool CanSwitchWhileReceiving => AttachmentCommandsReady && manageLifecycle && _gamePageReady && GameReady &&
        State == ConnectionState.Ready && !GameplayNeedsRecovery && _messageOperation == MessageOperation.Send &&
        _operation is { IsCancellationRequested: false } &&
        conversation?.Pending is { MessageId: not null };
    public bool PreparingComposerImage { get; private set; }
    bool HasPendingComposerWork => PreparingComposerImage || conversation?.Waiting != null || conversation?.Pending != null;
    public bool CanChangeTextRender => _settingsLoaded && !HasPendingComposerWork && !_reconnecting &&
        !_resettingHistory && !_preparingExit && conversation?.HistoryBusy != true;
    public bool CanSend => !HasPendingComposerWork && !_reconnecting && Settings.OverlayEnabled && GameReady &&
        (CanQueueMessage || (!Busy && State == ConnectionState.Ready && (!manageLifecycle || _gamePageReady))) &&
        conversation?.Buffer.CanAppend != false && conversation?.ArchiveNotice == null;

    public void SetPreparingComposerImage(bool preparing)
    {
        if (PreparingComposerImage == preparing) return;
        PreparingComposerImage = preparing;
        Changed?.Invoke();
    }
    public bool CanReconnect => _connectionCommandsReady && !_reconnecting && !_preparingExit;
    public bool CanConnect => CanReconnect && !_connectionActive;
    public bool CanDisconnect => _connectionCommandsReady && !_preparingExit && _connectionActive && !_disconnectRequested;
    public bool CanContinue => (!manageLifecycle || _connectionActive) && State is ConnectionState.Connected or ConnectionState.Ready or ConnectionState.Idle;
    public event Action? Changed;
    public event Action? TextRenderChanging;
    public event Action? BrowserRecoveryStarted;

    void Set(ConnectionState state, UiMessage message = default, UiMessage? settingsProgress = null)
    {
        Timing.Mark("connection_state", state.ToString());
        State = state; statusMessage = message; _settingsProgress = settingsProgress; Changed?.Invoke();
    }

    void ConnectionFailed(ConnectionState state, UiMessage message)
    {
        _connectionActive = false;
        if (manageLifecycle)
        {
            _gamePageReady = false;
            services?.Invalidate();
            _connectionReady.TrySetResult(false);
            handshakeNotice = state == ConnectionState.SignInRequired ? UiMessage.Resource("NeedSignIn") : UiMessage.Resource("FailureDetail", message);
        }
        Set(state, message);
    }

    static readonly HashSet<string> UnassignedChatTitles = new(StringComparer.OrdinalIgnoreCase)
        { "ChatGPT", "New chat", "Untitled chat", "Новый чат" };
    static bool AssignedTitle(string? title) => !string.IsNullOrWhiteSpace(title) && !UnassignedChatTitles.Contains(title) &&
        !ServiceCoordinator.IsIntroductionPreview(title);

    void UpdateChats(ChatChoice[] chats, DestinationView? page = null)
    {
        if (!Chats.SequenceEqual(chats)) Chats = Array.AsReadOnly((ChatChoice[])chats.Clone());
        if (!manageLifecycle || Settings.ConversationId is not { } id) return;
        var title = chats.FirstOrDefault(c => c.Id == id)?.Title;
        if (HermesSelected)
        {
            if (title != null) SaveHermesTitle(title);
            return;
        }
        if (Settings.ConversationTitlePending && !AssignedTitle(title) &&
            page?.State == "signedIn" && page.Matches(id))
        {
            title = page.Title;
        }
        if (Settings.ConversationTitlePending ? AssignedTitle(title) :
            title != null && title != Settings.ConversationTitle && !ServiceCoordinator.IsIntroductionPreview(title))
            SaveSelection(new(id, title));
    }

    bool _launcherOwnsSelection;
    public async Task StartAsync(bool browseOnly = false)
    {
        _launcherOwnsSelection = browseOnly;
        try
        {
            Settings = store.Load();
            UiLanguage.Current.Select(Settings.UiLanguage);
            if (InstalledCodex is { } local)
            {
                local.CleanStagedImages();
                local.Cli.ManualPath = Settings.CodexExecutable;
                local.SavedChoice = (account, chat) => Settings.CodexChatModels.GetValueOrDefault(account + "/" + chat);
                local.NewChatChoice = account => Settings.CodexModelDefaults.GetValueOrDefault(account);
                local.Cli.Changed += CliChanged;
            }
            ActivateScope(Settings.Scope);
            _settingsLoaded = true;
            if (conversation != null) {
                conversation.SaveHistoryEnabled = Settings.SaveHistoryEnabled;
                await conversation.InitializeHistoryAsync(Settings.HistoryDepth, Settings.HistoryPreload);
            }
            if (conversation != null) await conversation.Buffer.ConfigureAsync(Settings.HistoryTextMemoryMiB, Settings.HistoryImageMemoryMiB);
            Timing.SetEnabled(Settings.DebugStartupTimingEnabled, DiagnosticsDirectory);
            services?.Load();
            conversation?.Load(preserveInterruptedImage: manageLifecycle);
            if (!manageLifecycle && games != null) games.Detached += LegacySessionDetached;
            if (services != null) services.ConversationAssigned += AssignConversation;
            // A receipt can outlive a crash between journal and settings writes.
            if (Settings.NewChatPending && services?.Pending is { ConversationId: { } recovered } receipt && receipt.Scope == Settings.Scope)
                AssignConversation(recovered);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            _connectionCommandsReady = true;
            Set(ConnectionState.Error, UiMessage.WithDetail("SettingsLoadError", ex));
            return;
        }
        await FinishStartupAsync(connect: true);
    }

    async Task FinishStartupAsync(bool connect)
    {
        if (games != null && !games.TryLoad(out var journalError))
        {
            bool report = !_waitingForGameJournal || journalError.ToString() != Message;
            _waitingForGameJournal = true;
            if (report)
                Set(ConnectionState.Error, journalError);
            return;
        }
        _waitingForGameJournal = false;
        await PollGameAsync();
        // A process restart never resumes a previous turn or searches remote history.
        // Retire only local ownership before inspecting sign-in and the selected page.
        if (HasUnresolvedWork)
        {
            await StopWaitingAsync("application_restart");
            if (HasUnresolvedWork) { _connectionCommandsReady = true; Changed?.Invoke(); return; }
        }
        _connectionCommandsReady = true;
        if (_launcherOwnsSelection)
        {
            Set(ConnectionState.Disconnected, UiMessage.Resource("DisconnectedState"));
            var start = LauncherStartProvider;
            var choice = Settings.LauncherChoice(start.DefaultScope.ProviderId);
            await BrowseAsync(choice?.Scope ?? Settings.PickerStartScope(start.DefaultScope), start is ChatGptProvider ? choice?.ChatId : null);
        }
        else if (!connect) Set(ConnectionState.Disconnected, UiMessage.Resource("DisconnectedState"));
        else if (manageLifecycle) await StartConnectionAsync();
        else await CheckAsync(Settings.SelectedChat);
        if (conversation?.RestartMessage is { } notice) Set(State, Message.Length == 0 ? notice : UiMessage.Resource("MessageDetail", CurrentMessage, notice));
    }

    public Task RefreshAsync() => ReconnectAsync();
    public Task SelectAsync(string input, CodexModelChoice? choice = null, string? reasoningEffort = null)
    {
        if (manageLifecycle && PickerOpen) return SelectForConnectionAsync(input, choice, reasoningEffort);
        if (Busy || manageLifecycle) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, UiMessage.Resource("BeforeChangeResponse")); return Task.CompletedTask; }
        var id = HoodwinSettings.ParseConversation(input);
        if (id == null) { Set(ConnectionState.Error, UiMessage.Resource("ChooseWebChat")); return Task.CompletedTask; }
        if (services?.Pending is { MayHaveSent: true, ConversationId: { } pendingId } && id != pendingId)
        {
            Set(ConnectionState.ServiceError, UiMessage.Resource("BeforeChangeExchange")); return Task.CompletedTask;
        }
        return CheckAsync(new(id, Chats.FirstOrDefault(c => c.Id == id)?.Title ?? id));
    }
    public Task NewChatAsync(string? workingDirectory = null, CodexModelChoice? choice = null, string? reasoningEffort = null)
    {
        if (manageLifecycle && PickerOpen)
        {
            if (!CanSelectChat || PickerClaw is { CanCreate: false }) return Task.CompletedTask;
            if (workingDirectory == null && _pickerProvider is CodexProvider local)
            {
                try { workingDirectory = local.EnsureDefaultWorkingDirectory(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    pickerNotice = UiMessage.WithDetail("CodexFolderFailed", ex);
                    Changed?.Invoke();
                    return Task.CompletedTask;
                }
            }
            return ReplaceSelectionAsync(new(null, "New chat", WorkingDirectory: workingDirectory, ModelChoice: choice ?? PickerChoice(null), ReasoningEffort: reasoningEffort));
        }
        if (Busy || manageLifecycle) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, UiMessage.Resource("BeforeNewChat")); return Task.CompletedTask; }
        if (services?.Pending?.MayHaveSent == true)
        {
            Set(ConnectionState.ServiceError, UiMessage.Resource("BeforeNewChat")); return Task.CompletedTask;
        }
        return CheckAsync(new(null, "New chat"));
    }
    public void Cancel()
    {
        _cancelledByUser = true; _operation?.Cancel(); _gameSetup?.Cancel();
        if (!Busy && !_reconnecting && Connection.NeedsRecovery) ReportBrowserFailure();
    }

    public void CancelMessageOperation()
    {
        if (!CanCancelMessageOperation) return;
        if (!provider.CancelOrdinary()) _operation!.Cancel();
        Changed?.Invoke();
    }

    void BrowserFailed()
    {
        if (_lifetime.IsCancellationRequested || _reconnecting) return;
        // The outstanding creation owns its receipt and reports uncertainty if the socket closes.
        if (provider is HermesProvider or OpenClawProvider && _attempt is { InCreation: true }) return;
        _initialized = false;
        _sessionAvailable = false;
        services?.Invalidate();
        _operation?.Cancel();
        ReportBrowserFailure();
    }

    void ReportBrowserFailure() => ConnectionFailed(ConnectionState.Error,
        UiMessage.Resource("ConnectionLost", ProviderName));

    void FinishOperation()
    {
        _messageOperation = MessageOperation.None;
        _operation = null;
        if (_lifetime.IsCancellationRequested) return;
        if (!_reconnecting && Connection.NeedsRecovery && State != ConnectionState.Error &&
            !(provider is HermesProvider or OpenClawProvider && _attempt is { Create: true } && ConnectionNeedsAttention)) ReportBrowserFailure();
        else Changed?.Invoke();
    }

    void SaveSelection(ChatSelection selection, bool awaitingTitle = false)
    {
        var scope = selection.Scope ?? Settings.Scope;
        var existingSession = scope == Settings.Scope && selection.Id == Settings.ConversationId ? Settings.OpenClawSessionId : null;
        var next = Settings with
        {
            Scope = scope,
            ConversationId = selection.Id,
            ConversationTitle = selection.Title,
            OpenClawSessionId = scope.ProviderId == OpenClawProvider.Id && selection.Id != null
                ? selection.BackingSessionId ?? existingSession : null,
            WorkingDirectory = selection.Scope?.ProviderId == CodexProvider.Id || selection.Scope == null && provider is CodexProvider
                ? selection.WorkingDirectory ?? Settings.WorkingDirectory : null,
            ProvisionalCodexThread = null,
            NewChatPending = selection.Id == null,
            HermesCreationEffort = selection.Id == null && selection.Scope?.ProviderId == HermesProvider.Id ? selection.ReasoningEffort : null,
            ConversationTitlePending = awaitingTitle
        };
        if (next.Scope.ProviderId == CodexProvider.Id && selection.ModelChoice is { } choice)
            next = next.WithCodexChoice(next.Scope.AccountOrEndpoint, selection.Id, choice);
        if (_launcherOwnsSelection && selection.Id != null && (Settings.Scope != scope || Settings.ConversationId != selection.Id ||
            Settings.OpenClawSessionId != next.OpenClawSessionId))
            next = next.RememberAssignedChat(selection.Id, next.OpenClawSessionId);
        Settings = store.Save(next);
    }

    void ApplySettings(HoodwinSettings settings)
    {
        Settings = store.Save(settings);
        Changed?.Invoke();
    }

    public void SetOverlay(bool enabled)
    {
        try
        {
            SaveOverlayEnabled(enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Set(ConnectionState.Error, UiMessage.WithDetail("SettingsSaveError", ex)); }
    }

    internal void SaveOverlayEnabled(bool enabled) => ApplySettings(Settings with { OverlayEnabled = enabled });

    internal void SetUiLanguage(string tag)
    {
        if (!_settingsLoaded || UiLanguage.Supported(tag) is not { } supported) return;
        Settings = store.Save(Settings with { UiLanguage = supported });
        UiLanguage.Current.Select(supported);
        Changed?.Invoke();
    }

    public void SetDebugTiming(bool enabled)
    {
        Settings = store.Save(Settings with { DebugStartupTimingEnabled = enabled });
        Timing.SetEnabled(enabled, DiagnosticsDirectory);
        Changed?.Invoke();
    }

    public void SetHandshakeTimeoutSeconds(int seconds)
    {
        if (Settings.HandshakeTimeoutSeconds != seconds)
            ApplySettings(Settings with { HandshakeTimeoutSeconds = seconds });
    }
    public Task SetHistoryMemoryAsync(int textMiB, int imageMiB, int? depth = null, int? preload = null)
    {
        var next = Settings with { HistoryTextMemoryMiB = textMiB, HistoryImageMemoryMiB = imageMiB,
            HistoryDepth = depth ?? Settings.HistoryDepth, HistoryPreload = preload ?? Settings.HistoryPreload };
        Settings = store.Save(next);
        return ApplySavedHistoryLimitsAsync();
    }

    internal async Task ApplySavedHistoryLimitsAsync()
    {
        var saved = Settings;
        if (conversation != null)
            await conversation.ConfigureHistoryAsync(saved.HistoryDepth, saved.HistoryPreload,
                (saved.HistoryTextMemoryMiB, saved.HistoryImageMemoryMiB));
        Changed?.Invoke();
    }
    public async Task SetSaveHistoryAsync(bool enabled)
    {
        if (conversation?.HistoryBusy == true || _preparingExit) throw UiMessage.Resource("HistoryBusy").AsException(text => new IOException(text));
        var next = Settings with { SaveHistoryEnabled = enabled };
        Settings = store.Save(next);
        if (conversation != null) {
            conversation.SaveHistoryEnabled = enabled;
            if (enabled && games?.Current != null) await conversation.RestoreAfterEnablingAsync();
        }
        Changed?.Invoke();
    }
    public void SetChatAutoScroll(bool enabled)
    {
        if (Settings.ChatAutoScrollEnabled == enabled) return;
        ApplySettings(Settings with { ChatAutoScrollEnabled = enabled });
    }
    internal void SetUseCtrlEnterToSend(bool enabled)
    {
        if (Settings.UseCtrlEnterToSend != enabled) ApplySettings(Settings with { UseCtrlEnterToSend = enabled });
    }
    internal void SetCompressImagesBeforeSending(bool enabled)
    {
        if (Settings.CompressImagesBeforeSending != enabled) ApplySettings(Settings with { CompressImagesBeforeSending = enabled });
    }
    internal void SetTranslucentMessageBackgrounds(bool enabled)
    {
        if (Settings.TranslucentMessageBackgrounds != enabled) ApplySettings(Settings with { TranslucentMessageBackgrounds = enabled });
    }
    internal void SetAnimateResponsePopup(bool enabled)
    {
        if (Settings.AnimateResponsePopup != enabled) ApplySettings(Settings with { AnimateResponsePopup = enabled });
    }
    internal void SetResponsePopupPosition(ResponsePopupPosition position)
    {
        if (Settings.ResponsePopupPosition != position) ApplySettings(Settings with { ResponsePopupPosition = position });
    }
    public void SetHideGamePrefix(bool enabled)
    {
        if (Settings.HideGamePrefix != enabled) ApplySettings(Settings with { HideGamePrefix = enabled });
    }
    public bool SetExperimentalTextRender(bool enabled)
    {
        if (!CanChangeTextRender) return false;
        if (Settings.ExperimentalTextRender == enabled) return true;
        TextRenderChanging?.Invoke();
        // Interaction completion can dispatch other work. Recheck before persistence or hiding.
        if (!CanChangeTextRender) return false;
        ApplySettings(Settings with { ExperimentalTextRender = enabled });
        return true;
    }
    public void SetHdrCorrection(bool enabled)
    {
        if (Settings.HdrCorrectionEnabled == enabled) return;
        ApplySettings(Settings with { HdrCorrectionEnabled = enabled });
    }
    public void SetChatPosition(ChatPosition position) => SetChatPlacement(position, Settings.ChatHeightDip);
    public void SetChatPlacement(ChatPosition? position, double heightDip)
    {
        if (position is { Valid: false } || !double.IsFinite(heightDip) || heightDip < ChatPlacement.MinimumHeightDip)
            throw UiMessage.Resource("ChatPlacementInvalid").AsException(text => new ArgumentException(text));
        if (Settings.ChatPosition == position && Settings.ChatHeightDip == heightDip) return;
        ApplySettings(Settings with { ChatPosition = position, ChatHeightDip = heightDip });
    }

    public void SetHotkeys(HotkeySpec attach, HotkeySpec chat, bool escape, int? responseSeconds = null, HotkeySpec? screenshot = null, HotkeySpec? region = null, int? regionDimmingPercent = null)
    {
        var next = Settings with
        {
            AttachHotkey = attach,
            ChatHotkey = chat,
            SendEscapeToGame = escape,
            ResponseNotificationSeconds = responseSeconds ?? Settings.ResponseNotificationSeconds,
            ScreenshotHotkey = screenshot ?? Settings.ScreenshotHotkey,
            RegionHotkey = region ?? Settings.RegionHotkey,
            RegionDimmingPercent = regionDimmingPercent ?? Settings.RegionDimmingPercent
        };
        ApplySettings(next);
    }

    void AssignConversation(string id)
    {
        if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
        if (provider is CodexProvider && Settings.NewChatPending) return;
        if (Settings.ConversationId == id && !Settings.NewChatPending) return;
        var title = Chats.FirstOrDefault(c => c.Id == id)?.Title;
        SaveSelection(new ChatSelection(id, title ?? (Settings.NewChatPending && !HermesSelected ? "New chat" : id)),
            awaitingTitle: Settings.NewChatPending && !AssignedTitle(title));
        conversation?.BindWaiting(id, AgentName);
    }

    async Task VerifyAsync(CancellationToken token, string? preparation)
    {
        if (services == null) return;
        if (conversation?.Pending != null || services.Pending != null)
            throw UiMessage.Resource("PreviousOperation").AsException(text => new IOException(text));
        if (!manageLifecycle)
        {
            await VerifyLegacySessionAsync(token);
            return;
        }
        CreatedConversation? created = null;
        if (Settings.NewChatPending)
        {
            var attempt = _attempt;
            if (attempt != null) attempt.InCreation = true;
            try
            {
                created = await provider.CreateConversationAsync(services, Settings.Scope, preparation,
                    handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds), token, ReportServiceProgress);
                if (created.RequiresPersistenceCheck)
                    await PersistCodexCreationAsync(created.ConversationId, token);
                else if (attempt != null)
                    attempt.CreatedId = created.ConversationId;
            }
            catch (Exception ex) when (attempt != null && provider is ChatGptProvider && !token.IsCancellationRequested)
            {
                UiMessage outcome = services.Pending is { MayHaveSent: true } pending
                    ? UnconfirmedCreationMessage(pending) : UiMessage.Resource("ChatCreationFailed");
                throw UiMessage.Resource("MessageDetail", outcome, UiMessage.From(ex)).AsException(text => new DestinationUnavailableException(text));
            }
            finally { if (attempt != null) attempt.InCreation = false; }
            token.ThrowIfCancellationRequested();
            if (created.RequiresPersistenceCheck)
            {
                if (AttemptCancelled) return;
                _accessibleChat = Settings.ConversationId;
                await RunHandshakeAsync(null, token);
                token.ThrowIfCancellationRequested();
                Set(ConnectionState.Connected, settingsProgress: UiMessage.Resource("CheckComplete"));
                return;
            }
            if (created.BackingSessionId is { } backing)
            {
                SaveSelection(new(created.ConversationId, created.ConversationId, Settings.Scope, BackingSessionId: backing), awaitingTitle: true);
                conversation?.BindWaiting(created.ConversationId, AgentName);
            }
            else AssignConversation(created.ConversationId);
            if (AttemptCancelled) return;
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
            opening.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
            var page = await OpenDestinationAsync(created.ConversationId, opening.Token);
            token.ThrowIfCancellationRequested();
            if (page?.State != "signedIn" || !page.Matches(created.ConversationId) || Settings.ConversationId != created.ConversationId)
                throw UiMessage.Resource("CreatedCheckFailed").AsException(text => new IOException(text));
            UpdateChats(page.Chats, page);
            _accessibleChat = created.ConversationId;
            Changed?.Invoke();
            if (provider is HermesProvider or OpenClawProvider) await IntroduceCreatedChatAsync(created.ConversationId, token);
        }
        AssignConversation(await RunHandshakeAsync(null, token, created?.CreationMessageId));
        if (created != null && ActiveHermes is { } hermes)
        {
            var page = await hermes.ReadAsync(token);
            token.ThrowIfCancellationRequested();
            UpdateChats(page.Chats, page);
        }
        token.ThrowIfCancellationRequested();
        Set(ConnectionState.Connected, settingsProgress: UiMessage.Resource("CheckComplete"));
    }

    Task<ServiceReceipt> IntroduceCreatedChatAsync(string chat, CancellationToken token) =>
        HandshakeDeadline.RunAsync(deadline => services!.IntroduceAsync(deadline, ReportServiceProgress, replaceDraftKey: null, chat: chat),
            token, handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds));

    // The external compatibility fixtures still exercise the original two-exchange sequence.
    async Task VerifyLegacySessionAsync(CancellationToken token)
    {
        Set(ConnectionState.CheckingExchange, UiMessage.Resource("PreparingCheck"));
        var chat = await RunHandshakeAsync(null, token);
        AssignConversation(chat);
        await PollGameAsync();
        if (Settings.OverlayEnabled && games?.Current is { } game)
        {
            Set(ConnectionState.CheckingExchange, UiMessage.Resource("CheckGame", game.Name ?? (object)UiMessage.Resource("UnknownGame")));
            await RunHandshakeAsync(game, token);
        }
        Set(ConnectionState.Ready, UiMessage.Resource("SessionReady"));
    }

    async Task<string> RunHandshakeAsync(GameSession? game, CancellationToken token, string? introductionMessageId = null, string? targetChat = null)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        ServicePhase phase = ServicePhase.Preparing;
        try
        {
            token.ThrowIfCancellationRequested();
            // Read the preference before readiness subscribers can hide a window and commit a focused editor.
            var duration = handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds);
            if (game == null) AnnounceHandshakeStart();
            return await HandshakeDeadline.RunAsync(deadline => services!.VerifyAsync(targetChat ?? Settings.ConversationId, game, deadline.Token,
                progress => { phase = progress.Phase; ReportServiceProgress(progress); }, deadline, requireName: manageLifecycle,
                introductionMessageId: introductionMessageId), token,
                duration);
        }
        catch (Exception ex)
        {
            var request = services?.Pending;
            ConnectionFailureLog.WriteOnce(DiagnosticsDirectory, ex, new(
                ex is HandshakeTimeoutException ? "handshake_timeout" : ex is OperationCanceledException ? "cancelled" : "transport_error",
                phase.ToString(), request?.Id, request?.Kind ?? (game == null ? "connection" : "game"), elapsed.ElapsedMilliseconds,
                request?.MayHaveSent == true, request?.MessageId != null));
            throw;
        }
    }

    void ReportServiceProgress(ServiceProgress progress)
    {
        if (_reconnecting || _preparingExit) return;
        if (_connecting && progress is { Kind: "connection", Phase: ServicePhase.Sending } && !AttemptCancelled)
        {
            _accessibleChat = Settings.ConversationId;
            // Some web chats finish loading only as the transport checks the composer before Send.
            AnnounceHandshakeStart();
        }
        SetCheckProgress(ConnectionState.CheckingExchange, provider.DescribeProgress(progress));
    }

    void SetCheckProgress(ConnectionState state, UiMessage detail) =>
        Set(state, _connecting ? "" : detail, settingsProgress: detail);

    public async Task<bool> AttachAsync(GameProcess process, Action? onAttached = null,
        Func<bool>? targetAvailable = null, bool replacingWindow = false)
    {
        if (manageLifecycle) await PollGameAsync();
        bool keepReceiving = replacingWindow && CanSwitchWhileReceiving;
        if ((!CanAttach && !keepReceiving) || games == null || !Settings.OverlayEnabled) return false;
        if (!_connecting && services?.Pending != null)
        {
            ConnectionFailed(ConnectionState.ServiceError, UiMessage.Resource("NeedRecovery")); return false;
        }
        var attachment = Guid.NewGuid().ToString("N");
        try
        {
            void CheckTarget()
            {
                if (targetAvailable?.Invoke() == false)
                    throw UiMessage.Resource("FocusTarget").AsException(text => new InvalidOperationException(text));
            }

            _resettingHistory = true;
            CheckTarget();
            if (keepReceiving)
            {
                // The verified destination and receipt are shared by both games. Closing the
                // gameplay channel or resetting history here would interrupt the accepted send.
                games.Attach(process);
                _attachmentId = attachment;
                SessionResourcesReleased?.Invoke();
            }
            else
            {
                bool replacing = games.Current is { } current && (current.ProcessKey != process.Key || replacingWindow);
                if (replacing) ReleaseGameAttachment();
                try
                {
                    if (replacing && conversation != null) await conversation.EndSessionAsync();
                }
                finally
                {
                    if (manageLifecycle && _gameTouched) await ReleaseGameplayAsync();
                }
                if (_reconnecting || EndingApplication) return false;
                CheckTarget();
                games.Attach(process);
                _sessionChatScope = Settings.ConversationId ?? Guid.NewGuid().ToString("D");
                _attachmentId = attachment;
                _gamePageReady = false;
                _gameError = null;
                _cancelledQueuedNotice = null;
                if (!manageLifecycle) services?.RefreshGameIdentity();
                if (conversation != null) await conversation.BeginSessionAsync();
                CheckTarget();
                if (manageLifecycle && HandshakeReady) Set(ConnectionState.Connected);
                else Changed?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (keepReceiving && _attachmentId != attachment)
                throw UiMessage.Resource("AttachError", UiMessage.From(ex)).AsException(text => new InvalidOperationException(text, ex));
            if (_attachmentId == attachment) ReleaseGameAttachment();
            Set(ConnectionState.ServiceError, UiMessage.Resource("AttachError", UiMessage.From(ex))); return false;
        }
        finally { _resettingHistory = false; }
        if (_attachmentId != attachment || _reconnecting || EndingApplication) return false;
        onAttached?.Invoke();
        if (keepReceiving) Changed?.Invoke();
        else if (manageLifecycle)
        {
            await PrepareGameplayAsync(attachment);
            await ContinueLifecycleAsync();
        }
        else if (Settings.SelectedChat is { } selection) await CheckAsync(selection, allowExchange: true);
        return true;
    }

    public Task SendTextAsync(string text) =>
        string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : SubmitAsync(text, null);

    public Task SendImageAsync(string chat, string comment, ImageSelection image, Action? accepted = null) =>
        InteractionChat == chat && !GameplayNeedsRecovery
            ? SubmitAsync(comment, image, accepted)
            : Task.CompletedTask;

    Task SubmitAsync(string text, ImageSelection? image, Action? accepted = null)
    {
        if (!CanSend || conversation == null) return Task.CompletedTask;
        var origin = new HistoryOrigin(provider.HistoryName, Game: games!.Current!.Name) { Scope = Settings.Scope };
        if (provider is OpenClawProvider claw && !(CanQueueMessage && image == null && claw.Channel.SessionKey == null) &&
            !OpenClawPayload.Fits(claw.Channel, GameMessagePrefix.Combine(GameMessagePrefix.ForProcess(origin.Game), text), image))
        {
            Set(State, claw.Channel.SessionKey == null ? UiMessage.Resource("BeforeClawImage") :
                UiMessage.Resource("ClawSizeAdvice"));
            return Task.CompletedTask;
        }
        if (!CanQueueMessage) return SendOrdinaryAsync(text, image, origin, accepted: accepted);
        conversation.WaitForHandshake(HistoryChat!, _attachmentId!, text, image, accepted, origin);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public async Task<bool> DiscardImageAsync()
    {
        if (Busy || GameplayNeedsRecovery || conversation?.Pending is not { ImageName: not null, MayHaveSent: false }) return false;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int DiscardDraftTimeoutSeconds = 10;
        pending.CancelAfter(TimeSpan.FromSeconds(DiscardDraftTimeoutSeconds));
        _operation = pending;
        _messageOperation = MessageOperation.DiscardImage;
        Changed?.Invoke();
        try
        {
            await conversation.DiscardImageAsync(pending.Token);
            Set(manageLifecycle && !_connectionActive ? ConnectionState.Disconnected : ConnectionState.Ready, UiMessage.Resource("ShotCancelled")); return true;
        }
        catch (Exception ex) { ConnectionFailed(ConnectionState.ServiceError, UiMessage.WithDetail("DraftRemoveFailed", ex)); return false; }
        finally { FinishOperation(); }
    }

    async Task SendOrdinaryAsync(string text, ImageSelection? image, HistoryOrigin? origin, ChatTurn? preparedTurn = null, Action? accepted = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = pending;
        _messageOperation = MessageOperation.Send;
        Set(ConnectionState.Ready);
        try
        {
            await conversation!.SendAsync(Settings.ConversationId!, text, pending.Token, origin, image, preparedTurn, AgentName, accepted);
            Set(ConnectionState.Ready);
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || Connection.NeedsRecovery || GameplayNeedsRecovery || (manageLifecycle && !_connectionActive)) { }
        catch (OrdinaryTurnException ex) when (ActiveClaw?.SessionChanged == true)
        { ConnectionFailed(ConnectionState.Unavailable, ex.Message + " " + OpenClawChannel.Replaced().Message); }
        catch (OrdinaryTurnException ex) { Set(ConnectionState.Ready, UiMessage.From(ex)); }
        catch (Exception ex)
        {
            ConnectionFailed(ConnectionState.ServiceError, UiMessage.WithDetail("ResponseInterruptedDetail", ex));
        }
        finally { FinishOperation(); }
        if (manageLifecycle) await ContinueLifecycleAsync();
    }

    async Task<DestinationView?> OpenDestinationAsync(string? id, CancellationToken token)
    {
        if (!_initialized)
        {
            SetCheckProgress(ConnectionState.Checking, provider is CodexProvider ? UiMessage.Resource("CliSearch") :
                provider is OpenClawProvider or HermesProvider ? UiMessage.Resource("ConnectGateway", provider.DisplayName) :
                UiMessage.Resource("InitBrowser", provider.DisplayName));
            _browserTouched = true;
            await Connection.InitializeAsync(token);
            _initialized = true;
        }
        if (Connection is OpenClawChannel claw) claw.ExpectedSessionId = Settings.OpenClawSessionId;
        return await Connection.OpenAsync(Settings.Scope, id, token, detail => SetCheckProgress(ConnectionState.Checking, detail));
    }

    async Task CheckAsync(ChatSelection? selection, bool allowExchange = false, bool explicitNewChat = false)
    {
        if (_operation != null || _preparingExit) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int PageSetupTimeoutSeconds = 45;
        pending.CancelAfter(TimeSpan.FromSeconds(PageSetupTimeoutSeconds));
        _operation = pending;
        _cancelledByUser = false;
        _sessionAvailable = false;
        SetCheckProgress(ConnectionState.Checking, UiMessage.Resource("CheckSession", ProviderName));
        try
        {
            if (provider is CodexProvider && Settings.ProvisionalCodexThread is { } provisional)
            {
                await ConfirmCodexCreationAsync(provisional, pending.Token);
                if (_attempt == null)
                {
                    ConnectionFailed(ConnectionState.Unavailable, UiMessage.Resource("CodexSelectionSaved"));
                    return;
                }
                _attempt.CreatedId = provisional;
                if (AttemptCancelled) return;
                selection = Settings.SelectedChat;
            }
            var page = await OpenDestinationAsync(selection?.Id, pending.Token);
            if (page == null)
            {
                ConnectionFailed(ConnectionState.SessionUnknown, UiMessage.Resource("SessionUnknown", ProviderName));
                return;
            }
            pending.Token.ThrowIfCancellationRequested();
            UpdateChats(page.Chats, page);
            if (page.State != "signedIn") services?.Invalidate();
            if (page.State == "signIn") { ConnectionFailed(ConnectionState.SignInRequired, Connection is OpenClawChannel claw ? claw.AccessNotice : provider is CodexProvider
                ? UiMessage.Resource("CodexLoginFox") : UiMessage.Resource("ManualMfa")); return; }
            if (page.State == "verification") { ConnectionFailed(ConnectionState.SignInRequired, UiMessage.Resource("WebVerify", ProviderName)); return; }
            if (page.State != "signedIn" || !page.Matches(selection?.Id))
            {
                bool savedChatMissing = selection?.Id != null &&
                    (page.State == "unavailable" || page.AtHome);
                ConnectionFailed(ConnectionState.Unavailable, savedChatMissing ? SavedChatUnavailableException.Guidance :
                    UiMessage.Resource("ConversationUnavailable"));
                return;
            }
            Connection.HideSignIn();
            _sessionAvailable = true;
            if (selection == null) { Set(ConnectionState.ChooseChat, UiMessage.Resource("SignedChoose")); return; }
            var preparation = selection.Id == null && services?.Pending == null
                ? await provider.PrepareCreationAsync(selection, explicitNewChat, RecoveryDirectory, pending.Token) : null;
            pending.Token.ThrowIfCancellationRequested();
            services?.ChangeSelection(selection.Id);
            var sameChat = manageLifecycle && selection.Id != null && selection.Id == Settings.ConversationId;
            var title = sameChat ? Settings.ConversationTitle : page.Chats.FirstOrDefault(chat => chat.Id == selection.Id)?.Title;
            SaveSelection(selection with { Title = title ?? selection.Title }, sameChat && Settings.ConversationTitlePending);
            _accessibleChat = page.WaitingForThread ? null : selection.Id;
            Changed?.Invoke();
            pending.Token.ThrowIfCancellationRequested();
            if (allowExchange && services != null)
            {
                const int ServiceVerificationTimeoutMinutes = 8;
                pending.CancelAfter(TimeSpan.FromMinutes(ServiceVerificationTimeoutMinutes));
                if (selection.Id != null && selection.ReasoningEffort is { } effort && provider is HermesProvider hermes)
                    await hermes.Channel.SetEffortAsync(effort, pending.Token);
                if (selection.Id != null && selection.ReasoningEffort is { } clawEffort && provider is OpenClawProvider openClaw)
                    await openClaw.Channel.ApplyEffortAsync(clawEffort, pending.Token);
                await VerifyAsync(pending.Token, preparation);
                return;
            }
            Set(ConnectionState.Connected, selection.Id == null
                ? UiMessage.Resource("NewChatStored")
                : UiMessage.Resource("ChoiceStored"));
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || (State == ConnectionState.Error && (Connection.NeedsRecovery || _gameError != null)))
        {
            // The reset or browser failure already owns the visible status.
        }
        catch (DestinationUnavailableException ex) { ConnectionFailed(ConnectionState.Unavailable, ex.Message); }
        catch (SavedChatUnavailableException ex)
        {
            ConnectionFailed(ConnectionState.Unavailable, ex.Message);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || conversation?.Pending != null)
            {
                ConnectionFailed(ConnectionState.ServiceError, UiMessage.Resource("ExchangeExpired")); return;
            }
            ConnectionFailed(ConnectionState.Error, _cancelledByUser
                ? UiMessage.Resource("CheckCancelled")
                : UiMessage.Resource("CheckTimeout"));
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            ConnectionFailed(services?.Pending != null || conversation?.Pending != null || ex is ServiceResponseException ? ConnectionState.ServiceError : ConnectionState.Error, UiMessage.Resource("CheckFailed", UiMessage.From(ex)));
        }
        finally
        {
            FinishOperation();
            await DrainQueuedAsync();
        }
    }

    public async Task MonitorAsync()
    {
        if (SigningOut) return;
        if (_waitingForGameJournal)
        {
            if (!EndingApplication) await FinishStartupAsync(connect: false);
            return;
        }
        await Task.WhenAll(MonitorPickerAsync(), MonitorConnectionAsync());
        if (_launcherOwnsSelection && !PickerOpen && CanOpenChatPicker && ConnectionNeedsAttention)
            await OpenChatPickerAsync();
    }

    async Task MonitorConnectionAsync()
    {
        if (!_connectionCommandsReady || _reconnecting) return;
        if (manageLifecycle) await PollGameAsync();
        if (Busy || _lifetime.IsCancellationRequested) return;
        if (manageLifecycle && _cleanupRequested && games?.Current == null) { await ContinueLifecycleAsync(); return; }
        if (Connection.NeedsRecovery || State is ConnectionState.ServiceError or ConnectionState.Error) return;
        var attachment = _attachmentId;
        var monitorGame = manageLifecycle && _gamePageReady && games?.Current != null;
        if (!monitorGame && !_initialized) return;
        // Share the operation gate with selection, refresh, and shutdown.
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int MonitorTimeoutSeconds = 8;
        pending.CancelAfter(TimeSpan.FromSeconds(MonitorTimeoutSeconds)); _operation = pending;
        try
        {
            if (!manageLifecycle) await PollGameAsync();
            var page = await (monitorGame ? Gameplay : Connection).ReadAsync(pending.Token);
            if (pending.IsCancellationRequested || (monitorGame && attachment != _attachmentId)) return;
            var recovering = !_sessionAvailable;
            _sessionAvailable = page.State == "signedIn";
            if (!_sessionAvailable)
            {
                services?.Invalidate();
                if (monitorGame) _gamePageReady = false;
                if (manageLifecycle) handshakeNotice = page.State is "signIn" or "verification" ? UiMessage.Resource("NeedSignIn") : UiMessage.Resource("NotChecked");
            }
            var waitingForTitle = Settings.ConversationTitlePending;
            if (_sessionAvailable) UpdateChats(page.Chats, page);
            if (monitorGame && Settings.ConversationTitlePending && _initialized && HandshakeReady)
            {
                var connectionPage = await Connection.ReadAsync(pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                if (connectionPage.State == "signedIn") UpdateChats(connectionPage.Chats, connectionPage);
            }
            if (ActiveClaw is { SessionChanged: true })
                ConnectionFailed(ConnectionState.Unavailable, OpenClawChannel.Replaced().Message);
            else if (page.State == "verification")
                ConnectionFailed(ConnectionState.SignInRequired, UiMessage.Resource("WebVerify", ProviderName));
            else if (page.State == "signIn" && State != ConnectionState.SignInRequired)
                ConnectionFailed(ConnectionState.SignInRequired, UiMessage.Resource("SignInExpired", ProviderName));
            else if (page.State == "signedIn" && recovering && State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error)
            {
                Connection.HideSignIn();
                Set(ConnectionState.ChooseChat, UiMessage.Resource("SignedChooseSaved"));
            }
            else if (CanContinue && (page.State != "signedIn" ||
                !page.Matches(Settings.ConversationId)))
            {
                ConnectionFailed(ConnectionState.Unavailable, UiMessage.Resource("LostChat"));
            }
            if (waitingForTitle && !Settings.ConversationTitlePending && HandshakeReady)
                await ReleaseConnectionIfIdleAsync();
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || _preparingExit || (monitorGame && attachment != _attachmentId)) { }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || ex is ServiceResponseException) ConnectionFailed(ConnectionState.ServiceError, UiMessage.WithDetail("ExchangeInterrupted", ex));
            else
            {
                _sessionAvailable = false;
                ConnectionFailed(ConnectionState.Error, UiMessage.Resource("SessionCheckFailed", ProviderName));
            }
        }
        finally
        {
            FinishOperation();
            await DrainQueuedAsync();
            await ContinueLifecycleAsync();
        }
    }

    public async Task PrepareExitAsync()
    {
        _preparingExit = true;
        Cancel();
        Changed?.Invoke();
        try
        {
            await CloseChatPickerAsync();
            var deadline = Environment.TickCount64 + OperationDrainTimeoutMs;
            while (HasActiveWork || _drainingQueued || _reconnecting || SigningOut)
            {
                if (Environment.TickCount64 >= deadline) throw UiMessage.Resource("ExitRetry").AsException(text => new IOException(text));
                await Task.Delay(OperationDrainPollIntervalMs);
            }
            await _chatGptLogoutRelease;
            if (conversation != null)
            {
                Set(State, UiMessage.Resource("SavingBeforeExit"));
                await conversation.SaveHistoryAsync();
            }
            if (provider.RetainsConnectionForGameplay) await Connection.ReleaseAsync(_lifetime.Token);
            if (conversation != null) await conversation.Buffer.CloseAsync();
        }
        catch { _preparingExit = false; Changed?.Invoke(); throw; }
    }
    public void Dispose()
    {
        _lifetime.Cancel();
        if (InstalledCodex is { } local) local.Cli.Changed -= CliChanged;
        _operation?.Cancel();
        if (!manageLifecycle && games != null) games.Detached -= LegacySessionDetached;
        Connection.Failed -= BrowserFailed;
        if (services != null) services.ConversationAssigned -= AssignConversation;
        if (Gameplay != Connection) Gameplay.Failed -= GameplayFailed;
        _pickerOperation?.Cancel();
        _pickerChannel?.Dispose();
        foreach (var item in Providers)
        {
            if (item.Gameplay != item.Connection) item.Gameplay.Dispose();
            item.Connection.Dispose();
        }
        conversation?.Dispose();
        _lifetime.Dispose();
    }
}

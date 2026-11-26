using System.Collections.ObjectModel;
using System.Text.Json;

internal sealed record ChatChoice(string Id, string Title)
{
    public override string ToString() => Title;
}

internal sealed record PageSnapshot(string State, ChatChoice[] Chats, string Path, bool Draft = false,
    RestoredServiceDraft? ServiceDraft = null, string? PageTitle = null);
internal interface ISetupBrowser : IDisposable
{
    Task InitializeAsync(CancellationToken token);
    Task NavigateAsync(string url, CancellationToken token);
    Task<PageSnapshot> ReadAsync(CancellationToken token);
    void ShowSignIn();
    void HideSignIn();
}

internal enum ConnectionState { Starting, Checking, SignInRequired, SessionUnknown, ChooseChat, Connected, CheckingExchange, Ready, ServiceError, Unavailable, Error, Idle, Disconnected }

internal sealed partial class SetupController(ISetupBrowser browser, SettingsStore store, TimeSpan? recognitionTimeout = null,
    ServiceCoordinator? services = null, GameSessions? games = null, UserConversation? conversation = null, bool manageLifecycle = false,
    TimeSpan? handshakeTimeout = null, StartupTiming? startupTiming = null, ISetupBrowser? gameplayBrowser = null) : IDisposable
{
    const int OperationDrainTimeoutMs = 10_000;
    const int OperationDrainPollIntervalMs = 20;
    internal StartupTiming Timing { get; } = startupTiming ?? new();
    readonly CancellationTokenSource _lifetime = new();
    CancellationTokenSource? _operation;
    enum MessageOperation { None, Send, DiscardImage }
    MessageOperation _messageOperation;
    bool _initialized;
    bool _browserTouched;
    bool _sessionAvailable;
    bool _cancelledByUser;
    IRecoverableBrowser? Recovery => browser as IRecoverableBrowser;
    TaskCompletionSource? _resetFinished;
    bool _reconnecting => _resetFinished != null;
    bool _connectionActive;
    bool _disconnectRequested;
    bool _resettingHistory;
    bool _preparingExit;
    bool _settingsLoaded;
    bool _connectionCommandsReady;
    public GameFoxSettings Settings { get; private set; } = new();
    public ConnectionState State { get; private set; } = ConnectionState.Starting;
    public string Message { get; private set; } = "Starting GameFox…";
    string? _settingsProgress;
    public bool ConnectionNeedsAttention => State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown
        or ConnectionState.Error or ConnectionState.Unavailable or ConnectionState.ServiceError;
    public string SettingsStatus
    {
        get
        {
            if (_messageOperation == MessageOperation.Send && !_reconnecting && !_preparingExit &&
                !ConnectionNeedsAttention && conversation?.Pending is { } request)
            {
                if (_operation?.IsCancellationRequested == true) return "Cancelling message operation…";
                if (request.MessageId == null) return "Sending message…";
                var turn = conversation.History.LastOrDefault(t => t.Id == request.Id);
                return turn != null && (turn.Response.Length > 0 || turn.ResponseImages.Length > 0)
                    ? "Receiving response…" : "Waiting for response…";
            }
            if (Message.Length > 0) return Message;
            if (_settingsProgress != null) return _settingsProgress;
            if (conversation?.Waiting?.Turn is { Submitted: false, Complete: false }) return "Message queued.";
            if (HandshakeReady)
                return games?.Current is { } game ? "Connected · " + game.Name : "Connected. Ready for attachment.";
            return Settings.HasSelection ? "Chat selected." : "Select a chat.";
        }
    }
    public bool CanCancelMessageOperation => CanReconnect && _operation is { IsCancellationRequested: false } &&
        conversation?.Pending != null && (_messageOperation == MessageOperation.DiscardImage ||
        _messageOperation == MessageOperation.Send && !ConnectionNeedsAttention);
    public ReadOnlyCollection<ChatChoice> Chats { get; private set; } = Array.AsReadOnly(Array.Empty<ChatChoice>());
    bool HasActiveWork => _releasingGame || _gameSetup != null || _connecting || _operation != null || _resettingHistory || _releasingBrowser || conversation?.HistoryBusy == true;
    public bool Busy => HasActiveWork || _preparingExit;
    public bool CanSignIn => _initialized && !Busy && !_sessionAvailable &&
        State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error;
    public bool CanSelectChat => PickerOpen && _connecting || !Busy && (_sessionAvailable || State == ConnectionState.Unavailable || PickerOpen && HandshakeReady);
    public bool HasServiceExchanges => services != null;
    public GameSessions? Games => games;
    public UserConversation? Conversation => conversation;
    public string AgentName => manageLifecycle && !HandshakeReady ? "agent" : services?.NameFor(Settings.ConversationId) ?? AgentIdentity.Fallback;
    public bool GameReady => manageLifecycle
        ? _connectionActive && games?.Current != null && (_connecting || HandshakeReady) && _gameError == null
        : State == ConnectionState.Ready && games?.Current is { } game && services?.NeedsGame(Settings.ConversationId, game) == false;
    public bool CanAttach => _connectionCommandsReady && !_releasingGame && !_resettingHistory && !_preparingExit && !_reconnecting && !PickerOpen &&
        conversation?.HistoryBusy != true && conversation?.Pending == null && conversation?.Waiting == null &&
        (!Busy || (manageLifecycle && _connecting && _gameSetup == null && !_drainingQueued)) &&
        (!manageLifecycle || (_connectionActive && Settings.HasSelection && !_cleanupRequested && conversation?.ArchiveNotice == null && (_connecting || HandshakeReady)));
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

    void Set(ConnectionState state, string message = "", string? settingsProgress = null)
    {
        Timing.Mark("connection_state", state.ToString());
        State = state; Message = message; _settingsProgress = settingsProgress; Changed?.Invoke();
    }

    void ConnectionFailed(ConnectionState state, string message)
    {
        _connectionActive = false;
        if (manageLifecycle)
        {
            _gamePageReady = false;
            services?.Invalidate();
            _connectionReady.TrySetResult(false);
            HandshakeStatus = state == ConnectionState.SignInRequired ? "Sign-in required" : "Failed · " + message;
        }
        Set(state, message);
    }

    static readonly HashSet<string> UnassignedChatTitles = new(StringComparer.OrdinalIgnoreCase)
        { "ChatGPT", "New chat", "Untitled chat", "Новый чат" };
    static bool AssignedTitle(string? title) => !string.IsNullOrWhiteSpace(title) && !UnassignedChatTitles.Contains(title) &&
        !ServiceCoordinator.IsIntroductionPreview(title);

    void UpdateChats(ChatChoice[] chats, PageSnapshot? page = null)
    {
        if (!Chats.SequenceEqual(chats)) Chats = Array.AsReadOnly((ChatChoice[])chats.Clone());
        if (!manageLifecycle || Settings.ConversationId is not { } id) return;
        var title = chats.FirstOrDefault(c => c.Id == id)?.Title;
        if (Settings.ConversationTitlePending && !AssignedTitle(title) &&
            page?.State == "signedIn" && page.Path.TrimEnd('/') == "/c/" + id)
        {
            title = page.PageTitle;
        }
        if (Settings.ConversationTitlePending ? AssignedTitle(title) :
            title != null && title != Settings.ConversationTitle && !ServiceCoordinator.IsIntroductionPreview(title))
            SaveSelection(new(id, title));
    }

    public async Task StartAsync()
    {
        if (Recovery != null) Recovery.Failed += BrowserFailed;
        if (gameplayBrowser is IRecoverableBrowser gameRecovery) gameRecovery.Failed += GameplayFailed;
        try
        {
            Settings = store.Load();
            _settingsLoaded = true;
            if (conversation != null) {
                conversation.SaveHistoryEnabled = Settings.SaveHistoryEnabled;
                await conversation.InitializeHistoryAsync(Settings.HistoryDepth, Settings.HistoryPreload);
            }
            if (conversation != null) await conversation.Buffer.ConfigureAsync(Settings.HistoryTextMemoryMiB, Settings.HistoryImageMemoryMiB);
            Timing.SetEnabled(Settings.DebugStartupTimingEnabled, store.DataDirectory);
            services?.Load();
            conversation?.Load(preserveInterruptedImage: manageLifecycle);
            if (!manageLifecycle && games != null) games.Detached += LegacySessionDetached;
            if (services != null) services.ConversationAssigned += AssignConversation;
            // A receipt can outlive a crash between journal and settings writes.
            if (Settings.NewChatPending && services?.Pending?.ConversationId is { } recovered) AssignConversation(recovered);
            await PollGameAsync();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _connectionCommandsReady = true;
            Set(ConnectionState.Error, "Settings could not be loaded. " + ex.Message);
            return;
        }
        // A process restart never resumes a previous turn or searches remote history.
        // Retire only local ownership before inspecting sign-in and the selected page.
        if (HasUnresolvedWork)
        {
            await StopWaitingAsync("application_restart");
            if (HasUnresolvedWork) { _connectionCommandsReady = true; Changed?.Invoke(); return; }
        }
        _connectionCommandsReady = true;
        if (manageLifecycle) await StartConnectionAsync();
        else await CheckAsync(Settings.SelectedChat);
        if (conversation?.RestartNotice is { } notice) Set(State, Message.Length == 0 ? notice : Message + " " + notice);
    }

    public Task RefreshAsync() => ReconnectAsync();
    public Task SelectAsync(string input)
    {
        if (manageLifecycle && PickerOpen) return SelectForConnectionAsync(input);
        if (Busy || manageLifecycle) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, "Use Connect before changing chats. The interrupted response will not be read."); return Task.CompletedTask; }
        var id = GameFoxSettings.ParseConversation(input);
        if (id == null) { Set(ConnectionState.Error, "Enter an ordinary ChatGPT conversation URL or ID."); return Task.CompletedTask; }
        if (services?.Pending is { MayHaveSent: true, ConversationId: { } pendingId } && id != pendingId)
        {
            Set(ConnectionState.ServiceError, "Use Connect before changing chats. The interrupted exchange will not be repeated."); return Task.CompletedTask;
        }
        return CheckAsync(new(id, Chats.FirstOrDefault(c => c.Id == id)?.Title ?? id));
    }
    public Task NewChatAsync()
    {
        if (manageLifecycle && PickerOpen) return ReplaceSelectionAsync(new(null, "New chat"));
        if (Busy || manageLifecycle) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, "Use Connect before starting another chat."); return Task.CompletedTask; }
        if (services?.Pending?.MayHaveSent == true)
        {
            Set(ConnectionState.ServiceError, "Use Connect before starting another chat."); return Task.CompletedTask;
        }
        return CheckAsync(new(null, "New chat"));
    }
    public void Cancel()
    {
        _cancelledByUser = true; _operation?.Cancel(); _gameSetup?.Cancel();
        if (!Busy && !_reconnecting && Recovery?.NeedsRecovery == true) ReportBrowserFailure();
    }

    public void CancelMessageOperation()
    {
        if (!CanCancelMessageOperation) return;
        _operation!.Cancel();
        Changed?.Invoke();
    }

    void BrowserFailed()
    {
        if (_lifetime.IsCancellationRequested || _reconnecting) return;
        _initialized = false;
        _sessionAvailable = false;
        services?.Invalidate();
        _operation?.Cancel();
        ReportBrowserFailure();
    }

    void ReportBrowserFailure() => ConnectionFailed(ConnectionState.Error,
        "Connection to ChatGPT was lost. Use Connect to restart the connection. No message will be resent.");

    void FinishOperation()
    {
        _messageOperation = MessageOperation.None;
        _operation = null;
        if (_lifetime.IsCancellationRequested) return;
        if (!_reconnecting && Recovery?.NeedsRecovery == true && State != ConnectionState.Error) ReportBrowserFailure();
        else Changed?.Invoke();
    }

    public void SignIn()
    {
        if (!CanSignIn) return;
        try
        {
            browser.ShowSignIn();
            Set(ConnectionState.SignInRequired, "Complete sign-in or website verification in the opened browser window. GameFox will detect the session automatically.");
        }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, "The sign-in window could not be opened. " + ex.Message); }
    }

    void SaveSelection(ChatSelection selection, bool awaitingTitle = false)
    {
        Settings = store.Save(Settings with
        {
            ConversationId = selection.Id,
            ConversationTitle = selection.Title,
            NewChatPending = selection.Id == null,
            ConversationTitlePending = awaitingTitle
        });
    }

    void ApplySettings(GameFoxSettings settings)
    {
        Settings = store.Save(settings);
        Changed?.Invoke();
    }

    public void SetOverlay(bool enabled)
    {
        try
        {
            ApplySettings(Settings with { OverlayEnabled = enabled });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Set(ConnectionState.Error, "Settings could not be saved. " + ex.Message); }
    }

    public void SetDebugTiming(bool enabled)
    {
        Settings = store.Save(Settings with { DebugStartupTimingEnabled = enabled });
        Timing.SetEnabled(enabled, store.DataDirectory);
        Changed?.Invoke();
    }

    public async Task SetHandshakeTimeoutSeconds(int seconds)
    {
        if (Settings.HandshakeTimeoutSeconds == seconds) return;
        ApplySettings(Settings with { HandshakeTimeoutSeconds = seconds });
        if (manageLifecycle && _connectionActive && Settings.HasSelection) await RestartConnectionAsync(keepAttachment: true);
    }
    public async Task SetHistoryMemoryAsync(int textMiB, int imageMiB, int? depth = null, int? preload = null)
    {
        var next = Settings with { HistoryTextMemoryMiB = textMiB, HistoryImageMemoryMiB = imageMiB,
            HistoryDepth = depth ?? Settings.HistoryDepth, HistoryPreload = preload ?? Settings.HistoryPreload };
        Settings = store.Save(next);
        if (conversation != null) {
            await conversation.ConfigureHistoryAsync(next.HistoryDepth, next.HistoryPreload);
            await conversation.Buffer.ConfigureAsync(textMiB, imageMiB);
        }
        Changed?.Invoke();
    }
    public async Task SetSaveHistoryAsync(bool enabled)
    {
        if (conversation?.HistoryBusy == true || _preparingExit) throw new IOException("Wait for the current history operation to finish.");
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
    public void SetChatPosition(ChatPosition position)
    {
        if (!position.Valid) throw new ArgumentException("Invalid chat position.");
        if (Settings.ChatPosition == position) return;
        ApplySettings(Settings with { ChatPosition = position });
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
        if (Settings.ConversationId == id && !Settings.NewChatPending) return;
        var title = Chats.FirstOrDefault(c => c.Id == id)?.Title;
        SaveSelection(new ChatSelection(id, title ?? (Settings.NewChatPending ? "New chat" : id)),
            awaitingTitle: Settings.NewChatPending && !AssignedTitle(title));
        conversation?.BindWaiting(id, AgentName);
    }

    async Task VerifyAsync(CancellationToken token, string? replaceDraftKey = null)
    {
        if (services == null) return;
        if (conversation?.Pending != null || services.Pending != null)
            throw new IOException("A previous operation was interrupted. Use Connect before attaching again; its old response will not be read.");
        if (!manageLifecycle)
        {
            await VerifyLegacySessionAsync(token);
            return;
        }
        ServiceReceipt? introduction = null;
        if (Settings.NewChatPending)
        {
            introduction = await HandshakeDeadline.RunAsync(deadline => services.IntroduceAsync(deadline, ReportServiceProgress, replaceDraftKey),
                token, handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds));
            token.ThrowIfCancellationRequested();
            // Open the saved thread with a fresh composer after the home page's
            // optimistic navigation. Page setup precedes the handshake's own deadline.
            var path = "/c/" + introduction.ConversationId;
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
            opening.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
            var page = await OpenPageAsync(path, opening.Token);
            token.ThrowIfCancellationRequested();
            if (page?.State != "signedIn" || page.Path.TrimEnd('/') != path || Settings.ConversationId != introduction.ConversationId)
                throw new IOException("The newly created chat could not be opened for its connection check.");
            UpdateChats(page.Chats, page);
        }
        AssignConversation(await RunHandshakeAsync(null, token, introduction?.MessageId));
        token.ThrowIfCancellationRequested();
        Set(ConnectionState.Connected, settingsProgress: "Connection check complete.");
    }

    // The external compatibility fixtures still exercise the original two-exchange sequence.
    async Task VerifyLegacySessionAsync(CancellationToken token)
    {
        Set(ConnectionState.CheckingExchange, "Preparing the connection check…");
        var chat = await RunHandshakeAsync(null, token);
        AssignConversation(chat);
        await PollGameAsync();
        if (Settings.OverlayEnabled && games?.Current is { } game)
        {
            Set(ConnectionState.CheckingExchange, "Checking game session: " + (game.Name ?? "Unknown game") + "…");
            await RunHandshakeAsync(game, token);
        }
        Set(ConnectionState.Ready, "Ready. The service exchange completed in the selected chat.");
    }

    async Task<string> RunHandshakeAsync(GameSession? game, CancellationToken token, string? introductionMessageId = null)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        ServicePhase phase = ServicePhase.Preparing;
        try
        {
            return await HandshakeDeadline.RunAsync(deadline => services!.VerifyAsync(Settings.ConversationId, game, deadline.Token,
                progress => { phase = progress.Phase; ReportServiceProgress(progress); }, deadline, requireName: manageLifecycle,
                introductionMessageId: introductionMessageId), token,
                handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds));
        }
        catch (Exception ex)
        {
            var request = services?.Pending;
            ConnectionFailureLog.WriteOnce(store.DataDirectory, ex, new(
                ex is HandshakeTimeoutException ? "handshake_timeout" : ex is OperationCanceledException ? "cancelled" : "transport_error",
                phase.ToString(), request?.Id, request?.Kind ?? (game == null ? "connection" : "game"), elapsed.ElapsedMilliseconds,
                request?.MayHaveSent == true, request?.MessageId != null));
            throw;
        }
    }

    void ReportServiceProgress(ServiceProgress progress)
    {
        if (_reconnecting || _preparingExit) return;
        var check = progress.Kind switch { "introduction" => "new chat introduction", "game_end" => "session-end report",
            "game" => "game-session check", _ => "connection check" };
        var message = progress.Phase switch
        {
            ServicePhase.Preparing => "Preparing the " + check + "…",
            ServicePhase.WaitingForSend => "Preparing the " + check + ": waiting for ChatGPT's Send button…",
            ServicePhase.Sending => "Sending the " + check + "…",
            ServicePhase.ConfirmingSubmission => "Confirming that ChatGPT received the " + check + "…",
            ServicePhase.WaitingForResponse => "The " + check + " was received. Waiting for ChatGPT's completed response…",
            _ => "Observing the current " + check + "…"
        };
        SetCheckProgress(ConnectionState.CheckingExchange, message);
    }

    void SetCheckProgress(ConnectionState state, string detail) =>
        Set(state, _connecting ? "" : detail, settingsProgress: detail);

    public async Task<bool> AttachAsync(GameProcess process, Action? onAttached = null)
    {
        if (manageLifecycle) await PollGameAsync();
        if (!CanAttach || games == null || !Settings.OverlayEnabled) return false;
        if (!_connecting && services?.Pending != null)
        {
            ConnectionFailed(ConnectionState.ServiceError, "Use Connect to clear the interrupted connection before attaching again."); return false;
        }
        var attachment = Guid.NewGuid().ToString("N");
        try
        {
            _resettingHistory = true;
            if (manageLifecycle && _gameTouched) await ReleaseGameplayAsync();
            if (_reconnecting || _preparingExit) return false;
            games.Attach(process);
            _sessionChatScope = Settings.ConversationId ?? Guid.NewGuid().ToString("D");
            _attachmentId = attachment;
            _gamePageReady = false;
            _gameError = null;
            _cancelledQueuedNotice = null;
            if (!manageLifecycle) services?.RefreshGameIdentity();
            if (conversation != null) await conversation.BeginSessionAsync();
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Set(ConnectionState.ServiceError, "Attachment failed: " + ex.Message); return false;
        }
        finally { _resettingHistory = false; }
        if (_attachmentId != attachment || _reconnecting || _preparingExit) return false;
        onAttached?.Invoke();
        if (manageLifecycle)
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
        var origin = new HistoryOrigin("ChatGPT Web", Game: games!.Current!.Name);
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
            Set(manageLifecycle && !_connectionActive ? ConnectionState.Disconnected : ConnectionState.Ready, "Unsent screenshot cancelled."); return true;
        }
        catch (Exception ex) { ConnectionFailed(ConnectionState.ServiceError, "Screenshot draft could not be removed. " + ex.Message); return false; }
        finally { FinishOperation(); }
    }

    async Task SendOrdinaryAsync(string text, ImageSelection? image, HistoryOrigin? origin, ChatTurn? preparedTurn = null, Action? accepted = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int OrdinaryExchangeTimeoutMinutes = 8;
        pending.CancelAfter(TimeSpan.FromMinutes(OrdinaryExchangeTimeoutMinutes));
        _operation = pending;
        _messageOperation = MessageOperation.Send;
        Set(ConnectionState.Ready);
        try
        {
            await conversation!.SendAsync(Settings.ConversationId!, text, pending.Token, origin, image, preparedTurn, AgentName, accepted);
            Set(ConnectionState.Ready);
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || Recovery?.NeedsRecovery == true || GameplayNeedsRecovery || (manageLifecycle && !_connectionActive)) { }
        catch (OrdinaryTurnException ex) { Set(ConnectionState.Ready, ex.Message); }
        catch (Exception ex)
        {
            ConnectionFailed(ConnectionState.ServiceError, "Response interrupted. Use Connect. The message will not be resent and its old response will not be read. " + ex.Message);
        }
        finally { FinishOperation(); }
        if (manageLifecycle) await ContinueLifecycleAsync();
    }

    async Task<PageSnapshot?> OpenPageAsync(string path, CancellationToken token)
    {
        if (!_initialized)
        {
            SetCheckProgress(ConnectionState.Checking, "Initializing the ChatGPT browser…");
            _browserTouched = true;
            await browser.InitializeAsync(token);
            _initialized = true;
        }
        browser.HideSignIn();
        SetCheckProgress(ConnectionState.Checking, "Opening the selected ChatGPT page…");
        await browser.NavigateAsync("https://chatgpt.com" + path, token);
        SetCheckProgress(ConnectionState.Checking, "Waiting for the ChatGPT session and message composer…");
        return await RecognizePageAsync(browser, token);
    }

    async Task<PageSnapshot?> RecognizePageAsync(ISetupBrowser pageBrowser, CancellationToken token)
    {
        const int DefaultRecognitionTimeoutSeconds = 8;
        const int RecognitionPollIntervalMs = 500;
        var timeout = recognitionTimeout ?? TimeSpan.FromSeconds(DefaultRecognitionTimeoutSeconds);
        var recognition = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var page = await pageBrowser.ReadAsync(token);
            if (page.State != "loading") return page;
            if (recognition.Elapsed >= timeout) return null;
            await Task.Delay(RecognitionPollIntervalMs, token);
        }
    }

    async Task CheckAsync(ChatSelection? selection, bool allowExchange = false, bool explicitNewChat = false)
    {
        if (_operation != null || _preparingExit) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int PageSetupTimeoutSeconds = 45;
        pending.CancelAfter(TimeSpan.FromSeconds(PageSetupTimeoutSeconds));
        _operation = pending;
        if (PickerOpen && !allowExchange) _pickerOperation = pending;
        _cancelledByUser = false;
        _sessionAvailable = false;
        SetCheckProgress(ConnectionState.Checking, "Checking the ChatGPT session…");
        try
        {
            // The sidebar is also available on the selected thread. Keep the title
            // monitor on that thread when the picker borrows its open browser.
            var pageId = PickerOpen && selection == null && HandshakeReady && Settings.ConversationTitlePending
                ? Settings.ConversationId : selection?.Id;
            var path = pageId is { } id ? "/c/" + id : "/";
            var page = await OpenPageAsync(path, pending.Token);
            if (page == null)
            {
                ConnectionFailed(ConnectionState.SessionUnknown, "GameFox could not recognize the ChatGPT session. Open Sign in to check the page manually, or use Connect. No message was sent.");
                return;
            }
            pending.Token.ThrowIfCancellationRequested();
            UpdateChats(page.Chats, page);
            if (page.State != "signedIn") services?.Invalidate();
            if (page.State == "signIn") { ConnectionFailed(ConnectionState.SignInRequired, "Sign in is required. Open the sign-in page, then finish sign-in and MFA yourself."); return; }
            if (page.State == "verification") { ConnectionFailed(ConnectionState.SignInRequired, "ChatGPT requires website verification. Open Sign in and complete it manually."); return; }
            if (page.State != "signedIn" || page.Path.TrimEnd('/') != path.TrimEnd('/'))
            {
                bool savedChatMissing = selection?.Id != null &&
                    (page.State == "unavailable" || page.Path == "/");
                ConnectionFailed(ConnectionState.Unavailable, savedChatMissing ? SavedChatUnavailableException.Guidance :
                    "This conversation is unavailable. Use Choose or create chat to select another chat.");
                return;
            }
            browser.HideSignIn();
            _sessionAvailable = true;
            if (selection == null) { Set(ConnectionState.ChooseChat, "Signed in. Select an existing chat or start a new chat."); return; }
            string? replaceDraftKey = null;
            if (selection.Id == null && page.Draft && services?.Pending == null)
            {
                var draft = page.ServiceDraft;
                if (draft != null && (draft.IsRequestedIntroduction || await draft.MatchesLocalRequestAsync(store.DataDirectory, pending.Token)))
                {
                    if (!explicitNewChat)
                    {
                        ConnectionFailed(ConnectionState.Unavailable, "A GameFox draft is on the new-chat page. Choose or create chat, then select Use new chat to start a fresh connection.");
                        return;
                    }
                    replaceDraftKey = draft.Key;
                }
                else
                {
                    ConnectionFailed(ConnectionState.Unavailable, "The new-chat page contains a draft or attachment. It was preserved. Select an existing chat instead."); return;
                }
            }
            services?.ChangeSelection(selection.Id);
            var sameChat = manageLifecycle && selection.Id != null && selection.Id == Settings.ConversationId;
            var title = sameChat ? Settings.ConversationTitle : page.Chats.FirstOrDefault(chat => chat.Id == selection.Id)?.Title;
            SaveSelection(selection with { Title = title ?? selection.Title }, sameChat && Settings.ConversationTitlePending);
            if (allowExchange && services != null)
            {
                const int ServiceVerificationTimeoutMinutes = 8;
                pending.CancelAfter(TimeSpan.FromMinutes(ServiceVerificationTimeoutMinutes));
                await VerifyAsync(pending.Token, replaceDraftKey);
                return;
            }
            Set(ConnectionState.Connected, selection.Id == null
                ? "New chat selected. It will be created with the first message. You can continue in tray. No message has been sent."
                : "Chat selection saved. You can continue in tray. Model exchange has not been verified yet.");
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || (State == ConnectionState.Error && (Recovery?.NeedsRecovery == true || _gameError != null)))
        {
            // The reset or browser failure already owns the visible status.
        }
        catch (OperationCanceledException) when (_pickerOperation == pending && !PickerOpen) { }
        catch (SavedChatUnavailableException ex)
        {
            ConnectionFailed(ConnectionState.Unavailable, ex.Message);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || conversation?.Pending != null)
            {
                ConnectionFailed(ConnectionState.ServiceError, "Exchange cancelled or timed out. Use Connect. No message will be resent."); return;
            }
            ConnectionFailed(ConnectionState.Error, _cancelledByUser
                ? "Connection check cancelled. Use Connect or open Sign in when ready. No message was sent."
                : "Connection check timed out. Use Connect or open Sign in to check the page manually. No message was sent.");
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            ConnectionFailed(services?.Pending != null || conversation?.Pending != null || ex is ServiceResponseException ? ConnectionState.ServiceError : ConnectionState.Error, "Connection failed: " + ex.Message);
        }
        finally
        {
            if (_pickerOperation == pending) _pickerOperation = null;
            FinishOperation();
            await DrainQueuedAsync();
        }
    }

    public async Task MonitorAsync()
    {
        if (!_connectionCommandsReady || _reconnecting) return;
        if (manageLifecycle) await PollGameAsync();
        if (Busy || _lifetime.IsCancellationRequested) return;
        if (manageLifecycle && _cleanupRequested && games?.Current == null && !PickerOpen) { await ContinueLifecycleAsync(); return; }
        if (Recovery?.NeedsRecovery == true || State is ConnectionState.ServiceError or ConnectionState.Error) return;
        var attachment = _attachmentId;
        var monitorGame = manageLifecycle && _gamePageReady && games?.Current != null && !PickerOpen;
        if (!monitorGame && !_initialized) return;
        // Share the operation gate with selection, refresh, and shutdown.
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int MonitorTimeoutSeconds = 8;
        pending.CancelAfter(TimeSpan.FromSeconds(MonitorTimeoutSeconds)); _operation = pending;
        if (PickerOpen) _pickerOperation = pending;
        try
        {
            if (!manageLifecycle) await PollGameAsync();
            var page = await (monitorGame ? Gameplay : browser).ReadAsync(pending.Token);
            if (pending.IsCancellationRequested || (monitorGame && attachment != _attachmentId)) return;
            var recovering = !_sessionAvailable;
            _sessionAvailable = page.State == "signedIn";
            if (!_sessionAvailable)
            {
                services?.Invalidate();
                if (monitorGame) _gamePageReady = false;
                if (manageLifecycle) HandshakeStatus = page.State is "signIn" or "verification" ? "Sign-in required" : "Not checked";
            }
            var waitingForTitle = Settings.ConversationTitlePending;
            if (_sessionAvailable) UpdateChats(page.Chats, page);
            if (monitorGame && Settings.ConversationTitlePending && _initialized && HandshakeReady)
            {
                var connectionPage = await browser.ReadAsync(pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                if (connectionPage.State == "signedIn") UpdateChats(connectionPage.Chats, connectionPage);
            }
            if (page.State == "verification")
                ConnectionFailed(ConnectionState.SignInRequired, "ChatGPT requires website verification. Open Sign in and complete it manually.");
            else if (page.State == "signIn" && State != ConnectionState.SignInRequired)
                ConnectionFailed(ConnectionState.SignInRequired, "ChatGPT sign-in expired. Open Settings to sign in again.");
            else if (page.State == "signedIn" && recovering && State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error)
            {
                browser.HideSignIn();
                Set(ConnectionState.ChooseChat, "Signed in. Select a chat or use Connect with the saved selection.");
            }
            else if (!PickerOpen && CanContinue && (page.State != "signedIn" ||
                page.Path.TrimEnd('/') != (Settings.ConversationId is { } id ? "/c/" + id : "")))
            {
                ConnectionFailed(ConnectionState.Unavailable, "The selected conversation is no longer available. Open Settings and use Connect.");
            }
            if (waitingForTitle && !Settings.ConversationTitlePending && HandshakeReady)
                await ReleaseConnectionIfIdleAsync();
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || _preparingExit || (monitorGame && attachment != _attachmentId)) { }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || ex is ServiceResponseException) ConnectionFailed(ConnectionState.ServiceError, "Service exchange interrupted. Use Connect. " + ex.Message);
            else
            {
                _sessionAvailable = false;
                ConnectionFailed(ConnectionState.Error, "The ChatGPT page could not be checked. Open Settings and use Connect.");
            }
        }
        finally
        {
            if (_pickerOperation == pending) _pickerOperation = null;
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
            var deadline = Environment.TickCount64 + OperationDrainTimeoutMs;
            while (HasActiveWork || _drainingQueued || _reconnecting)
            {
                if (Environment.TickCount64 >= deadline) throw new IOException("The current operation is still stopping. Please retry Exit.");
                await Task.Delay(OperationDrainPollIntervalMs);
            }
            if (conversation != null)
            {
                Set(State, "Saving local history before Exit…");
                await conversation.SaveHistoryAsync();
            }
        }
        catch { _preparingExit = false; Changed?.Invoke(); throw; }
    }
    public void Dispose()
    {
        _lifetime.Cancel();
        _operation?.Cancel();
        if (!manageLifecycle && games != null) games.Detached -= LegacySessionDetached;
        if (Recovery != null) Recovery.Failed -= BrowserFailed;
        if (services != null) services.ConversationAssigned -= AssignConversation;
        if (gameplayBrowser is IRecoverableBrowser gameRecovery) gameRecovery.Failed -= GameplayFailed;
        gameplayBrowser?.Dispose();
        conversation?.Dispose();
        browser.Dispose();
        _lifetime.Dispose();
    }
}

using System.Collections.ObjectModel;
using System.Text.Json;

internal sealed record ChatChoice(string Id, string Title)
{
    public override string ToString() => Title;
}

internal sealed record PageSnapshot(string State, ChatChoice[] Chats, string Path, bool Draft = false);
internal interface ISetupBrowser : IDisposable
{
    Task InitializeAsync(CancellationToken token);
    Task NavigateAsync(string url, CancellationToken token);
    Task<PageSnapshot> ReadAsync(CancellationToken token);
    void ShowSignIn();
    void HideSignIn();
}

internal enum ConnectionState { Starting, Checking, SignInRequired, SessionUnknown, ChooseChat, Connected, CheckingExchange, Ready, ServiceError, Unavailable, Error, Idle }

internal sealed partial class SetupController(ISetupBrowser browser, SettingsStore store, TimeSpan? recognitionTimeout = null,
    ServiceCoordinator? services = null, GameSessions? games = null, UserConversation? conversation = null, bool manageLifecycle = false,
    TimeSpan? handshakeTimeout = null, StartupTiming? startupTiming = null) : IDisposable
{
    const int OperationDrainTimeoutMs = 10_000;
    const int OperationDrainPollIntervalMs = 20;
    internal StartupTiming Timing { get; } = startupTiming ?? new();
    readonly CancellationTokenSource _lifetime = new();
    CancellationTokenSource? _operation;
    bool _initialized;
    bool _browserTouched;
    bool _sessionAvailable;
    bool _cancelledByUser;
    IRecoverableBrowser? Recovery => browser as IRecoverableBrowser;
    bool _reconnecting;
    bool _resettingHistory;
    bool _preparingExit;
    bool _settingsLoaded;
    public GameFoxSettings Settings { get; private set; } = new();
    public ConnectionState State { get; private set; } = ConnectionState.Starting;
    public string Message { get; private set; } = "Starting GameFox…";
    public ReadOnlyCollection<ChatChoice> Chats { get; private set; } = Array.AsReadOnly(Array.Empty<ChatChoice>());
    bool HasActiveWork => _operation != null || _resettingHistory || _releasingBrowser || conversation?.HistoryBusy == true;
    public bool Busy => HasActiveWork || _preparingExit;
    public bool CanSignIn => _initialized && !Busy && !_sessionAvailable &&
        State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error;
    public bool CanSelectChat => !Busy && (_sessionAvailable || State == ConnectionState.Unavailable);
    public bool HasServiceExchanges => services != null;
    public GameSessions? Games => games;
    public UserConversation? Conversation => conversation;
    public string AgentName => manageLifecycle && games?.Current != null && !HandshakeReady ? "agent" : services?.NameFor(Settings.ConversationId) ?? AgentIdentity.Fallback;
    public bool GameReady => State == ConnectionState.Ready && games?.Current is { } game && (services?.NeedsGame(Settings.ConversationId, game) == false || (manageLifecycle && BackgroundHandshake));
    public bool PreparingComposerImage { get; private set; }
    bool HasPendingComposerWork => PreparingComposerImage || conversation?.Waiting != null || conversation?.Pending != null;
    public bool CanChangeTextRender => _settingsLoaded && !HasPendingComposerWork && !_reconnecting &&
        !_resettingHistory && !_preparingExit && conversation?.HistoryBusy != true;
    public bool CanSend => !HasPendingComposerWork && !_reconnecting && (!Busy || CanQueueMessage) && Settings.OverlayEnabled && GameReady &&
        conversation?.Buffer.CanAppend != false && conversation?.ArchiveNotice == null;

    public void SetPreparingComposerImage(bool preparing)
    {
        if (PreparingComposerImage == preparing) return;
        PreparingComposerImage = preparing;
        Changed?.Invoke();
    }
    public bool CanReconnect => !_reconnecting && !_preparingExit;
    public bool CanContinue => State is ConnectionState.Connected or ConnectionState.Ready or ConnectionState.Idle;
    public event Action? Changed;
    public event Action? TextRenderChanging;
    public event Action? BrowserRecoveryStarted;

    void Set(ConnectionState state, string message)
    {
        Timing.Mark("connection_state", state.ToString());
        State = state; Message = message; Changed?.Invoke();
    }

    void UpdateChats(ChatChoice[] chats)
    {
        if (!Chats.SequenceEqual(chats)) Chats = Array.AsReadOnly((ChatChoice[])chats.Clone());
        if (manageLifecycle && chats.FirstOrDefault(c => c.Id == Settings.ConversationId) is { } active && active.Title != Settings.ConversationTitle)
        {
            SaveSelection(new(active.Id, active.Title));
        }
    }

    public async Task StartAsync()
    {
        if (Recovery != null) Recovery.Failed += BrowserFailed;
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
            Set(ConnectionState.Error, "Settings could not be loaded. " + ex.Message);
            return;
        }
        // A process restart never resumes a previous turn or searches remote history.
        // Retire only local ownership before inspecting sign-in and the selected page.
        if (HasUnresolvedWork)
        {
            await StopWaitingAsync("application_restart");
            if (HasUnresolvedWork) return;
        }
        await CheckAsync(Settings.SelectedChat);
        if (manageLifecycle) await ContinueLifecycleAsync();
        if (conversation?.RestartNotice is { } notice) Set(State, Message + " " + notice);
    }

    public Task RefreshAsync() => ReconnectAsync();
    public Task SelectAsync(string input)
    {
        if (Busy) return Task.CompletedTask;
        if (manageLifecycle && !CanUsePicker) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, "Use Reconnect before changing chats. The interrupted response will not be read."); return Task.CompletedTask; }
        var id = GameFoxSettings.ParseConversation(input);
        if (id == null) { Set(ConnectionState.Error, "Enter an ordinary ChatGPT conversation URL or ID."); return Task.CompletedTask; }
        if (services?.Pending is { MayHaveSent: true, ConversationId: { } pendingId } && id != pendingId)
        {
            Set(ConnectionState.ServiceError, "Use Reconnect before changing chats. The interrupted exchange will not be repeated."); return Task.CompletedTask;
        }
        return CheckAsync(new(id, Chats.FirstOrDefault(c => c.Id == id)?.Title ?? id));
    }
    public Task NewChatAsync()
    {
        if (Busy) return Task.CompletedTask;
        if (manageLifecycle && !CanUsePicker) return Task.CompletedTask;
        if (conversation?.Pending != null) { Set(ConnectionState.ServiceError, "Use Reconnect before starting another chat."); return Task.CompletedTask; }
        if (services?.Pending?.MayHaveSent == true)
        {
            Set(ConnectionState.ServiceError, "Use Reconnect before starting another chat."); return Task.CompletedTask;
        }
        return CheckAsync(new(null, "New chat"));
    }
    public void Cancel()
    {
        _cancelledByUser = true; _operation?.Cancel();
        if (!Busy && Recovery?.NeedsRecovery == true) ReportBrowserFailure();
    }

    void BrowserFailed()
    {
        if (_lifetime.IsCancellationRequested) return;
        _initialized = false;
        _sessionAvailable = false;
        services?.Invalidate();
        _operation?.Cancel();
        ReportBrowserFailure();
    }

    void ReportBrowserFailure() => Set(ConnectionState.Error,
        "Connection to ChatGPT was lost. Use Reconnect to restart the connection. No message will be resent.");

    void FinishOperation()
    {
        _operation = null;
        if (_lifetime.IsCancellationRequested) return;
        if (!_reconnecting && Recovery?.NeedsRecovery == true) ReportBrowserFailure();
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
        catch (Exception ex) { Set(ConnectionState.Error, "The sign-in window could not be opened. " + ex.Message); }
    }

    void SaveSelection(ChatSelection selection)
    {
        Settings = store.Save(Settings with
        {
            ConversationId = selection.Id,
            ConversationTitle = selection.Title,
            NewChatPending = selection.Id == null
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

    public void SetHandshakeTimeoutSeconds(int seconds)
    {
        if (Settings.HandshakeTimeoutSeconds == seconds) return;
        ApplySettings(Settings with { HandshakeTimeoutSeconds = seconds });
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
        if (Settings.ConversationId == id && !Settings.NewChatPending) return;
        var title = Chats.FirstOrDefault(c => c.Id == id)?.Title ?? (Settings.NewChatPending ? "New chat" : id);
        SaveSelection(new ChatSelection(id, title));
        conversation?.BindWaiting(id, AgentName);
    }

    async Task VerifyAsync(CancellationToken token)
    {
        if (services == null) return;
        if (conversation?.Pending != null || services.Pending != null)
            throw new IOException("A previous operation was interrupted. Reconnect before attaching again; its old response will not be read.");
        if (!manageLifecycle)
        {
            await VerifyLegacySessionAsync(token);
            return;
        }
        await services.CompleteEndingsAsync(token, ReportServiceProgress);
        await PollGameAsync();
        if (games?.Current is not { } activeGame || PickerOpen)
        {
            Set(ConnectionState.Connected, Settings.NewChatPending
                ? "New chat selected. It will be created when you attach to a game."
                : "Saved sign-in and selected chat verified. Attach to a game when ready.");
            return;
        }
        _handshakeContext = activeGame.ContextKey;
        Set(ConnectionState.Ready, "Ready. You can open chat or send a screenshot.");
        try
        {
            AssignConversation(await RunHandshakeAsync(activeGame, token));
        }
        finally
        {
            _handshakeContext = null;
        }
        Set(ConnectionState.Ready, "Ready. The game-session exchange completed.");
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

    async Task<string> RunHandshakeAsync(GameSession? game, CancellationToken token)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        ServicePhase phase = ServicePhase.Preparing;
        try
        {
            return await HandshakeDeadline.RunAsync(deadline => services!.VerifyAsync(Settings.ConversationId, game, deadline.Token,
                progress => { phase = progress.Phase; ReportServiceProgress(progress); }, deadline), token,
                handshakeTimeout ?? TimeSpan.FromSeconds(Settings.HandshakeTimeoutSeconds));
        }
        catch (Exception ex)
        {
            var request = services?.Pending;
            ConnectionFailureLog.WriteOnce(store.DataDirectory, ex, new(
                ex is HandshakeTimeoutException ? "handshake_timeout" : ex is OperationCanceledException ? "cancelled" : "transport_error",
                phase.ToString(), request?.Id, game == null ? "connection" : "game", elapsed.ElapsedMilliseconds,
                request?.MayHaveSent == true, request?.MessageId != null));
            throw;
        }
    }

    void ReportServiceProgress(ServiceProgress progress)
    {
        if (manageLifecycle && progress.Kind == "game") return;
        var check = progress.Kind == "game_end" ? "session-end report" : progress.Kind == "game" ? "game-session check" : "connection check";
        var message = progress.Phase switch
        {
            ServicePhase.Preparing => "Preparing the " + check + "…",
            ServicePhase.WaitingForSend => "Preparing the " + check + ": waiting for ChatGPT's Send button…",
            ServicePhase.Sending => "Sending the " + check + "…",
            ServicePhase.ConfirmingSubmission => "Confirming that ChatGPT received the " + check + "…",
            ServicePhase.WaitingForResponse => "The " + check + " was received. Waiting for ChatGPT's completed response…",
            _ => "Observing the current " + check + "…"
        };
        Set(ConnectionState.CheckingExchange, message);
    }

    public async Task<bool> AttachAsync(GameProcess process)
    {
        if (manageLifecycle) await PollGameAsync();
        if (Busy || _reconnecting || conversation?.Waiting != null || conversation?.Pending != null || games == null || !Settings.OverlayEnabled) return false;
        if (services?.Pending != null || (manageLifecycle && (PickerOpen || _cleanupRequested || conversation?.ArchiveNotice != null || !Settings.HasSelection || services?.HasEndings == true || _unsavedEnd != null)))
        {
            Set(ConnectionState.ServiceError, "Use Reconnect to clear the interrupted connection before attaching again."); return false;
        }
        try
        {
            _resettingHistory = true;
            games.Attach(process);
            _sessionChatScope = Settings.ConversationId ?? Guid.NewGuid().ToString("D");
            _handshakeContext = null; _cancelledQueuedNotice = null;
            services?.RefreshGameIdentity();
            if (conversation != null) await conversation.BeginSessionAsync();
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Set(ConnectionState.ServiceError, "Attachment failed: " + ex.Message); return false;
        }
        finally { _resettingHistory = false; }
        if (Settings.SelectedChat is { } selection) await CheckAsync(selection, allowExchange: true);
        if (manageLifecycle) await ContinueLifecycleAsync();
        return true;
    }

    public Task SendTextAsync(string text) =>
        string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : SubmitAsync(text, null);

    public Task SendImageAsync(string chat, string comment, ImageSelection image, Action? accepted = null) =>
        InteractionChat == chat && Recovery?.NeedsRecovery != true
            ? SubmitAsync(comment, image, accepted)
            : Task.CompletedTask;

    HistoryOrigin CurrentHistoryOrigin => new("ChatGPT Web", Game: games?.Current?.Name);
    Task SubmitAsync(string text, ImageSelection? image, Action? accepted = null)
    {
        if (!CanSend || conversation == null) return Task.CompletedTask;
        if (!CanQueueMessage) return SendOrdinaryAsync(text, image, accepted: accepted);
        conversation.WaitForHandshake(HistoryChat!, games!.Current!.ContextKey, text, image, accepted, CurrentHistoryOrigin);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    public async Task<bool> DiscardImageAsync()
    {
        if (Busy || Recovery?.NeedsRecovery == true || conversation?.Pending is not { ImageName: not null, MayHaveSent: false }) return false;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int DiscardDraftTimeoutSeconds = 10;
        pending.CancelAfter(TimeSpan.FromSeconds(DiscardDraftTimeoutSeconds)); _operation = pending; Changed?.Invoke();
        try
        {
            await conversation.DiscardImageAsync(pending.Token);
            Set(ConnectionState.Ready, "Unsent screenshot cancelled."); return true;
        }
        catch (Exception ex) { Set(ConnectionState.ServiceError, "Screenshot draft could not be removed. " + ex.Message); return false; }
        finally { FinishOperation(); }
    }

    async Task SendOrdinaryAsync(string text, ImageSelection? image, ChatTurn? preparedTurn = null, Action? accepted = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int OrdinaryExchangeTimeoutMinutes = 8;
        pending.CancelAfter(TimeSpan.FromMinutes(OrdinaryExchangeTimeoutMinutes)); _operation = pending; Changed?.Invoke();
        try
        {
            await conversation!.SendAsync(Settings.ConversationId!, text, pending.Token, image, preparedTurn, AgentName, accepted, CurrentHistoryOrigin);
            Set(ConnectionState.Ready, "Response complete.");
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _reconnecting || Recovery?.NeedsRecovery == true) { }
        catch (Exception ex)
        {
            Set(ConnectionState.ServiceError, "Response interrupted. Use Reconnect. The message will not be resent and its old response will not be read. " + ex.Message);
        }
        finally { FinishOperation(); }
        if (manageLifecycle) await ContinueLifecycleAsync();
    }

    async Task<PageSnapshot?> OpenPageAsync(string path, CancellationToken token)
    {
        if (!_initialized)
        {
            Set(ConnectionState.Checking, "Initializing the ChatGPT browser…");
            _browserTouched = true;
            await browser.InitializeAsync(token);
            _initialized = true;
        }
        browser.HideSignIn();
        Set(ConnectionState.Checking, "Opening the selected ChatGPT page…");
        await browser.NavigateAsync("https://chatgpt.com" + path, token);
        Set(ConnectionState.Checking, "Waiting for the ChatGPT session and message composer…");
        const int DefaultRecognitionTimeoutSeconds = 8;
        const int RecognitionPollIntervalMs = 500;
        var timeout = recognitionTimeout ?? TimeSpan.FromSeconds(DefaultRecognitionTimeoutSeconds);
        var recognition = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var page = await browser.ReadAsync(token);
            if (page.State != "loading") return page;
            if (recognition.Elapsed >= timeout) return null;
            await Task.Delay(RecognitionPollIntervalMs, token);
        }
    }

    async Task CheckAsync(ChatSelection? selection, bool allowExchange = false)
    {
        if (Busy) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int PageSetupTimeoutSeconds = 45;
        pending.CancelAfter(TimeSpan.FromSeconds(PageSetupTimeoutSeconds));
        _operation = pending;
        _cancelledByUser = false;
        _sessionAvailable = false;
        Set(ConnectionState.Checking, "Checking the ChatGPT session…");
        try
        {
            var path = selection?.Id is { } id ? "/c/" + id : "/";
            var page = await OpenPageAsync(path, pending.Token);
            if (page == null)
            {
                Set(ConnectionState.SessionUnknown, "GameFox could not recognize the ChatGPT session. Open Sign in to check the page manually, or use Reconnect. No message was sent.");
                return;
            }
            pending.Token.ThrowIfCancellationRequested();
            UpdateChats(page.Chats);
            if (page.State != "signedIn") services?.Invalidate();
            if (page.State == "signIn") { Set(ConnectionState.SignInRequired, "Sign in is required. Open the sign-in page, then finish sign-in and MFA yourself."); return; }
            if (page.State == "verification") { Set(ConnectionState.SignInRequired, "ChatGPT requires website verification. Open Sign in and complete it manually."); return; }
            if (page.State != "signedIn" || page.Path.TrimEnd('/') != path.TrimEnd('/'))
            {
                Set(ConnectionState.Unavailable, "This conversation is unavailable. Select another chat or use Reconnect."); return;
            }
            browser.HideSignIn();
            _sessionAvailable = true;
            if (selection == null) { Set(ConnectionState.ChooseChat, "Signed in. Select an existing chat or start a new chat."); return; }
            if (selection.Id == null && page.Draft && services?.Pending == null)
            {
                Set(ConnectionState.Unavailable, "The new-chat page contains a draft or attachment. It was preserved. Select an existing chat instead."); return;
            }
            services?.ChangeSelection(selection.Id);
            var title = page.Chats.FirstOrDefault(chat => chat.Id == selection.Id)?.Title ?? selection.Title;
            SaveSelection(selection with { Title = title });
            if (allowExchange && services != null && !PickerOpen)
            {
                const int ServiceVerificationTimeoutMinutes = 8;
                pending.CancelAfter(TimeSpan.FromMinutes(ServiceVerificationTimeoutMinutes));
                await VerifyAsync(pending.Token);
                return;
            }
            Set(ConnectionState.Connected, selection.Id == null
                ? "New chat selected. It will be created with the first message. You can continue in tray. No message has been sent."
                : "Chat selection saved. You can continue in tray. Model exchange has not been verified yet.");
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || (_reconnecting && allowExchange) || (!_reconnecting && Recovery?.NeedsRecovery == true))
        {
            // Shutdown cancels pending work without reopening UI or reporting an error.
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || conversation?.Pending != null)
            {
                Set(ConnectionState.ServiceError, "Exchange cancelled or timed out. Use Reconnect. No message will be resent."); return;
            }
            Set(ConnectionState.Error, _cancelledByUser
                ? "Connection check cancelled. Use Reconnect or open Sign in when ready. No message was sent."
                : "Connection check timed out. Use Reconnect or open Sign in to check the page manually. No message was sent.");
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            Set(services?.Pending != null || conversation?.Pending != null || ex is ServiceResponseException ? ConnectionState.ServiceError : ConnectionState.Error, "Connection failed: " + ex.Message);
        }
        finally
        {
            FinishOperation();
            await DrainQueuedAsync();
        }
    }

    public async Task MonitorAsync()
    {
        if (_reconnecting) return;
        if (manageLifecycle) await PollGameAsync();
        if (Busy || _lifetime.IsCancellationRequested) return;
        if (manageLifecycle && _cleanupRequested && games?.Current == null && !PickerOpen) { await ContinueLifecycleAsync(); return; }
        if (Recovery?.NeedsRecovery == true || State is ConnectionState.ServiceError or ConnectionState.Error) return;
        if (!_initialized) return;
        // Share the operation gate with selection, refresh, and shutdown.
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        const int MonitorTimeoutSeconds = 8;
        pending.CancelAfter(TimeSpan.FromSeconds(MonitorTimeoutSeconds)); _operation = pending;
        try
        {
            if (!manageLifecycle) await PollGameAsync();
            var page = await browser.ReadAsync(pending.Token);
            var recovering = !_sessionAvailable;
            _sessionAvailable = page.State == "signedIn";
            if (!_sessionAvailable) services?.Invalidate();
            if (_sessionAvailable) UpdateChats(page.Chats);
            if (page.State == "verification")
                Set(ConnectionState.SignInRequired, "ChatGPT requires website verification. Open Sign in and complete it manually.");
            else if (page.State == "signIn" && State != ConnectionState.SignInRequired)
                Set(ConnectionState.SignInRequired, "ChatGPT sign-in expired. Open Settings to sign in again.");
            else if (page.State == "signedIn" && recovering && State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error)
            {
                browser.HideSignIn();
                Set(ConnectionState.ChooseChat, "Signed in. Select a chat or use Reconnect with the saved selection.");
            }
            else if (CanContinue && (page.State != "signedIn" ||
                page.Path.TrimEnd('/') != (Settings.ConversationId is { } id ? "/c/" + id : "")))
            {
                Set(ConnectionState.Unavailable, "The selected conversation is no longer available. Open Settings and use Reconnect.");
            }
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            if (services?.Pending != null || ex is ServiceResponseException) Set(ConnectionState.ServiceError, "Service exchange interrupted. Use Reconnect. " + ex.Message);
            else
            {
                _sessionAvailable = false;
                Set(ConnectionState.Error, "The ChatGPT page could not be checked. Open Settings and use Reconnect.");
            }
        }
        finally { FinishOperation(); await DrainQueuedAsync(); }
        if (manageLifecycle) await ContinueLifecycleAsync();
    }

    public async Task PrepareExitAsync()
    {
        _preparingExit = true;
        _operation?.Cancel();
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
        conversation?.Dispose();
        browser.Dispose();
        _lifetime.Dispose();
    }
}

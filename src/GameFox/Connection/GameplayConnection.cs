// All transitions run on the application's UI context. Each Attach captures the
// readiness task for its connection and owns a separately cancellable page load.
internal sealed partial class SetupController
{
    const int GameplayPageTimeoutSeconds = 45;
    ISetupBrowser Gameplay => gameplayBrowser ?? browser;
    bool GameplayNeedsRecovery => (Gameplay as IRecoverableBrowser)?.NeedsRecovery == true;
    TaskCompletionSource<bool> _connectionReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    CancellationTokenSource? _gameSetup;
    bool _connecting, _gameTouched, _gamePageReady, _releasingGame;
    string? _gameError;
    public string HandshakeStatus { get; private set; } = "Not checked";
    public bool ChatPickerOpen => PickerOpen;

    public Task ConnectAsync() => CanConnect ? RestartConnectionAsync() : Task.CompletedTask;

    async Task StartConnectionAsync(bool explicitNewChat = false)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connectionReady = ready;
        _connecting = true;
        _connectionActive = true;
        services?.Invalidate();
        HandshakeStatus = Settings.HasSelection ? "Checking…" : "Select a chat";
        try
        {
            await CheckAsync(Settings.SelectedChat, allowExchange: Settings.HasSelection, explicitNewChat: explicitNewChat);
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            var verified = _connectionActive && services?.IsVerified(Settings.ConversationId) == true;
            if (!verified) _connectionActive = false;
            HandshakeStatus = verified ? "Verified · " + services!.NameFor(Settings.ConversationId) : State switch
            {
                ConnectionState.SignInRequired => "Sign-in required",
                ConnectionState.ChooseChat => "Select a chat",
                ConnectionState.Unavailable when Message == SavedChatUnavailableException.Guidance => "Chat not found",
                _ => "Failed · " + Message
            };
            await ReleaseConnectionIfIdleAsync();
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            if (verified && _connectionActive)
            {
                ready.TrySetResult(true);
                Set(games?.Current == null ? ConnectionState.Idle : ConnectionState.Connected,
                    games?.Current == null ? "Connected. Ready for attachment." : "Connected. Opening the gameplay chat…");
            }
            else if (State == ConnectionState.Error) HandshakeStatus = "Failed · " + Message;
        }
        finally
        {
            ready.TrySetResult(false);
            _connecting = false;
            Changed?.Invoke();
        }
        await DrainQueuedAsync();
    }

    async Task PrepareGameplayAsync(string attachment)
    {
        if (attachment != _attachmentId || _reconnecting || _preparingExit) return;
        var connection = _connectionReady.Task;
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _gameSetup = setup;
        try
        {
            _gameTouched = true;
            using (var opening = CancellationTokenSource.CreateLinkedTokenSource(setup.Token))
            {
                opening.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
                await Gameplay.InitializeAsync(opening.Token);
            }
            if (!await connection.WaitAsync(setup.Token)) return;
            setup.Token.ThrowIfCancellationRequested();
            var path = "/c/" + Settings.ConversationId;
            setup.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
            Gameplay.HideSignIn();
            await Gameplay.NavigateAsync("https://chatgpt.com" + path, setup.Token);
            var page = await RecognizePageAsync(Gameplay, setup.Token);
            setup.Token.ThrowIfCancellationRequested();
            if (attachment != _attachmentId || !_connectionActive) return;
            if (page?.State != "signedIn" || page.Path.TrimEnd('/') != path)
                throw new IOException("The selected gameplay chat is unavailable. Open Settings and use Connect.");
            _gamePageReady = true;
            Set(ConnectionState.Ready, "Ready. The gameplay chat is available.");
        }
        catch (Exception) when (_preparingExit || _reconnecting || !_connectionActive || _lifetime.IsCancellationRequested || attachment != _attachmentId) { }
        catch (Exception ex)
        {
            ReportGameplayFailure("Gameplay browser failed. " + ex.Message);
        }
        finally
        {
            _gameSetup = null;
            Changed?.Invoke();
            await DrainQueuedAsync();
            await ContinueLifecycleAsync();
        }
    }

    async Task ReleaseGameplayAsync()
    {
        if (!_gameTouched) return;
        _gamePageReady = false;
        _releasingGame = true;
        try
        {
            if (Gameplay is IIdleBrowser idle) await idle.ReleaseAsync(_lifetime.Token);
            _gameTouched = false;
        }
        finally { _releasingGame = false; Changed?.Invoke(); }
    }

    void GameplayFailed() => ReportGameplayFailure("The gameplay browser stopped. Open Settings and use Connect.");

    void ReportGameplayFailure(string reason)
    {
        if (_lifetime.IsCancellationRequested || _preparingExit || _reconnecting) return;
        _gameError = reason;
        _gameSetup?.Cancel();
        _operation?.Cancel();
        conversation?.SetWaitingError("Not sent. The gameplay browser failed.");
        ConnectionFailed(ConnectionState.Error, _gameError);
    }
}

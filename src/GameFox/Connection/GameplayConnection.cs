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

    public Task ConnectAsync() => RestartConnectionAsync(keepAttachment: true);

    async Task StartConnectionAsync()
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connectionReady = ready;
        _connecting = true;
        services?.Invalidate();
        HandshakeStatus = Settings.HasSelection ? "Checking…" : "Select a chat";
        try
        {
            await CheckAsync(Settings.SelectedChat, allowExchange: Settings.HasSelection);
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            var verified = services?.IsVerified(Settings.ConversationId) == true;
            HandshakeStatus = verified ? "Verified · " + services!.NameFor(Settings.ConversationId) : State switch
            {
                ConnectionState.SignInRequired => "Sign-in required",
                ConnectionState.ChooseChat => "Select a chat",
                _ => "Failed · " + Message
            };
            await ReleaseConnectionIfIdleAsync();
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            if (verified && State != ConnectionState.Error)
            {
                ready.TrySetResult(true);
                if (_gameError != null && games?.Current != null) Set(ConnectionState.Error, _gameError);
                else Set(games?.Current == null ? ConnectionState.Idle : ConnectionState.Connected,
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
            if (attachment != _attachmentId) return;
            if (page?.State != "signedIn" || page.Path.TrimEnd('/') != path)
                throw new IOException("The selected gameplay chat is unavailable. Open Settings and reconnect.");
            _gamePageReady = true;
            Set(ConnectionState.Ready, "Ready. The gameplay chat is available.");
        }
        catch (Exception) when (_preparingExit || _reconnecting || _lifetime.IsCancellationRequested || attachment != _attachmentId) { }
        catch (Exception ex)
        {
            _gameError = "Gameplay browser failed. " + ex.Message;
            if (!_connecting) Set(ConnectionState.Error, _gameError);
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

    void GameplayFailed()
    {
        if (_lifetime.IsCancellationRequested || _preparingExit || _reconnecting) return;
        _gamePageReady = false;
        _gameError = "The gameplay browser stopped. Open Settings and reconnect.";
        _gameSetup?.Cancel();
        if (conversation?.Pending != null) _operation?.Cancel();
        conversation?.SetWaitingError("Not sent. The gameplay browser failed.");
        Set(ConnectionState.Error, _gameError);
    }
}

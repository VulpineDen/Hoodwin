// All transitions run on the application's UI context. Each Attach captures the
// readiness task for its connection and owns a separately cancellable page load.
internal sealed partial class SetupController
{
    const int GameplayPageTimeoutSeconds = 45;
    IDestinationChannel Gameplay => provider.Gameplay;
    bool GameplayNeedsRecovery => Gameplay.NeedsRecovery;
    TaskCompletionSource<bool> _connectionReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    CancellationTokenSource? _gameSetup;
    bool _connecting, _gameTouched, _gamePageReady, _releasingGame;
    UiMessage? _gameError;
    string? _accessibleChat;
    UiMessage handshakeNotice = UiMessage.Resource("NotChecked");
    public string HandshakeStatus => (_handshakeWarning ?? handshakeNotice).ToString();
    public bool ChatPickerOpen => PickerOpen;
    internal event Action? ConnectionVerified;

    public Task ConnectAsync() => CanConnect ? RestartConnectionAsync() : Task.CompletedTask;

    async Task StartConnectionAsync(ChatSelection? confirmed = null)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connectionReady = ready;
        _connecting = true;
        _accessibleChat = null;
        _connectionActive = true;
        services?.Invalidate();
        handshakeNotice = Settings.HasSelection ? UiMessage.Resource("Checking") : UiMessage.Resource("SelectHandshakeChat");
        try
        {
            var selection = Settings.SelectedChat;
            if (selection != null && provider is HermesProvider or OpenClawProvider && confirmed?.ReasoningEffort is { } effort)
                selection = selection with { ReasoningEffort = effort };
            await CheckAsync(selection, allowExchange: Settings.HasSelection, explicitNewChat: confirmed is { Id: null });
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            var verified = !AttemptCancelled && _connectionActive && services?.IsVerified(Settings.ConversationId) == true;
            if (!verified) _connectionActive = false;
            handshakeNotice = verified ? UiMessage.Resource("CheckVerified", services!.NameFor(Settings.ConversationId)) : State switch
            {
                ConnectionState.SignInRequired => UiMessage.Resource("NeedSignIn"),
                ConnectionState.ChooseChat => UiMessage.Resource("SelectHandshakeChat"),
                ConnectionState.Unavailable when Message == SavedChatUnavailableException.Guidance => UiMessage.Resource("ChatNotFound"),
                _ => UiMessage.Resource("FailureDetail", CurrentMessage)
            };
            await ReleaseConnectionIfIdleAsync();
            if (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) return;
            if (verified && _connectionActive && !AttemptCancelled && ready == _connectionReady)
            {
                _accessibleChat = Settings.ConversationId;
                if (_attempt != null)
                {
                    _attempt.Verified = true;
                    _attempt = null;
                }
                ready.TrySetResult(true);
                Set(games?.Current == null ? ConnectionState.Idle : _gamePageReady ? ConnectionState.Ready : ConnectionState.Connected);
                if (!EndingApplication && !AttemptCancelled && ready == _connectionReady && HandshakeReady)
                    ConnectionVerified?.Invoke();
            }
            else if (State == ConnectionState.Error) handshakeNotice = UiMessage.Resource("FailureDetail", CurrentMessage);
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
            // The composer can accept its first Send while the page or connection is pending.
            Changed?.Invoke();
            if (provider.RetainsConnectionForGameplay && !await connection.WaitAsync(setup.Token)) return;
            using (var opening = CancellationTokenSource.CreateLinkedTokenSource(setup.Token))
            {
                opening.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
                await Gameplay.InitializeAsync(opening.Token);
            }
            if (!await connection.WaitAsync(setup.Token)) return;
            setup.Token.ThrowIfCancellationRequested();
            setup.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
            var page = await Gameplay.OpenAsync(Settings.Scope, Settings.ConversationId, setup.Token);
            setup.Token.ThrowIfCancellationRequested();
            if (attachment != _attachmentId || !_connectionActive) return;
            if (page?.State != "signedIn" || !page.Matches(Settings.ConversationId))
                throw UiMessage.Resource("NoGameplayChat").AsException(text => new IOException(text));
            _gamePageReady = true;
            Set(ConnectionState.Ready);
        }
        catch (Exception) when (_preparingExit || _reconnecting || !_connectionActive || _lifetime.IsCancellationRequested || attachment != _attachmentId) { }
        catch (Exception ex)
        {
            ReportGameplayFailure(UiMessage.WithDetail("GameplayFailed", ex));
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
            if (!provider.RetainsConnectionForGameplay) await Gameplay.ReleaseAsync(_lifetime.Token);
            _gameTouched = false;
        }
        finally { _releasingGame = false; Changed?.Invoke(); }
    }

    void GameplayFailed() => ReportGameplayFailure(UiMessage.Resource("GameplayHalted"));

    void ReportGameplayFailure(UiMessage reason)
    {
        if (_lifetime.IsCancellationRequested || _preparingExit || _reconnecting) return;
        _gameError = reason;
        _gameSetup?.Cancel();
        _operation?.Cancel();
        conversation?.SetWaitingError(UiMessage.Resource("WaitingGameFailed"));
        ConnectionFailed(ConnectionState.Error, reason);
    }
}

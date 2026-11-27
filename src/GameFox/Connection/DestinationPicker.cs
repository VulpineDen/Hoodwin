internal sealed partial class SetupController
{
    IDestinationChannel? _pickerChannel;
    ITransportProvider? _pickerProvider;
    ProviderScope? _pickerScope;
    CancellationTokenSource? _pickerOperation;
    Task _pickerLoad = Task.CompletedTask;
    Task _pickerClose = Task.CompletedTask;
    long _pickerRevision;
    bool PickerOpen { get; set; }
    public bool CanOpenChatPicker => _connectionCommandsReady && !_reconnecting && !_preparingExit && !_resettingHistory &&
        !_recoveryStopPending && (_connecting || services?.Pending == null && services?.HasEndings != true);
    public string PickerMessage { get; private set; } = "";
    public bool PickerReady { get; private set; }
    public bool PickerSignInRequired { get; private set; }
    public bool PickerBusy => _pickerOperation != null;
    public IReadOnlyList<ProviderAgent> PickerAgents { get; private set; } = [];
    public IReadOnlyList<ChatChoice> PickerChats { get; private set; } = [];
    public ProviderScope PickerScope => _pickerScope ?? Settings.Scope;

    public string? ParsePickerInput(string input) => _pickerProvider?.ParseConversationId(input);
    public void SignInToPicker()
    {
        if (!PickerSignInRequired) return;
        try { _pickerChannel?.ShowSignIn(); }
        catch (Exception ex) { PickerMessage = ex.Message; Changed?.Invoke(); }
    }

    public Task OpenChatPickerAsync() => BrowseAsync(Providers.Any(item => item.DefaultScope.ProviderId == PickerScope.ProviderId)
        ? PickerScope : provider.DefaultScope);

    public async Task BrowseAsync(ProviderScope scope)
    {
        if (!CanOpenChatPicker || PickerBusy) return;
        var revision = ++_pickerRevision;
        PickerOpen = true;
        var selected = providers.Resolve(scope);
        if (_pickerProvider != null && _pickerProvider != selected) await ReleasePickerChannelAsync();
        await _pickerClose;
        if (revision != _pickerRevision || !CanOpenChatPicker || PickerBusy) return;
        _pickerProvider = selected;
        _pickerScope = scope;
        _pickerChannel ??= selected.OpenPicker();
        _pickerLoad = LoadPickerAsync(selected, _pickerChannel, scope);
        await _pickerLoad;
    }

    Task MonitorPickerAsync()
    {
        if (_pickerChannel == null || _pickerProvider == null || PickerBusy || (!PickerReady && !PickerSignInRequired))
            return Task.CompletedTask;
        return _pickerLoad = LoadPickerAsync(_pickerProvider, _pickerChannel, PickerScope, poll: true);
    }

    async Task LoadPickerAsync(ITransportProvider selected, IDestinationChannel channel, ProviderScope scope, bool poll = false)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
        var token = operation.Token;
        _pickerOperation = operation;
        if (!poll)
        {
            PickerReady = PickerSignInRequired = false;
            PickerChats = [];
            PickerMessage = "Loading conversations…";
            Changed?.Invoke();
        }
        try
        {
            DestinationView? view;
            if (poll) view = await channel.ReadAsync(token);
            else
            {
                await channel.InitializeAsync(token);
                var agents = await selected.ListAgentsAsync(channel, scope, token);
                token.ThrowIfCancellationRequested();
                PickerAgents = agents;
                if (agents.Count != 0 && !agents.Any(agent => agent.Id == scope.AgentId))
                {
                    if (agents.Count != 1) { PickerMessage = "Select an agent or profile."; return; }
                    _pickerScope = scope = scope with { AgentId = agents[0].Id };
                }
                view = await channel.OpenAsync(scope, null, token);
            }
            token.ThrowIfCancellationRequested();
            // A manual sign-in can pass through a loading page between timer ticks.
            if (poll && view?.State == "loading") return;
            PickerReady = view?.State == "signedIn";
            if (PickerReady && PickerSignInRequired) channel.HideSignIn();
            PickerSignInRequired = view?.State is "signIn" or "verification";
            var chats = PickerReady ? view!.Chats : [];
            if (!PickerChats.SequenceEqual(chats)) PickerChats = chats;
            PickerMessage = PickerReady ? "Select an existing chat or start a new chat." :
                PickerSignInRequired ? "Complete sign-in, then refresh the list." : "Conversations are unavailable. Refresh to try again.";
        }
        catch (Exception) when (channel != _pickerChannel || _lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            PickerReady = false;
            PickerMessage = "Could not load conversations. " + ex.Message;
        }
        finally
        {
            if (_pickerOperation == operation) _pickerOperation = null;
            Changed?.Invoke();
        }
    }

    Task SelectForConnectionAsync(string input)
    {
        var id = ParsePickerInput(input);
        if (id == null) return Task.CompletedTask;
        return ReplaceSelectionAsync(new(id, PickerChats.FirstOrDefault(c => c.Id == id)?.Title ?? id, PickerScope));
    }

    async Task ReplaceSelectionAsync(ChatSelection selection)
    {
        if (!CanSelectChat) return;
        selection = selection with { Scope = PickerScope };
        var same = selection.Scope == Settings.Scope && selection.Id != null &&
            selection.Id == Settings.ConversationId && (_connectionActive || HandshakeReady);
        if (same) await CloseChatPickerAsync();
        else await RestartConnectionAsync(selection);
    }

    public Task CloseChatPickerAsync()
    {
        PickerOpen = false;
        _pickerRevision++;
        return ReleasePickerChannelAsync();
    }

    Task ReleasePickerChannelAsync()
    {
        if (_pickerChannel is not { } channel) return _pickerClose;
        _pickerChannel = null;
        _pickerProvider = null;
        _pickerScope = null;
        _pickerOperation?.Cancel();
        PickerReady = PickerSignInRequired = false;
        PickerAgents = [];
        PickerChats = [];
        PickerMessage = "";
        _pickerClose = ReleasePickerAsync(channel, _pickerLoad);
        Changed?.Invoke();
        return _pickerClose;
    }

    async Task ReleasePickerAsync(IDestinationChannel channel, Task load)
    {
        try
        {
            await load;
            await channel.ReleaseAsync(_lifetime.Token);
        }
        catch (Exception ex) { PickerMessage = "Could not release the selection window. " + ex.Message; }
        finally { channel.Dispose(); }
    }
}

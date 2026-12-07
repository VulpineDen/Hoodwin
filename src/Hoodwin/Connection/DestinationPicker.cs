internal sealed partial class SetupController
{
    IDestinationChannel? _pickerChannel;
    ITransportProvider? _pickerProvider;
    ProviderScope? _pickerScope;
    CancellationTokenSource? _pickerOperation;
    Task _pickerLoad = Task.CompletedTask;
    Task _pickerClose = Task.CompletedTask;
    long _pickerRevision;
    string? _webChatToVerify;
    ChatChoice? _verifiedUnlistedWebChat;
    bool PickerOpen { get; set; }
    public bool CanOpenChatPicker => _launcherOwnsSelection ? CanEditDestination :
        _connectionCommandsReady && !_reconnecting && !_preparingExit && !_resettingHistory &&
        !_recoveryStopPending && (_connecting || Settings.ProvisionalCodexThread != null || ActiveClaw is { SessionChanged: true } ||
        services?.Pending == null && services?.HasEndings != true);
    public string PickerMessage { get; private set; } = "";
    public bool PickerReady { get; private set; }
    internal bool PickerFailed { get; private set; }
    public bool PickerSignInRequired { get; private set; }
    internal bool PickerSignInCancelled { get; private set; }
    public bool PickerBusy => _pickerOperation != null;
    public IReadOnlyList<ProviderAgent> PickerAgents { get; private set; } = [];
    public IReadOnlyList<ChatChoice> PickerChats { get; private set; } = [];
    public ProviderScope PickerScope => _pickerScope ?? Settings.Scope;

    internal string? PickerProvisionalId => _pickerProvider is CodexProvider && PickerReady && PickerScope == Settings.Scope
        ? Settings.ProvisionalCodexThread : null;
    public string? ParsePickerInput(string input) => PickerProvisionalId is { } provisional && input == provisional ? provisional :
        _pickerProvider is CodexProvider or HermesProvider or OpenClawProvider
        ? PickerChats.FirstOrDefault(chat => chat.Id == input)?.Id : _pickerProvider?.ParseConversationId(input);
    public async Task SignInToPickerAsync()
    {
        if (SigningOut) return;
        if (PickerSignInRequired && _pickerChannel == null && _pickerScope is { } signedOutScope)
        {
            var revision = _pickerRevision + 1;
            await BrowseAsync(signedOutScope);
            if (revision != _pickerRevision) return;
        }
        if (SigningIn || _pickerChannel is not { } channel ||
            !(PickerSignInRequired || PickerFailed && _pickerProvider is ChatGptProvider)) return;
        PickerFailed = false;
        PickerSignInCancelled = false;
        PickerSignInRequired = true;
        SigningIn = true;
        Changed?.Invoke();
        try
        {
            if (_pickerProvider is CodexProvider local)
            {
                _pickerLoad = SignInCodexAsync(local, channel);
                await _pickerLoad;
                return;
            }
            if (channel is OpenClawChannel claw)
            {
                bool approved = await claw.SignInAsync();
                if (!approved && channel == _pickerChannel) PickerSignInCancelled = true;
                if (approved && PickerOpen && channel == _pickerChannel)
                    await (_pickerLoad = LoadPickerAsync(_pickerProvider!, channel, PickerScope));
                return;
            }
            bool completed = channel is HermesChannel hermes ? await hermes.SignInAsync() : await channel.ShowSignInAsync();
            if (channel != _pickerChannel) return;
            if (!completed && channel is HermesChannel) PickerSignInCancelled = true;
            if (_pickerProvider is not ChatGptProvider) SigningIn = false;
            if (completed && PickerOpen && channel == _pickerChannel)
            {
                var loginEndpoint = _pickerProvider is HermesProvider ? PickerScope.AccountOrEndpoint : null;
                var refreshRevision = _pickerRevision + 1;
                await OpenChatPickerAsync();
                if (_pickerRevision == refreshRevision && loginEndpoint == PickerScope.AccountOrEndpoint &&
                    PickerSignInRequired && _pickerChannel is HermesChannel checkedChannel)
                    PickerSignInFailed(checkedChannel, "Hermes still requires sign-in for this Webapp. Choose Sign in to try again.");
            }
        }
        catch (Exception ex)
        {
            if (channel == _pickerChannel)
            {
                PickerSignInFailed(channel, ex.Message);
                if (channel is OpenClawChannel { Authenticated: true }) PickerSignInRequired = false;
            }
        }
        finally
        {
            if (channel is OpenClawChannel && channel == _pickerChannel) SigningIn = false;
            Changed?.Invoke();
        }
    }

    void PickerSignInFailed(IDestinationChannel channel, string reason)
    {
        channel.HideSignIn();
        SigningIn = PickerReady = false;
        PickerFailed = PickerSignInRequired = true;
        PickerMessage = reason;
    }

    public Task OpenChatPickerAsync() => BrowseAsync(_pickerScope ?? Settings.PickerStartScope(
        Providers.Any(item => item.DefaultScope.ProviderId == Settings.Scope.ProviderId) ? Settings.Scope : provider.DefaultScope));

    void RememberPickerUrl(ProviderScope scope)
    {
        if (!_settingsLoaded) return;
        var next = Settings.RememberGatewayUrl(scope);
        if (next == Settings) return;
        try { Settings = store.Save(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { PickerMessage += " The Gateway URL could not be saved. " + ex.Message; }
    }

    public async Task BrowseAsync(ProviderScope scope, string? previousWebChat = null)
    {
        if (!CanOpenChatPicker || SigningIn || _attempt != null) return;
        var revision = ++_pickerRevision;
        PickerOpen = true;
        var selected = providers.Resolve(scope);
        if (_pickerProvider != null && (_pickerProvider != selected || PickerFailed || PickerBusy || selected is CodexProvider or HermesProvider or OpenClawProvider)) await ReleasePickerChannelAsync();
        await _pickerClose;
        if (selected is ChatGptProvider) await _chatGptLogoutRelease;
        if (revision != _pickerRevision || !CanOpenChatPicker || PickerBusy) return;
        _pickerProvider = selected;
        _pickerScope = scope;
        _webChatToVerify = selected is ChatGptProvider && previousWebChat != null ? ChatGptProvider.ParseId(previousWebChat) : null;
        _verifiedUnlistedWebChat = null;
        _pickerChannel ??= selected.OpenPicker();
        _pickerLoad = LoadPickerAsync(selected, _pickerChannel, scope);
        await _pickerLoad;
    }

    Task MonitorPickerAsync()
    {
        if (_pickerChannel == null || _pickerProvider == null || _pickerProvider.RetainsConnectionForGameplay || PickerBusy || PickerFailed || (!PickerReady && !PickerSignInRequired))
            return Task.CompletedTask;
        return _pickerLoad = LoadPickerAsync(_pickerProvider, _pickerChannel, PickerScope, poll: true);
    }

    async Task LoadPickerAsync(ITransportProvider selected, IDestinationChannel channel, ProviderScope scope, bool poll = false)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
        var token = operation.Token;
        var activeTitleRevision = ActiveHermes?.TitleRevision;
        _pickerOperation = operation;
        if (!poll)
        {
            PickerFailed = PickerReady = PickerSignInRequired = false;
            PickerAgents = [];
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
                token.ThrowIfCancellationRequested();
                if (channel is CodexChannel { Scope: { } account }) _pickerScope = scope = account;
                var agents = await selected.ListAgentsAsync(channel, scope, token);
                token.ThrowIfCancellationRequested();
                PickerAgents = agents;
                if (agents.Count != 0 && !agents.Any(agent => agent.Id == scope.AgentId))
                    _pickerScope = scope = scope with { AgentId = agents[0].Id };
                view = channel is HermesChannel { Authenticated: true } && agents.Count == 0
                    ? new("unavailable", [], null, true, null) : await channel.OpenAsync(scope, null, token);
            }
            token.ThrowIfCancellationRequested();
            bool firstWebSnapshot = _launcherOwnsSelection && !PickerReady && selected is ChatGptProvider;
            ApplyPickerView(selected, channel, scope, view, poll, activeTitleRevision);
            if (selected is not ChatGptProvider web || view?.State != "signedIn" || !PickerReady) return;

            // ChatGPT can render a signed-in composer before it populates the sidebar.
            if (firstWebSnapshot && view.Chats.Length == 0)
            {
                Changed?.Invoke();
                view = await WaitForSidebarAsync(channel, view, token);
                token.ThrowIfCancellationRequested();
                ApplyPickerView(selected, channel, scope, view, poll, activeTitleRevision);
                if (!PickerReady || view.State != "signedIn") return;
            }
            if (_webChatToVerify is not { } previousId) return;
            if (!view.Chats.Any(chat => chat.Id == previousId))
            {
                Changed?.Invoke();
                var verified = await VerifyUnlistedWebChatAsync(web, previousId, token);
                token.ThrowIfCancellationRequested();
                view = await channel.ReadAsync(token);
                token.ThrowIfCancellationRequested();
                if (view.State == "signedIn") _verifiedUnlistedWebChat = verified;
                ApplyPickerView(selected, channel, scope, view, poll, activeTitleRevision);
            }
            if (view.State == "signedIn") _webChatToVerify = null;
        }
        catch (Exception) when (channel != _pickerChannel || _lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (SigningIn && channel is not OpenClawChannel { Authenticated: true }) { PickerSignInFailed(channel, ex.Message); return; }
            PickerFailed = true;
            PickerReady = false;
            PickerMessage = selected is HermesProvider && ex is System.Net.Http.HttpRequestException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                ? "Could not reach the Hermes Gateway Webapp. Check the server address and connection. " + ex.Message
                : selected is OpenClawProvider && ex is System.Net.WebSockets.WebSocketException or OperationCanceledException
                    ? "Could not reach the OpenClaw Gateway. Check the WebSocket address and connection."
                    : "Could not load conversations. " + ex.Message;
        }
        finally
        {
            if (_pickerOperation == operation) _pickerOperation = null;
            Changed?.Invoke();
        }
    }

    void ApplyPickerView(ITransportProvider selected, IDestinationChannel channel, ProviderScope scope,
        DestinationView? view, bool poll, long? activeTitleRevision)
    {
        if (SigningIn && selected is ChatGptProvider && !channel.SignInVisible)
        {
            SigningIn = false;
            if (view?.State != "signedIn")
            {
                PickerSignInCancelled = true;
                PickerSignInFailed(channel, "Sign-in window closed. Choose Sign in to try again.");
                return;
            }
        }
        // A manual sign-in can pass through a loading page between timer ticks.
        if (poll && view?.State == "loading") return;
        PickerReady = view?.State == "signedIn";
        if (PickerReady && PickerSignInRequired) { SigningIn = false; channel.HideSignIn(); }
        if (SigningIn && view?.State is not ("signedIn" or "signIn" or "verification"))
        {
            PickerSignInFailed(channel, view?.ErrorMessage ?? "The sign-in page reported an error. Choose Sign in to try again.");
            return;
        }
        PickerSignInRequired = view?.State is "signIn" or "verification";
        PickerFailed = !PickerReady && !PickerSignInRequired;
        var chats = PickerReady ? view!.Chats : [];
        if (selected is ChatGptProvider && _verifiedUnlistedWebChat is { } verified)
        {
            if (!PickerReady)
            {
                _webChatToVerify = verified.Id;
                _verifiedUnlistedWebChat = null;
            }
            else if (!chats.Any(chat => chat.Id == verified.Id)) chats = [.. chats, verified];
        }
        if (!PickerChats.SequenceEqual(chats)) PickerChats = chats;
        if (selected is HermesProvider && scope == Settings.Scope && Settings.ConversationId is { } id &&
            chats.FirstOrDefault(c => c.Id == id) is { } activeRow && !string.IsNullOrWhiteSpace(activeRow.Title) &&
            activeRow.Title != id && ActiveHermes?.TitleRevision == activeTitleRevision)
        {
            ActiveHermes?.RememberTitle(activeRow.Title);
            SaveHermesTitle(activeRow.Title);
        }
        PickerMessage = PickerReady ? "Select an existing chat or start a new chat." :
            PickerSignInRequired && channel is OpenClawChannel claw ? claw.AccessMessage :
            PickerSignInRequired && selected is CodexProvider ? "Sign in using the local Codex client, then refresh." :
            PickerSignInRequired && selected is HermesProvider ? "Sign in to load Hermes profiles and chats." :
            PickerSignInRequired ? "Complete sign-in, then refresh the list." :
            selected is HermesProvider && PickerAgents.Count == 0 ? "Signed in, but this Webapp has no accessible profiles." :
            "Conversations are unavailable. Refresh to try again.";
        if (PickerReady) RememberPickerUrl(scope);
    }

    static async Task<DestinationView> WaitForSidebarAsync(IDestinationChannel home, DestinationView view, CancellationToken token)
    {
        const int SidebarPollMilliseconds = 200;
        const int InitialSidebarPolls = 10;
        for (int attempt = 0; attempt < InitialSidebarPolls && view.State == "signedIn" && view.Chats.Length == 0; attempt++)
        {
            await Task.Delay(SidebarPollMilliseconds, token);
            view = await home.ReadAsync(token);
        }
        return view;
    }

    // Keep the authorized home page available while an off-sidebar link is checked.
    static async Task<ChatChoice?> VerifyUnlistedWebChatAsync(ChatGptProvider web, string id, CancellationToken token)
    {
        const int DirectLinkTimeoutSeconds = 12;
        using var picker = web.OpenPicker();
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
        lookup.CancelAfter(TimeSpan.FromSeconds(DirectLinkTimeoutSeconds));
        try
        {
            await picker.InitializeAsync(lookup.Token);
            var target = await picker.OpenAsync(web.DefaultScope, id, lookup.Token);
            return target is { State: "signedIn", WaitingForThread: false } && target.Matches(id)
                ? new(id, target.Title ?? id) : null;
        }
        catch (IOException) { return null; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    Task SelectForConnectionAsync(string input, CodexModelChoice? choice, string? reasoningEffort)
    {
        var id = ParsePickerInput(input);
        if (id == null) return Task.CompletedTask;
        var chat = PickerChats.FirstOrDefault(c => c.Id == id);
        return ReplaceSelectionAsync(new(id, chat?.Title ?? id, PickerScope, chat?.WorkingDirectory, choice, reasoningEffort, chat?.BackingSessionId));
    }

    async Task ReplaceSelectionAsync(ChatSelection selection)
    {
        if (!CanSelectChat) return;
        selection = selection with { Scope = PickerScope };
        var same = selection.Scope == Settings.Scope && selection.Id != null &&
            selection.Id == Settings.ConversationId && selection.BackingSessionId == Settings.OpenClawSessionId && (_connectionActive || HandshakeReady);
        if (same)
        {
            bool openClaw = PickerClaw != null;
            if ((openClaw || PickerUsesHermes) && selection.ReasoningEffort is { } effort)
            {
                if (!(openClaw ? CanSetClawEffort : CanSetHermesEffort))
                {
                    PickerMessage = "Finish the current operation before changing this chat's reasoning level.";
                    Changed?.Invoke();
                    return;
                }
                await CloseChatPickerAsync();
                if (openClaw) await SetClawEffortAsync(effort);
                else await SetHermesEffortAsync(effort);
            }
            else if (selection.ModelChoice is { } choice && choice != ChatModelChoice)
            {
                if (!CanChooseChatModel)
                {
                    PickerMessage = "Finish the current operation before changing this chat's model settings.";
                    Changed?.Invoke();
                    return;
                }
                await CloseChatPickerAsync();
                await SetChatModelAsync(choice);
            }
            else await CloseChatPickerAsync();
        }
        else await RestartConnectionAsync(selection);
    }

    public Task CloseChatPickerAsync()
    {
        PickerOpen = false;
        _pickerRevision++;
        return ReleasePickerChannelAsync();
    }

    internal Task InvalidatePickerAddressAsync()
    {
        if (!CanEditDestination) return Task.CompletedTask;
        _pickerRevision++;
        // Keep the launcher in selection mode while the player types a new address.
        PickerOpen = true;
        return ReleasePickerChannelAsync();
    }

    Task ReleasePickerChannelAsync()
    {
        if (_pickerChannel == null && _pickerProvider == null) return _pickerClose;
        var channel = DetachPickerChannel();
        if (channel != null) _pickerClose = ReleasePickerAsync(channel, _pickerLoad);
        Changed?.Invoke();
        return _pickerClose;
    }

    IDestinationChannel? DetachPickerChannel()
    {
        var channel = _pickerChannel;
        CancelCodexLogin();
        if (channel is OpenClawChannel or HermesChannel) channel.HideSignIn();
        _pickerChannel = null;
        _pickerProvider = null;
        _pickerScope = null;
        _pickerOperation?.Cancel();
        SigningIn = PickerFailed = PickerReady = PickerSignInRequired = false;
        PickerAgents = [];
        PickerChats = [];
        PickerMessage = "";
        return channel;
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

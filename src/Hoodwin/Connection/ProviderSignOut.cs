internal sealed partial class SetupController
{
    internal bool SigningOut { get; private set; }
    Task _chatGptLogoutRelease = Task.CompletedTask;

    internal bool CanSignOut(ITransportProvider? selected, ProviderScope? scope)
    {
        if (scope == null || selected is not (ChatGptProvider or HermesProvider or OpenClawProvider) ||
            scope.ProviderId != selected.DefaultScope.ProviderId || SigningOut || SigningIn || EndingApplication ||
            ConnectingFromLauncher || _reconnecting) return false;
        if (LauncherConnected) return selected == provider && scope.AccountOrEndpoint == Settings.Scope.AccountOrEndpoint;
        return CanEditDestination && selected == _pickerProvider && scope.AccountOrEndpoint == PickerScope.AccountOrEndpoint &&
            (PickerReady || HermesPicker is { Authenticated: true } || PickerClaw is { Authenticated: true });
    }

    internal Task SignOutAsync(ITransportProvider selected, ProviderScope scope) =>
        CanSignOut(selected, scope) ? SignOutSelectionAsync(selected, scope) : Task.CompletedTask;

    async Task SignOutSelectionAsync(ITransportProvider selected, ProviderScope scope)
    {
        bool disconnect = _connectionActive && selected == provider && scope.AccountOrEndpoint == Settings.Scope.AccountOrEndpoint;
        SigningOut = true;
        try
        {
            Changed?.Invoke();
            if (selected is ChatGptProvider) Timing.Mark("chatgpt_logout_requested");
            if (disconnect) await DisconnectForSignOutAsync();
            if (selected is ChatGptProvider web) await SignOutChatGptAsync(web);
            else
            {
                await CloseChatPickerAsync();
                switch (selected)
                {
                    case HermesProvider hermes: await hermes.ForgetSignInAsync(new Uri(scope.AccountOrEndpoint)); break;
                    case OpenClawProvider claw: claw.Channel.Access.ForgetSignIn(new Uri(scope.AccountOrEndpoint)); break;
                }
            }

            if (_launcherOwnsSelection)
            {
                if (selected == provider && scope.AccountOrEndpoint == Settings.Scope.AccountOrEndpoint)
                {
                    _accessibleChat = null;
                    _sessionAvailable = false;
                    handshakeNotice = UiMessage.Resource("NotChecked");
                    Set(ConnectionState.Disconnected, UiMessage.Resource("DisconnectedState"));
                }
                if (selected is HermesProvider or OpenClawProvider) scope = scope with { AgentId = null };
                PickerOpen = PickerSignInRequired = true;
                _pickerProvider = selected;
                _pickerScope = scope;
                pickerNotice = UiMessage.Resource("SignInSentence");
            }
            var draft = Settings.LauncherChoice(scope.ProviderId);
            if (draft == null || draft.Scope.AccountOrEndpoint == scope.AccountOrEndpoint)
            {
                var cleared = new ProviderDraft(scope, null, null);
                try { RememberLauncherChoice(cleared); }
                catch (Exception ex) when (_launcherOwnsSelection && ex is IOException or UnauthorizedAccessException)
                {
                    Settings = Settings.WithLauncherChoice(cleared);
                    PickerFailed = true;
                    pickerNotice = UiMessage.WithDetail("SignedOutUnsaved", ex);
                }
            }
        }
        finally { SigningOut = false; Changed?.Invoke(); }
    }

    async Task SignOutChatGptAsync(ChatGptProvider web)
    {
        ChatGptProvider.Channel picker;
        var load = Task.CompletedTask;
        if (_pickerProvider == web && _pickerChannel is ChatGptProvider.Channel existing)
        {
            PickerOpen = false;
            _pickerRevision++;
            load = _pickerLoad;
            DetachPickerChannel();
            picker = existing;
        }
        else
        {
            await CloseChatPickerAsync();
            await _chatGptLogoutRelease;
            picker = web.OpenPicker();
        }
        try
        {
            Changed?.Invoke();
            await load;
            await picker.SignOutAsync(_lifetime.Token);
        }
        finally
        {
            // The profile is still owned until release finishes. Its next use and app exit wait for cleanup.
            _chatGptLogoutRelease = ReleaseLogoutPickerAsync(picker);
        }
    }

    async Task ReleaseLogoutPickerAsync(ChatGptProvider.Channel picker)
    {
        await Task.Yield();
        try
        {
            using (picker) await picker.ReleaseAsync(_lifetime.Token);
            Timing.Mark("chatgpt_logout_cleanup_finished");
        }
        catch (Exception) { Timing.Mark("chatgpt_logout_cleanup_failed"); }
    }

    async Task DisconnectForSignOutAsync()
    {
        try { await DisconnectAsync(); }
        catch (Exception) { /* Continue with the selected account even if Disconnect throws. */ }
        if (State == ConnectionState.Disconnected) return;

        // A failed history save or release can leave a live transport behind.
        // Retire its resources while preserving all recovery journals.
        _connectionActive = _sessionAvailable = _initialized = false;
        _accessibleChat = null;
        handshakeNotice = UiMessage.Resource("NotChecked");
        try
        {
            if (games?.Current != null) ReleaseGameAttachment();
            await ReleaseGameplayAsync();
        }
        catch (Exception) { /* Continue retiring the connection. */ }
        try { await Connection.ReleaseAsync(_lifetime.Token); _browserTouched = false; }
        catch (Exception) { /* The provider can still clear its authorization. */ }
        Set(ConnectionState.Disconnected, UiMessage.Resource("DisconnectedState"));
    }
}

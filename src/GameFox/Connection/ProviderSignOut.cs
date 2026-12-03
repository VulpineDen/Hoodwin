internal sealed partial class SetupController
{
    internal bool SigningOut { get; private set; }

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
            if (disconnect) await DisconnectForSignOutAsync();
            await CloseChatPickerAsync();
            switch (selected)
            {
                case ChatGptProvider web: await web.ForgetSignInAsync(_lifetime.Token); break;
                case HermesProvider hermes: await hermes.ForgetSignInAsync(new Uri(scope.AccountOrEndpoint)); break;
                case OpenClawProvider claw: claw.Channel.Access.ForgetSignIn(new Uri(scope.AccountOrEndpoint)); break;
            }

            if (_launcherOwnsSelection)
            {
                if (selected == provider && scope.AccountOrEndpoint == Settings.Scope.AccountOrEndpoint)
                {
                    _accessibleChat = null;
                    _sessionAvailable = false;
                    HandshakeStatus = "Not checked";
                    Set(ConnectionState.Disconnected, "Disconnected.");
                }
                if (selected is HermesProvider or OpenClawProvider) scope = scope with { AgentId = null };
                PickerOpen = PickerSignInRequired = true;
                _pickerProvider = selected;
                _pickerScope = scope;
                PickerMessage = "Sign in required.";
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
                    PickerMessage = "Signed out. The cleared launcher choice could not be saved. " + ex.Message;
                }
            }
        }
        finally { SigningOut = false; Changed?.Invoke(); }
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
        HandshakeStatus = "Not checked";
        try
        {
            if (games?.Current != null) ReleaseGameAttachment();
            await ReleaseGameplayAsync();
        }
        catch (Exception) { /* Continue retiring the connection. */ }
        try { await Connection.ReleaseAsync(_lifetime.Token); _browserTouched = false; }
        catch (Exception) { /* The provider can still clear its authorization. */ }
        Set(ConnectionState.Disconnected, "Disconnected.");
    }
}

internal sealed partial class SetupController
{
    public bool HermesSelected => provider is HermesProvider;
    public bool PickerUsesHermes => _pickerProvider is HermesProvider;
    public HermesChannel? HermesPicker => _pickerChannel as HermesChannel;
    bool PickerMatchesActiveEndpoint => HermesSelected && PickerScope.AccountOrEndpoint == Settings.Scope.AccountOrEndpoint;
    bool signingOutHermes;
    bool SignOutActiveHermes => !ChatPickerOpen && LauncherConnected && ActiveHermes is { Authenticated: true };
    public bool CanSignOutHermes => !signingOutHermes && !SigningIn && !ConnectingFromLauncher &&
        (SignOutActiveHermes ? !Busy && !HasPendingComposerWork && !HasUnresolvedWork :
        HermesPicker is { Authenticated: true } && !PickerBusy && CanOpenChatPicker &&
        (!PickerMatchesActiveEndpoint || !Busy && !HasPendingComposerWork && !HasUnresolvedWork));
    public async Task SignOutHermesAsync()
    {
        if (!CanSignOutHermes) return;
        var active = SignOutActiveHermes;
        var hermes = (HermesProvider)(active ? provider : _pickerProvider!);
        var endpoint = new Uri((active ? Settings.Scope : PickerScope).AccountOrEndpoint);
        signingOutHermes = true;
        Changed?.Invoke();
        try
        {
            if (active || PickerMatchesActiveEndpoint && _connectionActive)
            {
                await DisconnectAsync();
                if (State != ConnectionState.Disconnected) throw new IOException("GameFox could not disconnect the active Hermes chat.");
            }
            else await CloseChatPickerAsync();
            await hermes.ForgetSignInAsync(endpoint);
            if (Settings.LauncherChoice(HermesProvider.Id) is { } draft && draft.Scope.AccountOrEndpoint == endpoint.AbsoluteUri)
                RememberLauncherChoice(new(draft.Scope, null, null));
        }
        finally { signingOutHermes = false; Changed?.Invoke(); }
    }

    public bool NewHermesEffortAvailable => _pickerChannel is HermesChannel { CanChooseEffort: true } && PickerReady;
    public HermesChannel? ActiveHermes => provider is HermesProvider hermes && hermes.Channel.SessionId != null &&
        hermes.Channel.Scope == Settings.Scope && hermes.Channel.SessionId == Settings.ConversationId ? hermes.Channel : null;
    public bool CanSetHermesEffort => !_launcherOwnsSelection && ActiveHermes?.CanChooseEffort == true && !Busy && !HasPendingComposerWork && HandshakeReady;

    void SaveHermesTitle(string title)
    {
        if (Settings.ConversationTitlePending || Settings.ConversationTitle != title)
            ApplySettings(Settings with { ConversationTitle = title, ConversationTitlePending = false });
    }

    public Task BrowseHermesAsync(string address)
    {
        if (!PickerUsesHermes) return Task.CompletedTask;
        if (HermesAccess.Endpoint(address) is not { } uri)
        {
            PickerMessage = HermesAccess.AddressGuidance;
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        return BrowseAsync(new(HermesProvider.Id, uri.AbsoluteUri, uri.AbsoluteUri == PickerScope.AccountOrEndpoint ? PickerScope.AgentId : null));
    }

    public async Task SetHermesEffortAsync(string effort)
    {
        if (!CanSetHermesEffort || ActiveHermes is not { } channel || !HermesProvider.ValidEffort(effort)) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
        _operation = operation;
        Changed?.Invoke();
        try { await channel.SetEffortAsync(effort, operation.Token); Set(State); }
        catch (Exception) when (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Set(State, "The Hermes reasoning level could not be confirmed. " + ex.Message); }
        finally { FinishOperation(); }
    }
}

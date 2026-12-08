internal sealed partial class SetupController
{
    CodexProvider? InstalledCodex => Providers.OfType<CodexProvider>().FirstOrDefault();
    public bool CodexSelected => provider is CodexProvider;
    public bool PickerUsesCodex => _pickerProvider is CodexProvider;
    public string CliStatus => InstalledCodex?.Cli.Status ?? "";
    public bool CliNeedsPath => InstalledCodex?.Cli.NeedsPath == true;
    internal CodexChannel? ChatModelChannel => provider is CodexProvider local && local.Channel.ThreadId is { } id &&
        id == Settings.ConversationId && local.Channel.Scope == Settings.Scope ? local.Channel : null;
    internal CodexModelChoice? ChatModelChoice => ChatModelChannel is { } channel
        ? Settings.CodexChatModels.GetValueOrDefault(Settings.Scope.AccountOrEndpoint + "/" + channel.ThreadId) ??
            (channel.CurrentModel is { } model ? new(model, channel.CurrentEffort) : null) : null;
    internal bool CanChooseChatModel => (!_launcherOwnsSelection || CanEditDestination) &&
        ChatModelChannel != null && !Busy && !HasPendingComposerWork && services?.Pending == null && !_reconnecting;
    internal string? VerifiedAgentName => HandshakeReady ? services?.NameFor(Settings.ConversationId) : null;
    internal CodexChannel? PickerModelChannel => PickerReady ? _pickerChannel as CodexChannel : null;

    CancellationTokenSource? _codexLogin;
    internal void CancelCodexLogin()
    {
        if (_codexLogin == null) return;
        _codexLogin.Cancel();
        _pickerOperation?.Cancel();
    }

    async Task SignInCodexAsync(CodexProvider local, IDestinationChannel channel)
    {
        using var login = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _codexLogin = login;
        try
        {
            await local.Cli.LoginAsync(login.Token);
            login.Token.ThrowIfCancellationRequested();
            await channel.ReleaseAsync(login.Token);
            login.Token.ThrowIfCancellationRequested();
            await LoadPickerAsync(local, channel, local.DefaultScope);
            login.Token.ThrowIfCancellationRequested();
            if (!PickerReady && !PickerFailed)
                PickerSignInFailed(channel, UiMessage.Resource("CodexLoggedOut"));
        }
        catch (OperationCanceledException) when (login.IsCancellationRequested)
        {
            if (channel == _pickerChannel)
            {
                PickerSignInCancelled = true;
                PickerSignInFailed(channel, UiMessage.Resource("CodexLoginCancelled"));
            }
        }
        finally { _codexLogin = null; SigningIn = false; }
    }

    internal CodexModelChoice? PickerChoice(string? id)
    {
        if (PickerModelChannel is not { Scope: { } scope } channel) return null;
        var chat = id == null ? null : PickerChats.FirstOrDefault(c => c.Id == id);
        var saved = Settings.CodexChatModels.GetValueOrDefault(scope.AccountOrEndpoint + "/" + id);
        if (chat?.Model is { } nativeModel)
        {
            var model = channel.FindModel(nativeModel);
            return new(model?.Name ?? nativeModel, chat.ReasoningEffort ?? model?.DefaultEffort);
        }
        if (chat != null && saved != null) return saved;
        var last = Settings.CodexModelDefaults.GetValueOrDefault(scope.AccountOrEndpoint);
        if (last == null && Settings.Scope == scope)
            last = Settings.CodexChatModels.GetValueOrDefault(scope.AccountOrEndpoint + "/" + Settings.ConversationId);
        if (last != null && channel.FindModel(last.Model) is { } available)
            return available.ChoiceFor(last.Effort);
        return channel.DefaultChoice;
    }

    internal async Task SetChatModelAsync(CodexModelChoice choice)
    {
        if (!CanChooseChatModel || ChatModelChannel is not { } channel || channel.FindModel(choice.Model) is not { } model ||
            choice.Effort != null && !model.Efforts.Contains(choice.Effort) || choice == ChatModelChoice) return;
        var checkName = model.Name != ChatModelChoice?.Model;
        using (var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
        {
            operation.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
            _operation = operation;
            Changed?.Invoke();
            try
            {
                await channel.UpdateModelAsync(choice, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                ApplySettings(Settings.WithCodexChoice(Settings.Scope.AccountOrEndpoint, Settings.ConversationId, choice));
            }
            catch (OperationCanceledException) when (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                ConnectionFailed(ConnectionState.Error, UiMessage.WithDetail("CodexModelApply", ex));
                return;
            }
            finally { FinishOperation(); }
        }
        if (checkName && !_reconnecting && !_preparingExit) await StartConnectionAsync();
    }
    void CliChanged() => Changed?.Invoke();

    public async Task SelectExecutableAsync(string path, bool inPicker)
    {
        if (_launcherOwnsSelection && (!inPicker || !CanEditDestination)) return;
        if (InstalledCodex is not { } local || !(inPicker ? PickerUsesCodex : CodexSelected)) return;
        var revision = _pickerRevision;
        try
        {
            await local.Cli.FindAsync(_lifetime.Token, path);
            if (inPicker && (!PickerOpen || revision != _pickerRevision || _launcherOwnsSelection && !CanEditDestination)) return;
            ApplySettings(Settings with { CodexExecutable = path });
            local.Cli.ManualPath = path;
            if (inPicker) await OpenChatPickerAsync();
            else await ConnectAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (inPicker && (!PickerOpen || revision != _pickerRevision)) return;
            if (inPicker) { pickerNotice = ex.Message; Changed?.Invoke(); }
            else ConnectionFailed(ConnectionState.Unavailable, ex.Message);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    async Task PersistCodexCreationAsync(string id, CancellationToken token)
    {
        var next = Settings with { ProvisionalCodexThread = id };
        if (_launcherOwnsSelection) next = next.RememberAssignedChat(id, null);
        if (next.CodexModelDefaults.TryGetValue(next.Scope.AccountOrEndpoint, out var choice))
            next = next.WithCodexChoice(next.Scope.AccountOrEndpoint, id, choice);
        ApplySettings(next);
        try { await IntroduceCreatedChatAsync(id, token); }
        finally
        {
            if (!token.IsCancellationRequested && !_reconnecting && !_preparingExit)
            {
                await ConfirmCodexCreationAsync(id, token);
                if (_attempt != null) _attempt.CreatedId = id;
            }
        }
    }

    // A fresh writer can resume a materialized thread even if its first answer
    // failed the handshake. The creating writer's in-memory ID proves less.
    async Task ConfirmCodexCreationAsync(string id, CancellationToken token)
    {
        var channel = (CodexChannel)Connection;
        channel.Exchanging = true;
        try
        {
            if (_browserTouched) await Connection.ReleaseAsync(token);
            _initialized = false;
            var view = await OpenDestinationAsync(id, token);
            token.ThrowIfCancellationRequested();
            if (view?.State != "signedIn" || !view.Matches(id)) throw UiMessage.Resource("ThreadUnavailable").AsException(text => new IOException(text));
            if (Settings.ProvisionalCodexThread != id)
                throw UiMessage.Resource("CodexProvisionalChanged").AsException(text => new IOException(text));
            if (view.Title != ServiceCoordinator.SuggestedTitle)
                await channel.NameNewThreadAsync(id, token);
            token.ThrowIfCancellationRequested();
            SaveSelection(new(id, ServiceCoordinator.SuggestedTitle, Settings.Scope, Settings.WorkingDirectory));
            conversation?.BindWaiting(id, AgentName);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            if (channel.NeedsRecovery) await channel.ReleaseAsync(CancellationToken.None);
            throw UiMessage.Resource("MessageDetail", UiMessage.Resource("CodexUncertainId", id),
                UiMessage.Resource("MessageDetail", UiMessage.From(ex), UiMessage.Resource("NoRepeatedInput"))).AsException(text => new DestinationUnavailableException(text));
        }
        finally { channel.Exchanging = false; }
    }
}

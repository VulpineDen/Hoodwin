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
    internal bool CanChooseChatModel => ChatModelChannel != null && !Busy && !HasPendingComposerWork && services?.Pending == null && !_reconnecting;
    internal string? VerifiedAgentName => HandshakeReady ? services?.NameFor(Settings.ConversationId) : null;
    internal CodexChannel? PickerModelChannel => PickerReady ? _pickerChannel as CodexChannel : null;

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
                ConnectionFailed(ConnectionState.Error, "Could not apply the Codex model settings. Press FOX IT! to check the chat. " + ex.Message);
                return;
            }
            finally { FinishOperation(); }
        }
        if (checkName && !_reconnecting && !_preparingExit) await StartConnectionAsync();
    }
    void CliChanged() => Changed?.Invoke();

    public async Task SelectExecutableAsync(string path, bool inPicker)
    {
        if (InstalledCodex is not { } local || !(inPicker ? PickerUsesCodex : CodexSelected)) return;
        var revision = _pickerRevision;
        try
        {
            await local.Cli.FindAsync(_lifetime.Token, path);
            if (inPicker && (!PickerOpen || revision != _pickerRevision)) return;
            ApplySettings(Settings with { CodexExecutable = path });
            local.Cli.ManualPath = path;
            if (inPicker) await OpenChatPickerAsync();
            else await ConnectAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (inPicker) { PickerMessage = ex.Message; Changed?.Invoke(); }
            else ConnectionFailed(ConnectionState.Unavailable, ex.Message);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    // A fresh writer can resume a materialized thread even if its first answer
    // failed the handshake. The creating writer's in-memory ID proves less.
    async Task ConfirmCodexCreationAsync(string id, CancellationToken token)
    {
        try
        {
            if (_browserTouched) await Connection.ReleaseAsync(token);
            _initialized = false;
            var view = await OpenDestinationAsync(id, token);
            token.ThrowIfCancellationRequested();
            if (view?.State != "signedIn" || !view.Matches(id)) throw new IOException("The thread is unavailable.");
            if (Settings.ProvisionalCodexThread != id || Connection is not CodexChannel channel)
                throw new IOException("The provisional Codex selection changed.");
            if (view.Title != ServiceCoordinator.SuggestedTitle)
                await channel.NameNewThreadAsync(id, token);
            token.ThrowIfCancellationRequested();
            SaveSelection(new(id, ServiceCoordinator.SuggestedTitle, Settings.Scope, Settings.WorkingDirectory));
            conversation?.BindWaiting(id, AgentName);
        }
        catch (IOException ex)
        {
            throw new DestinationUnavailableException("Codex chat creation is unconfirmed. " + ex.Message + " No new chat or input was repeated.");
        }
    }
}

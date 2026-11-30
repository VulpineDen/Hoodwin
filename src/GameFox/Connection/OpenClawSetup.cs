internal sealed partial class SetupController
{
    internal OpenClawChannel? PickerClaw => _pickerChannel as OpenClawChannel;
    internal OpenClawChannel? ActiveClaw => provider is OpenClawProvider claw ? claw.Channel : null;
    internal bool CanSetClawEffort => ActiveClaw is { CanEdit: true, CurrentReasoning.Levels.Length: > 0, SessionKey: not null } && HandshakeReady && !Busy && !HasPendingComposerWork;
    internal int DraftImageBudget
    {
        get
        {
            if (ActiveClaw is not { } channel) return ImageSelection.MaxBytes;
            if (games?.Current?.Name is not { Length: > 0 } game) return 0;
            return OpenClawPayload.ImageBudget(channel, GameMessagePrefix.Combine(GameMessagePrefix.ForProcess(game), conversation?.Draft ?? ""));
        }
    }

    internal Task BrowseClawAsync(string address)
    {
        if (_pickerProvider is not OpenClawProvider) return Task.CompletedTask;
        if (OpenClawAccess.Endpoint(address) is not { } uri)
        {
            PickerMessage = "Enter a Gateway WebSocket URL. Remote connections require wss://.";
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        return BrowseAsync(new(OpenClawProvider.Id, uri.AbsoluteUri, uri.AbsoluteUri == PickerScope.AccountOrEndpoint ? PickerScope.AgentId : null));
    }
    internal async Task SetClawEffortAsync(string effort)
    {
        if (!CanSetClawEffort || ActiveClaw is not { } channel) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(GameplayPageTimeoutSeconds));
        _operation = operation;
        Changed?.Invoke();
        try { await channel.ApplyEffortAsync(effort, operation.Token); Set(State); }
        catch (Exception) when (_reconnecting || _preparingExit || _lifetime.IsCancellationRequested) { }
        catch (Exception) when (channel.SessionChanged) { ConnectionFailed(ConnectionState.Unavailable, OpenClawChannel.Replaced().Message); }
        catch (Exception ex) { Set(State, "The OpenClaw reasoning level could not be confirmed. " + ex.Message); }
        finally { FinishOperation(); }
    }
}

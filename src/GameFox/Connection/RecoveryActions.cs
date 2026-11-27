using System.Text.Json;

// Explicit recovery actions never infer that an absent message was not delivered.
internal sealed partial class SetupController
{
    bool _recoveryStopPending;
    bool HasUnresolvedWork => services?.Pending != null || services?.HasEndings == true ||
        conversation?.Pending != null || conversation?.Waiting != null || _recoveryStopPending;
    public bool CanStopWaiting => !Busy && !_drainingQueued && HasUnresolvedWork;
    bool InspectGameplay => conversation?.Pending != null && _gameTouched;
    public bool CanOpenRecoveryBrowser => !Busy && (InspectGameplay ? !GameplayNeedsRecovery : _initialized && !Connection.NeedsRecovery) && HasUnresolvedWork;
    public string? LastRecoveryRecord { get; private set; }

    public void OpenRecoveryBrowser()
    {
        if (!CanOpenRecoveryBrowser) return;
        try { (InspectGameplay ? Gameplay : Connection).ShowSignIn(); }
        catch (Exception ex) { ConnectionFailed(ConnectionState.ServiceError, "The ChatGPT page could not be opened. " + ex.Message); }
    }

    public Task ReconnectAsync() => RestartConnectionAsync();

    public Task DisconnectAsync()
    {
        if (_disconnectRequested && _resetFinished != null) return _resetFinished.Task;
        if (!CanDisconnect) return Task.CompletedTask;
        if (_resetFinished == null) return RestartConnectionAsync(disconnect: true);
        // The current reset already owns cleanup. Let it finish without opening a browser.
        _disconnectRequested = true;
        var finished = _resetFinished.Task;
        Set(ConnectionState.Checking, "Disconnecting…");
        return finished;
    }

    async Task RestartConnectionAsync(ChatSelection? replacement = null, bool keepAttachment = false, bool disconnect = false)
    {
        if (!CanReconnect || _lifetime.IsCancellationRequested) return;
        var finished = _resetFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _disconnectRequested = disconnect;
        _connectionActive = !disconnect;
        HandshakeStatus = disconnect ? "Not checked" : "Checking…";
        _connectionReady.TrySetResult(false);
        services?.Invalidate();
        Cancel();
        Set(ConnectionState.Checking, disconnect ? "Disconnecting…" : "", settingsProgress: disconnect ? null : "Connecting…");
        try
        {
            if (replacement != null) ReleaseGameAttachment();
            await CloseChatPickerAsync();
            var drainUntil = Environment.TickCount64 + OperationDrainTimeoutMs;
            while (!_preparingExit && (HasActiveWork || _drainingQueued))
            {
                if (Environment.TickCount64 >= drainUntil)
                    throw new IOException("The previous operation is still stopping. Use Connect when it has stopped.");
                await Task.Delay(OperationDrainPollIntervalMs, _lifetime.Token);
            }
            if (_preparingExit) return;
            if (HasUnresolvedWork)
            {
                await StopWaitingAsync(replacement != null ? "destination_change" : _disconnectRequested ? "disconnect" : "reconnect");
                if (HasUnresolvedWork || _preparingExit)
                {
                    HandshakeStatus = "Failed · " + Message;
                    _connectionActive = false;
                    return;
                }
            }
            bool detach = _disconnectRequested || !keepAttachment;
            if (detach) await ResetGameSessionAsync(attachmentReleased: replacement != null);
            else
            {
                _attachmentId = null;
                _gamePageReady = false;
                _gameError = null;
            }
            if (_preparingExit) return;
            using (var reset = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
            {
                const int ReconnectBrowserResetTimeoutSeconds = 25;
                reset.CancelAfter(TimeSpan.FromSeconds(ReconnectBrowserResetTimeoutSeconds)); _operation = reset;
                try
                {
                    if (detach) BrowserRecoveryStarted?.Invoke();
                    await ReleaseGameplayAsync();
                    if (_initialized || _browserTouched || Connection.NeedsRecovery)
                    {
                        await Connection.ReleaseAsync(reset.Token);
                    }
                    _initialized = false;
                    _browserTouched = false;
                    _sessionAvailable = false;
                }
                finally { FinishOperation(); }
            }
            if (replacement != null)
            {
                SaveSelection(replacement);
                ActivateScope(Settings.Scope);
            }
            if (_disconnectRequested)
            {
                if (!detach) await ResetGameSessionAsync();
                _connectionActive = false;
                _gameError = null;
                HandshakeStatus = "Not checked";
                Set(ConnectionState.Disconnected, "Disconnected.");
                return;
            }
            if (games?.Current != null)
            {
                _attachmentId = Guid.NewGuid().ToString("N");
                _sessionChatScope = Settings.ConversationId ?? Guid.NewGuid().ToString("D");
            }
        }
        catch (Exception) when (_lifetime.IsCancellationRequested || _preparingExit) { return; }
        catch (Exception ex) { ConnectionFailed(ConnectionState.Error, (_disconnectRequested ? "Disconnect" : "Connect") + " stopped. " + ex.Message); return; }
        finally
        {
            _resetFinished = null;
            _disconnectRequested = false;
            finished.TrySetResult();
            if (!_connectionActive || _preparingExit) Changed?.Invoke();
        }
        if (_preparingExit) return;
        if (!manageLifecycle) { _connectionActive = false; await CheckAsync(Settings.SelectedChat); return; }
        var attachment = _attachmentId;
        var connection = StartConnectionAsync(explicitNewChat: replacement is { Id: null });
        if (attachment != null) await PrepareGameplayAsync(attachment);
        await connection;
    }

    public async Task StopWaitingAsync(string reason = "explicit_stop")
    {
        if (!CanStopWaiting) return;
        _resettingHistory = true; Changed?.Invoke();
        string? savedRecord = null;
        try
        {
            savedRecord = LastRecoveryRecord = await SaveRecoveryRecordAsync(reason);
            _recoveryStopPending = true;

            // Once its evidence is safe, revoke the waiting Send intent even if a
            // later journal commit fails. A subsequent Retry cannot dispatch it.
            conversation?.RetireWaiting("Not sent. Waiting was stopped; the message was not submitted.");
            // An uncertain introduction might already have created a remote chat.
            // A fresh picker decision is required if the permanent ID was never anchored.
            if (Settings.NewChatPending && services?.Pending is { Kind: "introduction", MayHaveSent: true, ConversationId: null })
                ApplySettings(Settings with { NewChatPending = false, ConversationTitle = null, ConversationTitlePending = false });

            // Both owners retain their own blocker if their atomic replacement
            // fails. The preserved combined record also covers a partial commit.
            services?.StopWaiting();
            conversation?.StopWaiting(changingDestination: reason == "destination_change");
            _recoveryStopPending = false;
            _attachmentId = null;
            _gamePageReady = false;
            _cleanupRequested = false;
            conversation?.RefreshPresentation();
            if (_gameTouched) Gameplay.HideSignIn();
            Connection.HideSignIn();
            if (!_reconnecting)
            {
                _connectionActive = false;
                HandshakeStatus = "Not checked";
            }
            Set(ConnectionState.Connected, "Waiting stopped. No message was resent. Use Connect when ready. Recovery record: " + savedRecord);
        }
        catch (Exception ex)
        {
            Set(ConnectionState.ServiceError, "Could not stop waiting completely. The remaining request is retained; retry this action. " +
                (savedRecord == null ? "" : "Recovery record: " + savedRecord + ". ") + ex.Message);
        }
        finally { _resettingHistory = false; Changed?.Invoke(); }
        if (State == ConnectionState.Connected && !_reconnecting && games?.Current != null)
            await ReleaseConnectionIfIdleAsync();
        if (!_reconnecting && State == ConnectionState.Connected && games?.Current == null)
        {
            var message = Message;
            if (_gameTouched)
            {
                _cleanupRequested = true;
                await ContinueLifecycleAsync();
            }
            await ReleaseConnectionIfIdleAsync();
            if (State == ConnectionState.Connected) Set(ConnectionState.Idle, message);
        }
    }

    async Task<string> SaveRecoveryRecordAsync(string reason)
    {
        var user = conversation?.Pending;
        var queued = conversation?.Waiting;
        var turns = conversation?.History.Where(t => t.Id == user?.Id || t.Id == queued?.Turn.Id).Distinct().ToArray() ?? [];
        bool excludeUser = user != null && (user.ExcludeFromHistory || turns.Any(turn => turn.Id == user.Id && turn.ArchiveExcluded));
        var folder = Path.Combine(store.DataDirectory, "recovery-records", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var snapshots = new List<object>();
        int imageIndex = 0;
        foreach (var turn in turns)
        {
            // A prior Clear history applies to stopped receipts too. Keep only
            // identity metadata for excluded turns, never a second transcript.
            bool excluded = turn.ArchiveExcluded || (user?.Id == turn.Id && user.ExcludeFromHistory);
            if (excluded)
            {
                snapshots.Add(new { turn.Id, turn.Chat, ExcludeFromHistory = true });
                continue;
            }
            (string Question, string Answer) text;
            string? textReadError = null;
            try { text = await conversation!.Buffer.ExportTextAsync(turn); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Losing a cache page must not create another recovery trap.
                // The original request is durable; retain any resident answer
                // and explicitly describe the unavailable response content.
                text = (user?.Id == turn.Id ? user.Text : turn.Text, turn.Response);
                textReadError = ex.Message;
            }
            var images = new List<object>();
            foreach (var item in (turn.SentImage == null ? turn.ResponseImages : new[] { turn.SentImage }.Concat(turn.ResponseImages)))
            {
                byte[]? bytes;
                string? imageReadError = null;
                try { bytes = await conversation!.Buffer.Images.ExportAsync(item); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    bytes = null; imageReadError = ex.Message;
                }
                string? imageFile = null;
                if (bytes != null)
                {
                    imageFile = "image-" + imageIndex++ + ".bin";
                    // Evidence writes deliberately remain outside the read
                    // fallback: no active receipt is cleared if a write fails.
                    WriteRecoveryFile(Path.Combine(folder, imageFile), bytes);
                }
                images.Add(new { item.Id, item.State, File = imageFile, ReadError = imageReadError });
            }
            snapshots.Add(new
            {
                turn.Id,
                turn.Chat,
                Text = text.Question,
                turn.GeneratedPrefix,
                Response = text.Answer,
                TextReadError = textReadError,
                turn.ResponseMarkdown,
                turn.GenerationComplete,
                turn.Submitted,
                turn.ImageName,
                Images = images
            });
        }
        const int RecoveryRecordVersion = 1;
        var record = new
        {
            Version = RecoveryRecordVersion,
            StoppedUtc = DateTime.UtcNow,
            Reason = reason,
            Outcome = "Interrupted locally; no remote receipt lookup, resend or successful delivery inferred.",
            PreviousRecord = LastRecoveryRecord,
            ServiceJournal = services?.RecoverySnapshot,
            UserRequest = excludeUser ? null : user,
            UserIdentity = user == null ? null : new { user.Id, user.ConversationId, user.MayHaveSent, user.MessageId, ExcludeFromHistory = excludeUser },
            QueuedRequest = queued == null ? null : new { queued.Turn.Id, queued.Context, Sent = false },
            Turns = snapshots
        };
        var path = Path.Combine(folder, "receipt.json");
        WriteRecoveryFile(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(record, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path);
        return path;
    }

    static void WriteRecoveryFile(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes); stream.Flush(flushToDisk: true);
    }
}

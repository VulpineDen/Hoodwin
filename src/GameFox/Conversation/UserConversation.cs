using System.Text.Json;

internal interface IUserBrowser
{
    Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token);
    Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token);
}

// The receipt journal and temporary completed-history store have separate lifetimes.
internal sealed record QueuedMessage(ChatTurn Turn, ImageSelection? Image, string Context);

internal sealed class UserConversation : IDisposable
{
    readonly IUserBrowser _browser;
    readonly string _path;
    readonly string _historyRoot;
    long _sessionRevision;
    public HistoryBuffer Buffer { get; }
    public DurableHistory Archive { get; }
    bool _saveHistoryEnabled;
    public bool SaveHistoryEnabled {
        get => _saveHistoryEnabled;
        set { _saveHistoryEnabled = value; if (!value) ArchiveNotice = null; }
    }
    public string? ArchiveNotice { get; private set; }
    int _archiveOperations;
    public bool HistoryBusy => _archiveOperations > 0;
    public int ArchiveRevision { get; private set; }
    public ChatTurn? RestoredHistoryTail { get; private set; }
    readonly SemaphoreSlim _archiveGate = new(1);
    public UserConversation(IUserBrowser browser, string path, HistoryLimits? limits = null, Func<string, Task<byte[]>>? readImage = null)
    {
        _browser = browser;
        _path = path;
        _historyRoot = _path + ".history";
        Buffer = new(_historyRoot, limits, readImage); Buffer.StatusChanged += Notify;
        Archive = new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "saved-history"));
    }
    void Notify() => Changed?.Invoke();
    internal void RefreshPresentation() => Notify();
    public ServiceRequest? Pending { get; private set; }
    public QueuedMessage? Waiting { get; private set; }
    public System.Collections.ObjectModel.ReadOnlyObservableCollection<ChatTurn> History => Buffer.Turns;
    public string? RestartNotice { get; private set; }
    string _draft = "";
    public string Draft { get => _draft; set { if (_draft == value) return; _draft = value; Changed?.Invoke(); } }
    public event Action? Changed;
    public void Load(bool preserveInterruptedImage = false)
    {
        SessionHistoryStore.CleanOrphans(_historyRoot);
        if (!File.Exists(_path)) return;
        Pending = JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(_path));
        if (Pending != null && (Pending.Kind != "user" || !Guid.TryParseExact(Pending.Id, "N", out _) ||
            GameFoxSettings.ParseConversation(Pending.ConversationId ?? "") != Pending.ConversationId || Pending.ConversationId == null ||
            (string.IsNullOrWhiteSpace(Pending.Text) && Pending.ImageName == null)))
            throw new InvalidDataException("Invalid ordinary-message journal. Preserve it for recovery.");
        if (Pending is { ImageName: not null, MayHaveSent: false })
        {
            RestartNotice = "The unsent screenshot was released on exit. Capture again; any browser draft is preserved.";
            if (!preserveInterruptedImage) Save(null);
        }
        else if (Pending?.ImageName != null)
        {
            RestartNotice = "The interrupted screenshot receipt is retained locally. Its image was held only in memory and is unavailable after restart.";
        }
        if (Pending is { } receipt && !History.Any(turn => turn.Id == receipt.Id))
            Buffer.Add(new(receipt.Id, receipt.ConversationId!, receipt.Text)
            {
                ArchiveExcluded = receipt.ExcludeFromHistory,
                ImageName = receipt.ImageName,
                Submitted = receipt.MessageId != null
            });
    }
    void Save(ServiceRequest? request)
    {
        if (request != null && Pending?.Id == request.Id && Pending.ExcludeFromHistory)
            request = request with { ExcludeFromHistory = true };
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(request));
        File.Move(_path + ".tmp", _path, true); Pending = request;
    }
    public void WaitForHandshake(string chat, string context, string text, ImageSelection? image, Action? accepted) =>
        AcceptMessage(chat, text, image, agentName: null, accepted, waitingContext: context);

    ChatTurn AcceptMessage(string chat, string text, ImageSelection? image, string? agentName, Action? accepted, string? waitingContext = null)
    {
        if (!Buffer.CanAppend) throw new IOException(Buffer.BlockingNotice);
        var turn = new ChatTurn(Guid.NewGuid().ToString("N"), chat, text)
        {
            AgentName = agentName,
            ImageName = image?.Name,
            ImageBytes = image?.Bytes
        };
        if (waitingContext == null) Save(ReceiptFor(turn, image));
        else Waiting = new(turn, image, waitingContext);

        // Ownership transfers before either editor releases its draft and before
        // any asynchronous trimming, upload or observation can yield to input.
        if (image == null || accepted != null || waitingContext != null) _draft = "";
        accepted?.Invoke();
        Buffer.Add(turn);
        Notify();
        return turn;
    }

    static ServiceRequest ReceiptFor(ChatTurn turn, ImageSelection? image) =>
        new(turn.Id, "user", "user", turn.Text, turn.Chat, ImageName: image?.Name, ImageMime: image?.Mime)
        {
            ImageBytes = image?.Bytes,
            ExcludeFromHistory = turn.ArchiveExcluded
        };

    public void BindWaiting(string chat, string? agentName) => Waiting?.Turn.BindToChat(chat, agentName);

    public void SetWaitingError(string reason)
    {
        if (Waiting != null) Waiting.Turn.SubmissionError = reason;
    }

    public void RetireWaiting(string? reason = null)
    {
        if (reason != null) SetWaitingError(reason);
        Waiting = null;
    }

    public async Task DiscardWaitingAsync()
    {
        var turn = Waiting?.Turn;
        RetireWaiting();
        if (turn != null && History.Contains(turn)) await Buffer.RemoveAsync(turn);
        Notify();
    }

    public void CancelWaitingAtGameExit()
    {
        if (Waiting is not { } queued) return;
        RetireWaiting();
        if (_draft.Length == 0) Draft = queued.Turn.Text;
        queued.Turn.ReleaseMedia();
    }

    public async Task SendAsync(string chat, string? text, CancellationToken token, ImageSelection? image = null,
        ChatTurn? preparedTurn = null, string? agentName = null, Action? accepted = null)
    {
        if (Pending != null || Waiting?.Turn != preparedTurn)
            throw new IOException("The previous request was interrupted. Reconnect; its old response will not be read and it will not be resent.");
        if (preparedTurn != null && preparedTurn.Chat != chat)
            throw new InvalidOperationException("The waiting message belongs to a different conversation.");
        if (string.IsNullOrWhiteSpace(text) && image == null) return;
        var session = _sessionRevision;
        token.ThrowIfCancellationRequested();
        var turn = preparedTurn ?? AcceptMessage(chat, text ?? "", image, agentName, accepted);
        if (preparedTurn != null) Save(ReceiptFor(preparedTurn, image));
        var request = Pending!;
        await Buffer.TrimAsync();
        token.ThrowIfCancellationRequested();
        if (session != _sessionRevision) throw new IOException("The attachment ended before this message could be submitted. Attach again.");
        if (Buffer.Notice is { } storageError) throw new IOException(storageError);
        await _browser.SendUserAsync(request, update => {
            Save(update);
            if (update.MessageId != null && !turn.Submitted) { turn.Submitted = true; Changed?.Invoke(); }
        }, response => {
            var images = response.Images.Select(image => Buffer.Images.Receive(turn, image)).ToArray();
            if (!turn.ApplyResponse(response, images)) return;
            Changed?.Invoke();
            _ = Buffer.TrimAsync();
        }, token);
        Save(null); turn.Complete = true;
        if (turn.DiscardOnComplete) await ArchiveOperationAsync(async () => {
            if (SaveHistoryEnabled) await Archive.SaveAsync(Buffer, [turn]);
            await Buffer.RemoveAsync(turn);
        });
        Changed?.Invoke(); await Buffer.TrimAsync();
    }
    public async Task DiscardImageAsync(CancellationToken token)
    {
        if (Pending is not { ImageName: not null, MayHaveSent: false } request)
            throw new InvalidOperationException("An uncertain send must be recovered, not discarded.");
        await _browser.DiscardUserDraftAsync(request, token);
        Save(null); foreach (var turn in History.Where(t => t.Id == request.Id).ToArray()) await Buffer.RemoveAsync(turn); Changed?.Invoke();
    }
    internal void StopWaiting()
    {
        if (Pending is not { } request) return;
        // This is an explicit end to receipt observation, never delivery evidence.
        // Save first: a failed journal replacement must keep the active blocker.
        Save(null);
        if (History.FirstOrDefault(t => t.Id == request.Id) is { } turn)
            turn.SubmissionError = request.MayHaveSent
                ? "Waiting stopped. Delivery or completion is unconfirmed; this message was not resent."
                : "Waiting stopped. This message was not sent.";
        Changed?.Invoke();
    }
    async Task ArchiveOperationAsync(Func<Task> action)
    {
        _archiveOperations++; Notify();
        await _archiveGate.WaitAsync();
        try { await action(); ArchiveNotice = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            ArchiveNotice = "Saved history needs attention. " + ex.Message; throw;
        } finally { _archiveGate.Release(); _archiveOperations--; ArchiveRevision++; Notify(); }
    }
    async Task SaveCompletedAsync()
    {
        if (!SaveHistoryEnabled) return;
        await Archive.SaveAsync(Buffer, History.ToArray());
    }
    public Task SaveHistoryAsync() => ArchiveOperationAsync(SaveCompletedAsync);
    public Task BeginSessionAsync(string? chat)
    {
        if (Pending != null) throw new InvalidOperationException("Recover the pending response before starting another history session.");
        _sessionRevision++;
        return ArchiveOperationAsync(async () => {
            await SaveCompletedAsync();
            var restored = SaveHistoryEnabled && chat != null
                ? await Archive.RestoreAsync(chat, Buffer.RestoreBudget, Buffer.TurnLimit, paged: true) : [];
            RestoredHistoryTail = null;
            await Buffer.ResetAsync();
            foreach (var turn in restored) Buffer.Add(turn);
            RestoredHistoryTail = restored.LastOrDefault();
        });
    }
    public Task EndSessionAsync()
    {
        _sessionRevision++;
        var pending = History.FirstOrDefault(t => t.Id == Pending?.Id);
        if (pending != null) pending.DiscardOnComplete = true;
        return ArchiveOperationAsync(async () => {
            await SaveCompletedAsync();
            RestoredHistoryTail = null;
            await Buffer.ResetAsync(pending);
        });
    }
    public Task ClearSavedHistoryAsync() => ArchiveOperationAsync(async () => {
        // Deleted history must not survive in RAM, temporary pages or lazy archive
        // references. The unfinished operation retains its separate receipt ownership.
        if (Pending != null) Save(Pending with { ExcludeFromHistory = true });
        foreach (var turn in History) turn.ArchiveExcluded = true;
        await Archive.ClearAsync();
        RestoredHistoryTail = null;
        var active = Pending != null ? History.FirstOrDefault(t => t.Id == Pending.Id) : Waiting?.Turn;
        await Buffer.ResetAsync(active is { Complete: false } ? active : null, strictCleanup: true);
    });
    public async Task<long> SavedHistorySizeAsync()
    {
        await _archiveGate.WaitAsync();
        try { return await Archive.SizeAsync(); } finally { _archiveGate.Release(); }
    }
    public void Dispose() { Buffer.StatusChanged -= Notify; Buffer.Dispose(); }
}

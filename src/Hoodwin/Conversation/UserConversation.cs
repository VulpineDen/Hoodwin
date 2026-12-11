using System.Text.Json;

internal interface IUserBrowser
{
    Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token);
    // A WebView may need to keep its owned DOM alive until the consumer settles the images.
    async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress,
        CancellationToken token, Func<CancellationToken, Task> finishImages)
    {
        var receipt = await SendUserAsync(request, checkpoint, progress, token);
        await finishImages(token);
        return receipt;
    }
    Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token);
}

// The receipt journal and temporary completed-history store have separate lifetimes.
internal sealed record QueuedMessage(ChatTurn Turn, ImageSelection? Image, string Context);

internal sealed class UserConversation : IDisposable
{
    public ProviderScope Scope { get; set; } = ChatGptProvider.SignedInAccount;
    readonly IUserBrowser _browser;
    readonly System.Net.Http.HttpClient? _imageClient;
    readonly TimeProvider _clock;
    static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(8);
    readonly string _path;
    readonly string _historyRoot;
    long _sessionRevision;
    public HistoryBuffer Buffer { get; }
    public DurableHistory Archive { get; }
    internal int HistoryDepth { get; private set; } = HistoryLimits.DefaultDepth;
    internal int Preload { get; private set; } = HistoryLimits.DefaultPreload;
    bool _saveHistoryEnabled = true;
    public bool SaveHistoryEnabled {
        get => _saveHistoryEnabled;
        set { _saveHistoryEnabled = value; if (!value) ArchiveMessage = null; }
    }
    internal UiMessage? ArchiveMessage { get; private set; }
    public string? ArchiveNotice => ArchiveMessage?.ToString();
    int _archiveOperations;
    public bool HistoryBusy => _archiveOperations > 0;
    public int ArchiveRevision { get; private set; }
    public int HistoryWindowRevision { get; private set; }
    bool _awaitingFirstView;
    public void MarkHistoryOpened() => _awaitingFirstView = false;
    public ChatTurn? RestoredHistoryTail { get; private set; }
    readonly SemaphoreSlim _archiveGate = new(1);
    public UserConversation(IUserBrowser browser, HoodwinProfile profile)
        : this(browser, Path.Combine(profile.Recovery, "user-journal.json"), profile.HistorySpill, profile.Root, null, null, null, TimeProvider.System) { }

    public UserConversation(IUserBrowser browser, string path, HistoryLimits? limits = null, Func<string, Task<byte[]>>? readImage = null,
        System.Net.Http.HttpClient? imageClient = null, TimeProvider? clock = null)
        : this(browser, path, path + ".history", Path.GetDirectoryName(Path.GetFullPath(path))!, limits, readImage, imageClient, clock ?? TimeProvider.System) { }

    UserConversation(IUserBrowser browser, string path, string historyRoot, string profileRoot, HistoryLimits? limits,
        Func<string, Task<byte[]>>? readImage, System.Net.Http.HttpClient? imageClient, TimeProvider clock)
    {
        _browser = browser;
        _imageClient = imageClient;
        _clock = clock;
        _path = path;
        _historyRoot = historyRoot;
        Buffer = new(_historyRoot, limits, readImage); Buffer.StatusChanged += Notify;
        Archive = DurableHistory.ForProfile(profileRoot);
    }
    void Notify() => Changed?.Invoke();
    internal void RefreshPresentation() => Notify();
    public ServiceRequest? Pending { get; private set; }
    public QueuedMessage? Waiting { get; private set; }
    public System.Collections.ObjectModel.ReadOnlyObservableCollection<ChatTurn> History => Buffer.Turns;
    internal UiMessage? RestartMessage { get; private set; }
    public string? RestartNotice => RestartMessage?.ToString();
    string _draft = "";
    public string Draft { get => _draft; set { if (_draft == value) return; _draft = value; Changed?.Invoke(); } }
    public event Action? Changed;
    public void Load(bool preserveInterruptedImage = false)
    {
        SessionHistoryStore.CleanOrphans(_historyRoot);
        if (!File.Exists(_path)) return;
        Pending = JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(_path));
        if (Pending != null && (Pending.Kind != "user" || !Guid.TryParseExact(Pending.Id, "N", out _) ||
            Pending.ConversationId == null || Pending.Scope?.AcceptsConversationId(Pending.ConversationId) != true ||
            (string.IsNullOrWhiteSpace(Pending.Text) && Pending.ImageName == null)))
            throw UiMessage.Resource("BadOrdinaryLog").AsException(text => new InvalidDataException(text));
        if (Pending is { ImageName: not null, MayHaveSent: false })
        {
            RestartMessage = UiMessage.Resource("UnsentOnExit");
            if (!preserveInterruptedImage) Save(null);
        }
        else if (Pending?.ImageName != null)
        {
            RestartMessage = UiMessage.Resource("ImageReceiptAfterRestart");
        }
        if (Pending is { } receipt && !History.Any(turn => turn.Id == receipt.Id))
            Buffer.Add(new(receipt.Id, receipt.ConversationId!, receipt.Text, receipt.GeneratedPrefix)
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
        WindowsFileReplacement.Commit(_path); Pending = request;
    }
    public void WaitForHandshake(string chat, string context, string text, ImageSelection? image, Action? accepted, HistoryOrigin origin) =>
        AcceptMessage(chat, text, image, origin, agentName: null, accepted, waitingContext: context);

    ChatTurn AcceptMessage(string chat, string text, ImageSelection? image, HistoryOrigin? origin, string? agentName, Action? accepted, string? waitingContext = null)
    {
        if (!Buffer.CanAppend) throw new IOException(Buffer.BlockingNotice);
        var turn = new ChatTurn(Guid.NewGuid().ToString("N"), chat, text, GameMessagePrefix.ForProcess(origin?.Game))
        {
            Origin = origin,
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

    ServiceRequest ReceiptFor(ChatTurn turn, ImageSelection? image) =>
        new(turn.Id, "user", "user", turn.Text, turn.Chat, ImageName: image?.Name, ImageMime: image?.Mime)
        {
            Scope = Scope,
            ImageBytes = image?.Bytes,
            GeneratedPrefix = turn.GeneratedPrefix,
            ExcludeFromHistory = turn.ArchiveExcluded
        };

    public void BindWaiting(string chat, string? agentName) => Waiting?.Turn.BindToChat(chat, agentName);

    public void SetWaitingError(UiMessage reason)
    {
        if (Waiting != null) Waiting.Turn.SubmissionNotice = reason;
    }

    public void RetireWaiting(UiMessage? reason = null)
    {
        if (reason is { } message) SetWaitingError(message);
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

    public async Task SendAsync(string chat, string? text, CancellationToken token, HistoryOrigin? origin, ImageSelection? image = null,
        ChatTurn? preparedTurn = null, string? agentName = null, Action? accepted = null)
    {
        if (Pending != null || Waiting?.Turn != preparedTurn)
            throw UiMessage.Resource("PreviousRequest").AsException(text => new IOException(text));
        if (preparedTurn != null && preparedTurn.Chat != chat)
            throw UiMessage.Resource("QueuedOtherChat").AsException(text => new InvalidOperationException(text));
        if (string.IsNullOrWhiteSpace(text) && image == null) return;
        using var generationDeadline = new CancellationTokenSource(GenerationTimeout, _clock);
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token, generationDeadline.Token);
        var session = _sessionRevision;
        token.ThrowIfCancellationRequested();
        var turn = preparedTurn ?? AcceptMessage(chat, text ?? "", image, origin, agentName, accepted);
        if (preparedTurn != null)
        {
            Save(ReceiptFor(preparedTurn, image));
            Notify();
        }
        var request = Pending!;
        await Buffer.TrimAsync();
        token.ThrowIfCancellationRequested();
        if (session != _sessionRevision) throw UiMessage.Resource("AttachmentEnded").AsException(text => new IOException(text));
        if (Buffer.Notice is { } storageError) throw new IOException(storageError);
        OrdinaryTurnException? failure = null;
        ResponseContent? latest = null;
        bool observing = true;
        void Publish(ResponseContent response)
        {
            if (!observing || observation.IsCancellationRequested || Pending?.Id != request.Id) return;
            // Both gateways validate the terminal event before publishing the first media placeholder.
            if (response.GenerationComplete && request.Scope.ProviderId is HermesProvider.Id or OpenClawProvider.Id)
                generationDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
            latest = response;
            var images = response.Images.Select(image => Buffer.Images.Receive(turn,
                image.PublicSource == null ? image : new ReceivedImage(image.Id, "loading"))).ToArray();
            if (!turn.ApplyResponse(response, images, observeActivity: session == _sessionRevision)) return;
            Changed?.Invoke();
            _ = Buffer.TrimAsync();
        }
        try {
            await _browser.SendUserAsync(request, update => {
                if (!observing || observation.IsCancellationRequested || Pending?.Id != request.Id) return;
                Save(update);
                if (update.MessageId != null && !turn.Submitted) { turn.Submitted = true; Changed?.Invoke(); }
            }, Publish, observation.Token, async mediaToken => {
                if (latest == null || Pending?.Id != request.Id) return;
                // Generation has finished. Each queued image now has its own deadline.
                generationDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
                await PublicReplyImages.ResolveAsync(latest, request.Scope, Publish, mediaToken, _imageClient);
            });
            observation.Token.ThrowIfCancellationRequested();
        } catch (OrdinaryTurnException ex) { failure = ex; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && observation.IsCancellationRequested && Pending?.MayHaveSent == true)
        {
            failure = new(turn.Submitted ? OrdinaryTurnFailure.ReplyInterrupted : OrdinaryTurnFailure.ReplyUnconfirmed);
        }
        finally { observing = false; turn.ClearActivity(); }
        token.ThrowIfCancellationRequested();
        if (failure != null) SettleInterruptedImages(turn);
        Save(null); turn.Complete = true;
        turn.Failure = failure?.Failure;
        turn.SessionOnly = !SaveHistoryEnabled;
        try {
            await ArchiveOperationAsync(async () => {
                if (turn.ArchiveExcluded) { await Buffer.RemoveAsync(turn); return; }
                await SaveCompletedAsync();
            });
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            // The browser already completed this request. Retry only its local history write.
        }
        Changed?.Invoke(); await Buffer.TrimAsync();
        if (failure != null) throw failure;
    }
    public async Task DiscardImageAsync(CancellationToken token)
    {
        if (Pending is not { ImageName: not null, MayHaveSent: false } request)
            throw UiMessage.Resource("UncertainDiscard").AsException(text => new InvalidOperationException(text));
        await _browser.DiscardUserDraftAsync(request, token);
        Save(null); foreach (var turn in History.Where(t => t.Id == request.Id).ToArray()) await Buffer.RemoveAsync(turn); Changed?.Invoke();
    }
    void SettleInterruptedImages(ChatTurn turn)
    {
        if (!turn.ResponseImages.Any(i => i.State == "loading")) return;
        turn.ResponseImages = turn.ResponseImages.Select(i => i.State == "loading"
            ? Buffer.Images.Receive(turn, new(i.Id, "unavailable")) : i).ToArray();
    }

    internal async Task StopWaitingAsync(bool changingDestination = false)
    {
        var request = Pending;
        // End observation only after the journal replacement succeeds.
        if (request != null) Save(null);
        if (request != null && History.FirstOrDefault(t => t.Id == request.Id) is { } turn)
        {
            turn.ClearActivity();
            if (changingDestination && (request.MayHaveSent || turn.Submitted))
            {
                SettleInterruptedImages(turn);
                turn.Failure = turn.Submitted ? OrdinaryTurnFailure.ObservationInterrupted : OrdinaryTurnFailure.ReplyUnconfirmed;
                turn.Complete = true;
                turn.SessionOnly = !SaveHistoryEnabled;
            }
            turn.SubmissionNotice = request.MayHaveSent
                ? UiMessage.Resource("StopDeliveryUnclear")
                : UiMessage.Resource("StopNoSend");
        }
        // Recovery evidence is committed. A retry can finish releasing files even after the receipt was cleared.
        foreach (var stopped in History.Where(t => t.ArchiveExcluded || (t.DiscardOnComplete && !t.Complete)).ToArray())
            await Buffer.RemoveAsync(stopped);
        Changed?.Invoke();
    }
    async Task ArchiveOperationAsync(Func<Task> action)
    {
        _archiveOperations++; Notify();
        await _archiveGate.WaitAsync();
        try { await action(); ArchiveMessage = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            ArchiveMessage = UiMessage.WithDetail("ArchiveNeedsAttention", ex); throw;
        } finally { _archiveGate.Release(); _archiveOperations--; ArchiveRevision++; Notify(); }
    }
    async Task SaveCompletedAsync(bool applyDiskLimit = false)
    {
        var completed = History.Where(t => t.Complete && !t.ArchiveExcluded).ToArray();
        var expired = completed.Take(Math.Max(0, completed.Length - HistoryDepth)).ToArray();
        if (!SaveHistoryEnabled)
            foreach (var turn in completed.Where(t => t.ArchiveSource == null && !t.Saved)) turn.SessionOnly = true;
        var retained = completed.Skip(expired.Length).ToArray();
        var dirty = retained.Where(t => !t.SessionOnly && !t.Saved && t.ArchiveSource == null).ToArray();
        // Removing a previously saved turn from a mixed volatile/durable feed also
        // removes its disk entry, even when this particular completion is volatile.
        if (SaveHistoryEnabled || applyDiskLimit || expired.Any(t => !t.SessionOnly)) {
            var removed = expired.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            await Archive.SaveAsync(Buffer, dirty, HistoryDepth, removed);
            foreach (var turn in dirty) turn.Saved = true;
        }
        foreach (var turn in expired) await Buffer.RemoveAsync(turn);
        // A failed archive write leaves the detached row and its spill available for local retry.
        bool releaseDetached = !History.Any(t => t.SessionOnly);
        foreach (var turn in History.Where(t => t.Complete && (t.ArchiveExcluded || (t.Saved && t.DiscardOnComplete && releaseDetached))).ToArray())
            await Buffer.RemoveAsync(turn);
    }
    public Task SaveHistoryAsync() => ArchiveOperationAsync(() => SaveCompletedAsync());
    public async Task InitializeHistoryAsync(int depth, int preload)
    {
        try {
            await ArchiveOperationAsync(async () => {
                HistoryDepth = depth;
                Preload = preload;
                await Task.Run(Archive.FinishClear);
                // Finish interrupted depth/cleanup operations using only the index.
                await SaveCompletedAsync(applyDiskLimit: true);
            });
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            // Settings and receipt recovery remain usable, including explicit Clear and Retry.
        }
    }
    public Task ConfigureHistoryAsync(int depth, int preload, (int TextMiB, int ImageMiB)? budgets = null) => ArchiveOperationAsync(async () => {
        HistoryDepth = depth;
        Preload = preload;
        await SaveCompletedAsync(applyDiskLimit: true);
        if (_awaitingFirstView) SetInitialWindow();
        if (budgets is { } limits) await Buffer.ConfigureAsync(limits.TextMiB, limits.ImageMiB);
    });
    async Task MergeArchiveAsync()
    {
        var restored = await Archive.RestoreAsync(HistoryDepth, Preload);
        var known = History.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        // Missing disk entries precede the locally observed turns. Never replace a
        // live object that owns a response, draft, temporary file or image lease.
        foreach (var turn in restored.AsEnumerable().Reverse())
            if (known.Add(turn.Id)) Buffer.PrependArchived(turn);
    }
    public Task RestoreAfterEnablingAsync() => ArchiveOperationAsync(async () => {
        await MergeArchiveAsync();
        await SaveCompletedAsync();
        SetInitialWindow();
    });
    void SetInitialWindow()
    {
        // A pending or queued row is independent of the completed preload count.
        Buffer.ShowRecent(Preload + History.Count(t => !t.Complete));
        RestoredHistoryTail = History.LastOrDefault(t => t.Complete);
        _awaitingFirstView = true;
        HistoryWindowRevision++;
    }
    public Task BeginSessionAsync()
    {
        if (Pending != null) throw UiMessage.Resource("RecoverBeforeHistory").AsException(text => new InvalidOperationException(text));
        _sessionRevision++;
        return ArchiveOperationAsync(async () => {
            await SaveCompletedAsync();
            await ReleaseSessionAsync(null);
            if (SaveHistoryEnabled) {
                await MergeArchiveAsync();
                if (History.Count > HistoryDepth) await SaveCompletedAsync();
            }
            SetInitialWindow();
        });
    }
    async Task ReleaseSessionAsync(ChatTurn? pending)
    {
        _awaitingFirstView = false;
        RestoredHistoryTail = null;
        if (SaveHistoryEnabled && !History.Any(t => t.SessionOnly && t.Complete && !t.ArchiveExcluded)) {
            await Buffer.ResetAsync(pending);
            return;
        }
        // Temporary exchanges live until process exit. Keep their chronological
        // neighbors in place and release abandoned rows from the ended attachment.
        foreach (var turn in History.Where(t => t != pending && (!t.Complete || t.ArchiveExcluded)).ToArray())
            await Buffer.RemoveAsync(turn);
    }
    public Task EndSessionAsync()
    {
        _sessionRevision++;
        var pending = History.FirstOrDefault(t => t.Id == Pending?.Id);
        if (pending != null) { pending.DiscardOnComplete = true; pending.ClearActivity(); }
        return ArchiveOperationAsync(async () => {
            await SaveCompletedAsync();
            await ReleaseSessionAsync(pending);
        });
    }
    public Task ClearSavedHistoryAsync() => ArchiveOperationAsync(async () => {
        // Deleted history must not survive in RAM, temporary pages or lazy archive
        // references. The unfinished operation retains its separate receipt ownership.
        if (Pending != null) Save(Pending with { ExcludeFromHistory = true });
        var active = Pending != null ? History.FirstOrDefault(t => t.Id == Pending.Id) : Waiting?.Turn;
        if (active != null) active.ArchiveExcluded = true;
        await Archive.ClearAsync();
        _awaitingFirstView = false;
        RestoredHistoryTail = null;
        await Buffer.ResetAsync(active is { Complete: false } ? active : null, strictCleanup: true);
    });
    public async Task<long> SavedHistorySizeAsync()
    {
        await _archiveGate.WaitAsync();
        try { return await Archive.SizeAsync(); } finally { _archiveGate.Release(); }
    }
    public void Dispose() { Buffer.StatusChanged -= Notify; Buffer.Dispose(); }
}

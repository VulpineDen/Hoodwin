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
    internal SessionHistory SessionHistory { get; }
    public HistoryBuffer Buffer => SessionHistory.Buffer;
    public DurableHistory Archive => SessionHistory.Archive;

    public UserConversation(IUserBrowser browser, HoodwinProfile profile, HistoryLimits? limits = null,
        Func<string, Task<byte[]>>? readImage = null, System.Net.Http.HttpClient? imageClient = null,
        TimeProvider? clock = null)
    {
        _browser = browser;
        _imageClient = imageClient;
        _clock = clock ?? TimeProvider.System;
        _path = profile.UserJournal;
        _historyRoot = profile.HistorySpill;
        SessionHistory = new(new HistoryBuffer(_historyRoot, limits, readImage), DurableHistory.ForProfile(profile.Root), Notify);
        Buffer.StatusChanged += Notify;
    }
    void Notify() => Changed?.Invoke();
    internal void RefreshPresentation() => Notify();
    public ServiceRequest? Pending { get; private set; }
    public QueuedMessage? Waiting { get; private set; }
    (string Id, ImageSelection Image, UiMessage Notice)? _returnableImage;
    internal string? ReturnableImageId => _returnableImage?.Id;
    internal UiMessage? ReturnableImageNotice => _returnableImage?.Notice;
    public System.Collections.ObjectModel.ReadOnlyObservableCollection<ChatTurn> History => Buffer.Turns;
    internal UiMessage? RestartMessage { get; private set; }
    public string? RestartNotice => RestartMessage?.ToString();
    internal void DismissRestartNotice()
    {
        if (RestartMessage == null) return;
        RestartMessage = null;
        Notify();
    }
    string _draft = "";
    public string Draft { get => _draft; set { if (_draft == value) return; _draft = value; Changed?.Invoke(); } }
    public event Action? Changed;
    public void Load()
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
        if (request?.Id != _returnableImage?.Id) _returnableImage = null;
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
        RestartMessage = null;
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
        } catch (UnsentImageException ex) when (image != null &&
            Pending is { MayHaveSent: false, MessageId: null } unsent && unsent.Id == request.Id)
        {
            var notice = UiMessage.From(ex);
            _returnableImage = (request.Id, image, notice);
            turn.SubmissionNotice = notice;
            throw;
        }
        catch (OrdinaryTurnException ex) { failure = ex; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && observation.IsCancellationRequested && Pending?.MayHaveSent == true)
        {
            failure = new(turn.Submitted ? OrdinaryTurnFailure.ReplyInterrupted : OrdinaryTurnFailure.ReplyUnconfirmed);
        }
        finally { observing = false; turn.ClearActivity(); }
        token.ThrowIfCancellationRequested();
        if (failure != null) SettleInterruptedImages(turn);
        Save(null); turn.Complete = true;
        turn.Failure = failure?.Failure;
        turn.SessionOnly = !SessionHistory.SaveHistoryEnabled;
        try {
            await SessionHistory.SaveFinishedTurnAsync(turn);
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

    internal async Task ReturnImageDraftAsync(Action<ImageSelection, UiMessage> restore, Func<bool> canRestore,
        CancellationToken token, CancellationToken cleanupToken)
    {
        if (_returnableImage is not { } returned || Pending is not { MayHaveSent: false, MessageId: null } request ||
            request.Id != returned.Id || !canRestore()) return;
        var notice = returned.Notice;
        try { await _browser.DiscardUserDraftAsync(request, cleanupToken); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or OperationCanceledException or InvalidOperationException)
        {
            // The local payload is certainly unsent. Let the player recover it
            // even if the old document could not confirm its own draft cleanup.
            notice = UiMessage.WithDetail("DraftRemoveFailed", ex);
        }
        token.ThrowIfCancellationRequested();
        if (Pending?.Id != request.Id || !canRestore()) return;
        Save(null);
        if (Waiting?.Turn.Id == request.Id) RetireWaiting();
        _draft = request.Text;
        restore(returned.Image, notice);
        foreach (var turn in History.Where(t => t.Id == request.Id).ToArray())
            await Buffer.RemoveAsync(turn);
        Notify();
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
                turn.SessionOnly = !SessionHistory.SaveHistoryEnabled;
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
    public Task BeginSessionAsync()
    {
        if (Pending != null) throw UiMessage.Resource("RecoverBeforeHistory").AsException(text => new InvalidOperationException(text));
        _sessionRevision++;
        return SessionHistory.BeginSessionAsync();
    }

    public Task EndSessionAsync()
    {
        _sessionRevision++;
        return SessionHistory.EndSessionAsync(History.FirstOrDefault(turn => turn.Id == Pending?.Id));
    }

    public Task ClearSavedHistoryAsync() => SessionHistory.ClearSavedHistoryAsync(() => {
        if (Pending == null) return Waiting?.Turn;
        Save(Pending with { ExcludeFromHistory = true });
        return History.FirstOrDefault(turn => turn.Id == Pending?.Id);
    });

    public void Dispose() { Buffer.StatusChanged -= Notify; Buffer.Dispose(); }
}

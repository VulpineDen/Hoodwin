using System.Collections.ObjectModel;

internal sealed class SessionHistory(HistoryBuffer buffer, DurableHistory archive, Action changed)
{
    internal HistoryBuffer Buffer => buffer;
    internal DurableHistory Archive => archive;
    ReadOnlyObservableCollection<ChatTurn> History => buffer.Turns;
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

    async Task ArchiveOperationAsync(Func<Task> action)
    {
        _archiveOperations++; changed();
        await _archiveGate.WaitAsync();
        try { await action(); ArchiveMessage = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) {
            ArchiveMessage = UiMessage.WithDetail("ArchiveNeedsAttention", ex); throw;
        } finally { _archiveGate.Release(); _archiveOperations--; ArchiveRevision++; changed(); }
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
    public Task SaveFinishedTurnAsync(ChatTurn turn) => ArchiveOperationAsync(() =>
        turn.ArchiveExcluded ? Buffer.RemoveAsync(turn) : SaveCompletedAsync());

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
    public Task EndSessionAsync(ChatTurn? pending)
    {
        if (pending != null) { pending.DiscardOnComplete = true; pending.ClearActivity(); }
        return ArchiveOperationAsync(async () => {
            await SaveCompletedAsync();
            await ReleaseSessionAsync(pending);
        });
    }
    public Task ClearSavedHistoryAsync(Func<ChatTurn?> excludeActive) => ArchiveOperationAsync(async () => {
        // Deleted history must not survive in RAM, temporary pages or lazy archive
        // references. The unfinished operation retains its separate receipt ownership.
        var active = excludeActive();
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
}

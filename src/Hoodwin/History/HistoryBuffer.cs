using System.Collections.ObjectModel;

internal sealed record HistoryLimits(long TextHigh = HistoryLimits.DefaultTextMiB * HistoryLimits.BytesPerMiB,
    long ImageHigh = HistoryLimits.DefaultImageMiB * HistoryLimits.BytesPerMiB,
    long Disk = HistoryLimits.DefaultDiskBytes, int Turns = HistoryLimits.DefaultTurnLimit)
{
    internal const long BytesPerMiB = 1024L * 1024;
    internal const int MinTextMiB = 20, MaxTextMiB = 500, DefaultTextMiB = 50;
    internal const int MinImageMiB = 50, MaxImageMiB = 1024, DefaultImageMiB = 80;
    internal const long DefaultDiskBytes = 1024 * BytesPerMiB;
    internal const int DefaultTurnLimit = 10_000;
    internal const int DefaultDepth = 50, DefaultPreload = 10;
    // Leave room for the current submission before a completed pair is evicted.
    internal const int MinHistoryTurns = 1, MaxHistoryTurns = DefaultTurnLimit - 1;
    internal const long TurnOverheadBytes = 512, ImageOverheadBytes = 512;
    internal const long TextCodeUnitBytes = sizeof(char);

    public long TextLow => TextHigh / 2;

    public static long TurnBytes(int questionLength, int answerLength, int imageCount) =>
        TurnOverheadBytes + ImageOverheadBytes * imageCount + TextCodeUnitBytes * (questionLength + answerLength);
}

// The ordered index contains lightweight turns. Text and media have independent residency.
// All state changes run on the owner/UI thread; only file work runs on the pool.
internal sealed class HistoryBuffer : IDisposable
{
    HistoryLimits limits;
    readonly string root;
    readonly object storeLock = new();
    public HistoryImageCache Images { get; }
    public HistoryBuffer(string root, HistoryLimits? limits = null, Func<string, Task<byte[]>>? readImage = null)
    {
        Turns = new(_turns);
        VisibleTurns = new(_visible);
        this.root = root; this.limits = limits ?? new();
        Images = new(image => Task.Run(() => Store().WriteImage(image)), readImage, DeleteTemporaryAsync);
        Images.StatusChanged += () => StatusChanged?.Invoke();
        _ = Images.SetLimitAsync(this.limits.ImageHigh);
    }
    readonly SemaphoreSlim io = new(1);
    readonly Dictionary<ChatTurn, int> pins = [];
    readonly LinkedList<ChatTurn> textUse = [];
    readonly Dictionary<ChatTurn, LinkedListNode<ChatTurn>> textNodes = [];
    SessionHistoryStore? store;
    bool disposed;
    bool lastCanAppend = true;
    Task? trimming;
    bool trimAgain;
    int generation;
    readonly ObservableCollection<ChatTurn> _turns = [];
    readonly ObservableCollection<ChatTurn> _visible = [];
    public ReadOnlyObservableCollection<ChatTurn> VisibleTurns { get; }
    public bool HasOlderTurns => _visible.Count < _turns.Count;
    public void ShowRecent(int count)
    {
        _visible.Clear();
        foreach (var turn in _turns.TakeLast(count)) _visible.Add(turn);
    }
    public void ShowOlderPage()
    {
        int hidden = _turns.Count - _visible.Count;
        for (int i = hidden - 1; i >= Math.Max(0, hidden - DurableHistory.PageSize); i--)
            _visible.Insert(0, _turns[i]);
    }
    public void PrependArchived(ChatTurn turn) => _turns.Insert(0, turn);
    public ReadOnlyObservableCollection<ChatTurn> Turns { get; }

    public void Add(ChatTurn turn)
    {
        Images.Observe(turn);
        TouchText(turn);
        _turns.Add(turn);
        _visible.Add(turn);
    }
    UiMessage? notice;
    public string? Notice => notice?.ToString() ?? Images.Notice;
    public event Action? StatusChanged;
    public long TextBytes => Turns.Sum(t => HistoryLimits.TurnBytes(
        t.TextResident ? t.Text.Length : 0, t.TextResident ? t.Response.Length : 0,
        t.ResponseImages.Length + (t.SentImage == null ? 0 : 1)));
    public long ImageBytes => Images.ResidentBytes;
    public async Task<(string Question, string Answer)> ExportTextAsync(ChatTurn turn)
    {
        await io.WaitAsync();
        try {
            if (turn.TextResident) return (turn.Text, turn.Response);
            if (turn.ArchiveSource is { } source) {
                var saved = await Task.Run(source.Read); return (saved.Text, saved.Response);
            }
            var file = turn.TextFile ?? throw UiMessage.Resource("NoLocalPage").AsException(text => new IOException(text));
            return await Task.Run(() => SessionHistoryStore.ReadText(file));
        } finally { io.Release(); }
    }
    // One oversized latest turn is retained rather than truncated. Starting the next turn
    // makes it eligible for spill. Extra visible pages must still fit the normal budget.
    public bool CanAppend => !disposed && Notice == null && Turns.Count < limits.Turns &&
        TextBytes <= Math.Max(limits.TextHigh, HistoryLimits.TurnOverheadBytes * Turns.Count +
            HistoryLimits.TextCodeUnitBytes * ((Turns.LastOrDefault()?.Text.Length ?? 0) + (Turns.LastOrDefault()?.Response.Length ?? 0)));
    public string? BlockingNotice => Notice ?? (!CanAppend ? UiLanguage.Get("HistoryBufferFull") : null);
    bool Protected(ChatTurn turn) => !turn.Complete || pins.ContainsKey(turn) || ReferenceEquals(turn, Turns.LastOrDefault());
    public IDisposable Pin(ChatTurn turn)
    {
        TouchText(turn);
        pins[turn] = pins.GetValueOrDefault(turn) + 1;
        return new Release(() => {
            if (pins.TryGetValue(turn, out var count)) {
                if (count == 1) pins.Remove(turn); else pins[turn] = count - 1;
            }
            _ = TrimAsync();
        });
    }
    void TouchText(ChatTurn turn)
    {
        if (textNodes.Remove(turn, out var node)) textUse.Remove(node);
        if (turn.TextResident) textNodes[turn] = textUse.AddLast(turn);
    }
    sealed class Release(Action action) : IDisposable
    {
        Action? release = action;
        public void Dispose() { var next = release; release = null; next?.Invoke(); }
    }
    void Report(UiMessage? notice)
    {
        if (Nullable.Equals(this.notice, notice)) return;
        this.notice = notice; StatusChanged?.Invoke();
    }
    public async Task LoadTextAsync(ChatTurn turn, CancellationToken token)
    {
        bool loaded = false;
        await io.WaitAsync(token);
        try {
            if (disposed || !Turns.Contains(turn)) return;
            if (!turn.TextResident && turn.ArchiveSource is { } source) {
                var epoch = generation;
                var candidates = _visible.Contains(turn) ? _visible : _turns;
                var page = new List<ChatTurn> { turn };
                long remaining = limits.TextHigh - source.Entry.TextBytes;
                foreach (var neighbor in candidates.Reverse()) {
                    if (neighbor == turn || neighbor.TextResident || neighbor.ArchiveSource is not { } other ||
                        other.Archive != source.Archive || other.Page != source.Page) continue;
                    if (other.Entry.TextBytes > remaining) continue;
                    remaining -= other.Entry.TextBytes;
                    page.Add(neighbor);
                }
                var sources = page.Select(t => t.ArchiveSource!).ToArray();
                // Read the whole bounded page before applying it, so a failed/cancelled
                // read cannot leave half a page inserted into another session.
                var saved = await Task.Run(() => sources.Select(s => { token.ThrowIfCancellationRequested(); return s.Read(); }).ToArray(), token);
                token.ThrowIfCancellationRequested();
                if (!disposed && epoch == generation) {
                    for (int i = 0; i < page.Count; i++) if (Turns.Contains(page[i])) {
                        page[i].RestoreArchive(saved[i]); Images.Observe(page[i]); TouchText(page[i]); loaded = true;
                    }
                }
            }
            if (!turn.TextResident && turn.TextFile is { } textFile) {
                var text = await Task.Run(() => SessionHistoryStore.ReadText(textFile), token);
                token.ThrowIfCancellationRequested();
                if (!disposed && Turns.Contains(turn)) { turn.RestoreText(text.Question, text.Answer); TouchText(turn); loaded = true; }
            }
        } finally { io.Release(); }
        // One disk read can fill several placeholders, including a row whose first
        // layout did not initiate IO. Let every visible row present its loaded text.
        if (loaded) StatusChanged?.Invoke();
    }
    public Task TrimAsync(bool retry = false)
    {
        return Task.WhenAll(Images.TrimAsync(retry), TrimTextAsync(retry));
    }
    Task TrimTextAsync(bool retry)
    {
        if (disposed || (Notice != null && !retry)) return Task.CompletedTask;
        if (trimming is { IsCompleted: false }) { trimAgain = true; return trimming; }
        return trimming = TrimLoopAsync();
    }
    async Task TrimLoopAsync()
    {
        do { trimAgain = false; await TrimCoreAsync(); } while (trimAgain && !disposed && Notice == null);
    }
    async Task TrimCoreAsync()
    {
        if (disposed) return;
        await io.WaitAsync();
        try {
            if (disposed) return;
            var epoch = generation;
            long textBytes = TextBytes;
            bool textPressure = textBytes > limits.TextHigh;
            foreach (var turn in textUse.ToArray()) {
                if (disposed || epoch != generation) break;
                if (Protected(turn)) continue;
                if (textPressure && textBytes > limits.TextLow && turn.TextResident) {
                    var question = turn.Text; var answer = turn.Response;
                    var file = turn.ArchiveSource != null ? null : turn.TextFile ?? await Task.Run(() => Store().WriteText(question, answer));
                    if (!disposed && Turns.Contains(turn)) {
                        bool evict = !Protected(turn);
                        if (evict) textBytes -= HistoryLimits.TextCodeUnitBytes * (turn.Text.Length + turn.Response.Length);
                        turn.RecordSpill(file, evict);
                        if (evict) TouchText(turn);
                    }
                }
            }
            Report(null);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Report(UiMessage.Resource("TempHistoryFailed"));
        } finally {
            io.Release();
            if (lastCanAppend != CanAppend) { lastCanAppend = CanAppend; StatusChanged?.Invoke(); }
        }
    }
    SessionHistoryStore Store() { lock (storeLock) return store ??= new(root, limits.Disk); }
    public async Task ConfigureAsync(int textMiB, int imageMiB)
    {
        limits = limits with { TextHigh = textMiB * HistoryLimits.BytesPerMiB, ImageHigh = imageMiB * HistoryLimits.BytesPerMiB };
        await Images.SetLimitAsync(limits.ImageHigh); await TrimAsync(); StatusChanged?.Invoke();
    }
    public async Task RemoveAsync(ChatTurn turn)
    {
        await io.WaitAsync();
        try {
            if (Turns.Count == 1 && Turns[0] == turn) {
                await ResetStorageAsync(null);
            } else {
                if (turn.TextFile != null) await DeleteTemporaryAsync(turn.TextFile);
                await Images.ForgetAsync(turn);
            }
            _turns.Remove(turn); _visible.Remove(turn);
            pins.Remove(turn);
            if (textNodes.Remove(turn, out var node)) textUse.Remove(node);
            turn.ReleaseHistory();
        } finally { io.Release(); }
    }
    Task DeleteTemporaryAsync(string file) => Task.Run(() => store?.DeleteOwnedFile(file));

    // Called with text I/O held. Keep the image worker until pruning finishes too.
    Task ResetStorageAsync(ChatTurn? pending) => Images.ResetAsync(pending, releaseFiles: async retained =>
    {
        if (store == null) return;
        if (pending?.TextFile is { } textFile) retained.Add(textFile);
        if (retained.Count > 0) {
            await Task.Run(() => store.RetainOnly(retained));
        } else {
            await Task.Run(store.Dispose);
            store = null;
        }
    });

    // The caller decides the session disposition. Durable export belongs to GF-DATA-001.
    // Pending turns are carried separately and never serialized into a completed-history page.
    public async Task ResetAsync(ChatTurn? pending = null, bool strictCleanup = false)
    {
        generation++;
        textUse.Clear(); textNodes.Clear();
        if (pending != null) TouchText(pending);
        foreach (var turn in Turns.Where(t => t != pending).ToArray()) {
            _turns.Remove(turn); _visible.Remove(turn); pins.Remove(turn);
            turn.ReleaseHistory();
        }
        await io.WaitAsync();
        try { await ResetStorageAsync(pending); Report(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Report(UiMessage.Resource("HistoryCleanRetry"));
            if (strictCleanup) throw;
        } finally { io.Release(); }
    }
    public void Dispose() => _ = CloseAsync();
    public Task CloseAsync()
    {
        if (disposed) return closing;
        disposed = true;
        foreach (var turn in Turns) turn.ReleaseHistory();
        _turns.Clear(); _visible.Clear(); pins.Clear();
        return closing = DisposeStoreAsync();
    }
    Task closing = Task.CompletedTask;
    async Task DisposeStoreAsync()
    {
        await Images.ResetAsync(dispose: true);
        await io.WaitAsync();
        try { if (store != null) await Task.Run(store.Dispose); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Next startup removes the orphan. */ }
        finally { io.Release(); }
    }
}

// Session files never overlap the pending-request journal or the browser profile.
// A lease prevents orphan cleanup from touching another running Hoodwin instance.
internal sealed class SessionHistoryStore : IDisposable
{
    const int PageFormatVersion = 1;
    const int MaxPageBytes = 128 * 1024 * 1024;
    readonly object sync = new();
    bool disposed;
    readonly string directory;
    readonly long quota;
    readonly FileStream lease;
    long written;
    public SessionHistoryStore(string root, long quota)
    {
        this.quota = quota;
        root = Path.GetFullPath(root);
        DurableHistory.NoLinks(root);
        Directory.CreateDirectory(root);
        CleanOrphans(root);
        directory = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        lease = new(Path.Combine(directory, "lease"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
    }
    public static void CleanOrphans(string root)
    {
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
        foreach (var candidate in Directory.EnumerateDirectories(root)) {
            if (!Guid.TryParseExact(Path.GetFileName(candidate), "N", out _) || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 || !File.Exists(Path.Combine(candidate, "lease"))) continue;
            try {
                var marker = Path.Combine(candidate, "lease");
                DurableHistory.NoLinks(marker);
                using (new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                DeleteOwnedDirectory(root, candidate);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    static void DeleteOwnedDirectory(string root, string candidate)
    {
        var full = Path.GetFullPath(candidate);
        DurableHistory.NoLinks(full);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(full), "N", out _) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw UiMessage.Resource("CacheDirInvalid").AsException(text => new IOException(text));
        // Flat, owned directories only. Never recursively follow links or unexpected subdirectories.
        var marker = Path.Combine(full, "lease");
        foreach (var file in Directory.EnumerateFiles(full))
            if (!file.Equals(marker, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
        File.Delete(marker);
        Directory.Delete(full);
    }
    string Write(Action<BinaryWriter> write)
    {
        lock (sync) {
        if (disposed) throw UiMessage.Resource("HistoryFinished").AsException(text => new IOException(text));
        var file = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        try {
            using (var stream = new FileStream(file + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                using var writer = new BinaryWriter(stream); write(writer); writer.Flush();
                if (stream.Length > MaxPageBytes || written + stream.Length > quota) throw UiMessage.Resource("DiskLimit").AsException(text => new IOException(text));
                stream.Flush(true);
            }
            File.Move(file + ".tmp", file); written += new FileInfo(file).Length; return file;
        } catch { File.Delete(file + ".tmp"); throw; }
        }
    }
    public void DeleteOwnedFile(string file)
    {
        lock (sync) {
            if (disposed || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), directory, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(Path.GetFileName(file), "N", out _)) return;
            DurableHistory.NoLinks(file);
            var info = new FileInfo(file);
            if (!info.Exists) return;
            long length = info.Length;
            info.Delete(); written -= length;
        }
    }
    public void RetainOnly(HashSet<string> retained)
    {
        lock (sync) {
            foreach (var file in Directory.EnumerateFiles(directory))
                if (!retained.Contains(file)) DeleteOwnedFile(file);
        }
    }
    public string WriteText(string question, string answer) => Write(w => { w.Write(PageFormatVersion); w.Write(question); w.Write(answer); });
    public static (string Question, string Answer) ReadText(string file)
    {
        using var reader = Open(file); return (ReadString(reader), ReadString(reader));
    }
    public string WriteImage(ResponseImage image) => Write(w => {
        w.Write(PageFormatVersion); w.Write(image.Bytes?.Length ?? 0);
        if (image.Bytes != null) w.Write(image.Bytes);
    });
    public static byte[] ReadImageBytes(string file)
    {
        using var reader = Open(file); int length = reader.ReadInt32();
        if (length <= 0 || length > ImageSelection.MaxBytes) throw UiMessage.Resource("ImageLengthInvalid").AsException(text => new InvalidDataException(text));
        var bytes = reader.ReadBytes(length); if (bytes.Length != length) throw new EndOfStreamException(); return bytes;
    }
    static BinaryReader Open(string file)
    {
        var stream = File.OpenRead(file); var reader = new BinaryReader(stream);
        try {
            if (stream.Length > MaxPageBytes || reader.ReadInt32() != PageFormatVersion) throw UiMessage.Resource("HistoryPageInvalid").AsException(text => new InvalidDataException(text));
            return reader;
        } catch { reader.Dispose(); throw; }
    }
    static string ReadString(BinaryReader reader, int maximum = MaxPageBytes)
    {
        int length;
        try { length = reader.Read7BitEncodedInt(); } catch (FormatException ex) { throw UiMessage.Resource("TextLengthInvalid").AsException(text => new InvalidDataException(text, ex)); }
        if (length < 0 || length > maximum || length > reader.BaseStream.Length - reader.BaseStream.Position) throw UiMessage.Resource("TextLengthInvalid").AsException(text => new InvalidDataException(text));
        return System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
    }
    public void Dispose() { lock (sync) { disposed = true; lease.Dispose(); if (Directory.Exists(directory)) DeleteOwnedDirectory(Path.GetDirectoryName(directory)!, directory); } }
}

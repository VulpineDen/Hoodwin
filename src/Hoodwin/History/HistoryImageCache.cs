using System.Windows.Media.Imaging;

// UI-thread-owned ID index and LRU. File reads/decoding never hold the text-page gate.
internal sealed class HistoryImageCache(Func<ResponseImage, Task<string>> save, Func<string, Task<byte[]>>? read = null, Func<string, Task>? deleteTemporary = null)
{
    readonly Dictionary<string, Entry> _entries = [];
    readonly Dictionary<ResponseImage, Entry> _images = [];
    readonly LinkedList<Entry> _lru = [];
    readonly SemaphoreSlim _worker = new(1);
    readonly Func<string, Task<byte[]>> read = read ?? (file => Task.Run(() => SessionHistoryStore.ReadImageBytes(file)));
    long _limit = HistoryLimits.DefaultImageMiB * HistoryLimits.BytesPerMiB;
    int _generation;
    Task? _trimming;
    bool _disposed;
    public event Action? StatusChanged;
    UiMessage? notice;
    public string? Notice => notice?.ToString();
    public long ResidentBytes => _entries.Values.Sum(e => e.Image.ResidentBytes);
    public long Limit => _limit;
    public int Count => _entries.Count;
    public bool Contains(ResponseImage image) => !_disposed && _images.ContainsKey(image);
    internal int ReadCount { get; private set; }
    internal sealed class Entry(string key, ResponseImage image, ChatTurn owner)
    {
        public string Key = key;
        public ResponseImage Image = image;
        public ChatTurn Owner = owner;
        public string? File;
        public UiMessage? Error;
        public bool Waiting;
        public LinkedListNode<Entry>? Node;
        public readonly HashSet<Lease> Views = [];
        public Task? Loading;
        public long EncodedLength = image.Bytes?.LongLength ?? 0;
    }
    public sealed class Lease : IDisposable
    {
        readonly HistoryImageCache cache;
        readonly Entry entry;
        readonly Action changed;
        bool released;
        internal Lease(HistoryImageCache cache, Entry entry, Action changed) { this.cache = cache; this.entry = entry; this.changed = changed; }
        public BitmapSource? Bitmap => released ? null : entry.Image.CachedBitmap;
        public string? Error => entry.Error?.ToString();
        public bool Waiting => entry.Waiting;
        public Task Ready => entry.Loading ?? Task.CompletedTask;
        internal void Notify() { if (!released) changed(); }
        public void Dispose()
        {
            if (released) return; released = true; entry.Views.Remove(this);
            cache.WakeWaiting(); _ = cache.TrimAsync();
        }
        public void Retry() { if (!released) { entry.Error = null; cache.Start(entry); } }
    }
    public void Observe(ChatTurn turn)
    {
        if (_disposed) return;
        if (turn.SentImage != null) Register(turn.Id + ":sent", turn.SentImage, turn);
        foreach (var image in turn.ResponseImages) Register(turn.Id + ":received:" + image.Id, image, turn);
    }
    public ResponseImage Receive(ChatTurn turn, ReceivedImage received)
    {
        var key = turn.Id + ":received:" + received.Id;
        if (_entries.TryGetValue(key, out var existing) && existing.Image.State == received.State &&
            existing.Image.Notice == received.Notice && existing.Image.UnavailableReason == received.UnavailableReason) return existing.Image;
        var image = new ResponseImage(received.Id, received.State, received.TakeHistoryBytes()) { UnavailableReason = received.UnavailableReason, Notice = received.Notice };
        image.SetDimensions(received.Width, received.Height);
        Register(key, image, turn);
        return image;
    }

    void Register(string key, ResponseImage image, ChatTurn turn)
    {
        if (!_entries.TryGetValue(key, out var entry)) {
            entry = new(key, image, turn) { File = image.ArchiveFile, EncodedLength = image.Bytes?.LongLength ?? image.EncodedLength };
            _entries.Add(key, entry);
            _images[image] = entry;
            entry.Node = _lru.AddLast(entry);
        } else if (entry.Image != image) {
            // A loading placeholder becomes a ready/unavailable receipt under the same identity.
            _images.Remove(entry.Image);
            _images[image] = entry;
            entry.Image = image;
            entry.File = image.ArchiveFile;
            entry.EncodedLength = image.Bytes?.LongLength ?? image.EncodedLength;
            entry.Error = null;
            Notify(entry); if (entry.Views.Count > 0) Start(entry);
        }
    }
    public Lease Acquire(ResponseImage image, Action changed)
    {
        if (_disposed || !_images.TryGetValue(image, out var entry)) throw UiMessage.Resource("ImageOtherSession").AsException(text => new InvalidOperationException(text));
        if (entry.Node != null) { _lru.Remove(entry.Node); _lru.AddLast(entry.Node); }
        var lease = new Lease(this, entry, changed); entry.Views.Add(lease); Start(entry); return lease;
    }
    void Start(Entry entry)
    {
        if (entry.Loading is { IsCompleted: false } || _disposed) return;
        var loading = LoadAsync(entry, _generation); entry.Loading = loading;
        _ = ReleaseCompletedTaskAsync(entry, loading);
    }
    static async Task ReleaseCompletedTaskAsync(Entry entry, Task loading)
    {
        try { await loading; }
        finally { if (entry.Loading == loading) entry.Loading = null; }
    }
    bool Current(Entry entry, int epoch) => !_disposed && epoch == _generation && _entries.GetValueOrDefault(entry.Key) == entry;
    async Task LoadAsync(Entry entry, int epoch)
    {
        // Return the lease/placeholder and give text layout a chance before any media work.
        await Task.Yield();
        await _worker.WaitAsync();
        try {
            if (!Current(entry, epoch) || entry.Views.Count == 0 || entry.Image.State != "ready") return;
            entry.Waiting = false;
            if (entry.Image.CachedBitmap != null) { Notify(entry); return; }
            var image = entry.Image;
            byte[]? bytes = image.Bytes;
            long additional = (bytes == null ? entry.EncodedLength : 0) + image.EstimatedDecodedBytes;
            if (!await MakeRoomAsync(additional, entry)) { entry.Waiting = true; Notify(entry); return; }
            if (bytes == null) {
                if (entry.File == null) throw UiMessage.Resource("NoLocalImage").AsException(text => new IOException(text));
                ReadCount++; bytes = await ReadEntryAsync(entry);
            }
            if (!Current(entry, epoch) || entry.Views.Count == 0 || entry.Image != image) return;
            if (image.PixelWidth == 0) await Task.Run(() => image.Describe(bytes));
            additional = (image.Bytes == null ? bytes.LongLength : 0) + image.EstimatedDecodedBytes;
            if (!await MakeRoomAsync(additional, entry)) { entry.Waiting = true; Notify(entry); return; }
            var bitmap = await Task.Run(() => image.DecodeForCache(bytes));
            if (!Current(entry, epoch) || entry.Views.Count == 0 || entry.Image != image) return;
            image.Restore(bytes, bitmap); entry.Error = null; Notify(entry);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException) {
            if (Current(entry, epoch)) { entry.Error = UiMessage.Resource("LoadImageRetry"); Notify(entry); }
        } finally { _worker.Release(); }
    }
    static void Notify(Entry entry) { foreach (var view in entry.Views.ToArray()) view.Notify(); }
    async Task<bool> MakeRoomAsync(long additional, Entry? exclude = null)
    {
        foreach (var old in _lru.ToArray()) {
            if (ResidentBytes + additional <= _limit) break;
            if (old == exclude || old.Views.Count > 0 || old.Image.ResidentBytes == 0) continue;
            if (!old.Owner.Complete && old.Image == old.Owner.SentImage) { old.Image.ReleaseBitmap(); continue; }
            if (old.Image.Bytes != null && old.File == null) {
                if (old.Image.PixelWidth == 0) await Task.Run(() => old.Image.Describe(old.Image.Bytes!));
                old.EncodedLength = old.Image.Bytes.LongLength;
                try { old.File = await save(old.Image); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Report(UiMessage.Resource("TempImageFull"));
                    return false;
                }
            }
            if (old.Views.Count == 0) old.Image.ReleaseResident();
        }
        return ResidentBytes + additional <= _limit;
    }
    void Report(UiMessage? value)
    {
        if (Nullable.Equals(notice, value)) return;
        notice = value;
        StatusChanged?.Invoke();
    }
    public Task TrimAsync(bool retry = false)
    {
        if (_disposed || (Notice != null && !retry)) return Task.CompletedTask;
        if (_trimming is { IsCompleted: false }) return _trimming;
        return _trimming = TrimCoreAsync(retry);
    }
    async Task TrimCoreAsync(bool retry)
    {
        await _worker.WaitAsync();
        try { if (retry) Report(null); if (!_disposed) await MakeRoomAsync(0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            Report(UiMessage.Resource("TempImageFailed"));
        } finally { _worker.Release(); }
        WakeWaiting();
    }
    void WakeWaiting()
    {
        foreach (var entry in _entries.Values.Where(e => e.Waiting && e.Views.Count > 0).ToArray()) Start(entry);
    }
    public async Task SetLimitAsync(long bytes) { _limit = bytes; await TrimAsync(); WakeWaiting(); }
    Task<byte[]> ReadEntryAsync(Entry entry) => entry.Image.ArchiveFile != null
        ? Task.Run(() => DurableHistory.ReadImage(entry.File!)) : read(entry.File!);
    public async Task<byte[]?> ExportAsync(ResponseImage image)
    {
        await _worker.WaitAsync();
        try {
            if (image.State != "ready") return null;
            if (image.Bytes != null) return image.Bytes;
            if (!_images.TryGetValue(image, out var entry) || entry.File == null)
                throw UiMessage.Resource("NoImageToSave").AsException(text => new IOException(text));
            return await ReadEntryAsync(entry);
        } finally { _worker.Release(); }
    }
    public async Task ForgetAsync(ChatTurn turn)
    {
        if (!_entries.Values.Any(entry => entry.Owner == turn)) return;
        await _worker.WaitAsync();
        try {
            foreach (var entry in _entries.Values.Where(e => e.Owner == turn).ToArray()) {
                if (entry.Image.ArchiveFile == null && entry.File != null && deleteTemporary != null)
                    await deleteTemporary(entry.File);
                RemoveEntry(entry, UiMessage.Resource("HistoryRemoved"));
            }
        } finally { _worker.Release(); }
    }
    public async Task ResetAsync(ChatTurn? pending = null, bool dispose = false, Func<HashSet<string>, Task>? releaseFiles = null)
    {
        _generation++; _disposed |= dispose;
        await _worker.WaitAsync();
        try {
            foreach (var entry in _entries.Values.Where(e => e.Owner != pending).ToArray()) {
                RemoveEntry(entry, UiMessage.Resource("HistoryEnded"));
            }
            if (releaseFiles != null) {
                var retained = _entries.Values.Where(e => e.Owner == pending && e.Image.ArchiveFile == null)
                    .Select(e => e.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                // A late reply image may spill as soon as the worker is released.
                await releaseFiles(retained);
            }
            Report(null);
        } finally { _worker.Release(); }
    }
    void RemoveEntry(Entry entry, UiMessage reason)
    {
        entry.Image.ReleaseResident();
        _images.Remove(entry.Image);
        _entries.Remove(entry.Key);
        if (entry.Node != null) _lru.Remove(entry.Node);
        entry.Error = reason;
        Notify(entry);
    }
}

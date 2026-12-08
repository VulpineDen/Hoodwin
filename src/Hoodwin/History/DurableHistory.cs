using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// Only completed Hoodwin turns enter this archive. The remote conversation and receipt
// journal are never read or changed here. Callers serialize archive operations.
internal sealed class DurableHistory(string root, string? legacyRoot = null)
{
    public string Root { get; } = Path.GetFullPath(root);
    public static DurableHistory ForProfile(string directory)
    {
        var parent = Path.Combine(directory, "saved-history");
        return new(Path.Combine(parent, "feed"), parent);
    }
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal sealed record IndexEntry(string Id, string Folder, long TextBytes, string Chat, OrdinaryTurnFailure? Failure = null);
    internal sealed record TextSource(DurableHistory Archive, IndexEntry Entry, int Page)
    {
        public ChatTurn Read() => Archive.ReadTurn(Entry);
    }
    public const int PageSize = 7;
    const int IndexFormatVersion = 1, TurnFormatVersion = 1;
    const long MaxIndexBytes = 64L * 1024 * 1024, MaxTurnJsonBytes = 768L * 1024 * 1024;
    internal sealed record Index(int Version, List<IndexEntry> Turns);
    internal sealed record Media(string Id, string State, string? File, long Length, int Width, int Height,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UnavailableReason = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImageNotice? Notice = null);
    internal sealed record Turn(int Version, string Id, string Chat, string Question, string Answer,
        string? AgentName, string? ImageName, Media? Sent, Media[] Received, bool Markdown, HistoryOrigin? Origin, string? GeneratedPrefix = null,
        OrdinaryTurnFailure? Failure = null);
    static string Key(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    static bool ValidKey(string key) => key != null && key.Length == SHA256.HashSizeInBytes * 2 && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static void CommitMove(Action move)
    {
        const int CommitRetryCount = 3, FirstCommitRetryDelayMs = 50;
        // Windows readers/scanners may briefly deny a rename after the last file close.
        // Retry only the atomic commit, on the IO worker; permanent failures stay visible.
        for (int attempt = 0; ; attempt++) {
            try { move(); return; }
            catch (Exception ex) when (attempt < CommitRetryCount && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(FirstCommitRetryDelayMs << attempt); }
        }
    }
    internal static void NoLinks(string path)
    {
        for (var item = new FileInfo(Path.GetFullPath(path)); item != null; item = item.Directory == null ? null : new FileInfo(item.Directory.FullName))
            if ((File.Exists(item.FullName) || Directory.Exists(item.FullName)) && (File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
                throw UiMessage.Resource("HistoryNoLinks").AsException(text => new IOException(text));
    }
    static T ReadJson<T>(string path, long maximum)
    {
        NoLinks(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > maximum) throw UiMessage.Resource("HistoryFileLimit").AsException(text => new InvalidDataException(text));
        try { return JsonSerializer.Deserialize<T>(stream) ?? throw UiMessage.Resource("HistoryEmpty").AsException(text => new InvalidDataException(text)); }
        catch (JsonException ex) { throw UiMessage.Resource("BadSavedHistory").AsException(text => new InvalidDataException(text, ex)); }
    }
    static void WriteJson<T>(string path, T value, long maximum = MaxTurnJsonBytes)
    {
        NoLinks(path); NoLinks(path + ".tmp");
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None)) {
            JsonSerializer.Serialize(stream, value, Json);
            if (stream.Length > maximum) throw UiMessage.Resource("MetaLimit").AsException(text => new IOException(text));
            stream.Flush(true);
        }
        WindowsFileReplacement.Commit(path);
    }
    Index ReadIndex()
    {
        NoLinks(Root);
        var file = Path.Combine(Root, "index.json");
        if (!File.Exists(file)) return new(IndexFormatVersion, []);
        var index = ReadJson<Index>(file, MaxIndexBytes);
        if (index.Version != IndexFormatVersion || index.Turns == null ||
            index.Turns.Any(t => t == null || t.Chat == null || string.IsNullOrEmpty(t.Id) || !ValidKey(t.Folder) || t.Folder != Key(t.Id) ||
                t.TextBytes < HistoryLimits.TurnOverheadBytes || (t.Failure is { } failure && !Enum.IsDefined(failure))) ||
            index.Turns.Select(t => t.Id).Distinct().Count() != index.Turns.Count)
            throw UiMessage.Resource("BadSavedIndex").AsException(text => new InvalidDataException(text));
        return index;
    }
    public async Task SaveAsync(HistoryBuffer buffer, IEnumerable<ChatTurn> turns,
        int depth = HistoryLimits.DefaultDepth, IReadOnlySet<string>? removed = null)
    {
        var index = await Task.Run(ReadIndex);
        var known = index.Turns.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        bool changed = false;
        foreach (var turn in turns.Where(t => t.Complete && !t.ArchiveExcluded && !t.SessionOnly)) {
            if (!known.Add(turn.Id)) continue;
            var text = await buffer.ExportTextAsync(turn);
            var folder = Key(turn.Id); var destination = Path.Combine(Root, folder);
            var staging = Path.Combine(Root, folder + ".pending");
            await Task.Run(() => {
                NoLinks(staging); if (Directory.Exists(staging)) DeleteTree(staging); Directory.CreateDirectory(staging);
                Directory.CreateDirectory(Path.Combine(staging, "images"));
            });
            var ordinal = 0;
            async Task<Media> Export(ResponseImage image)
            {
                var bytes = await buffer.Images.ExportAsync(image);
                string? name = null;
                if (bytes != null) {
                    if (image.PixelWidth == 0) await Task.Run(() => image.Describe(bytes));
                    const int archivePrefixBytes = 2;
                    var extension = bytes.Length >= ImageFileSignatures.Png.Length && bytes.AsSpan().StartsWith(ImageFileSignatures.Png[..archivePrefixBytes]) ? ".png"
                        : bytes.Length >= ImageFileSignatures.Jpeg.Length && bytes.AsSpan().StartsWith(ImageFileSignatures.Jpeg[..archivePrefixBytes]) ? ".jpg" : ".image";
                    name = ordinal++ + extension;
                    var file = Path.Combine(staging, "images", name);
                    await Task.Run(() => { NoLinks(file); using var stream = File.Create(file); stream.Write(bytes); stream.Flush(true); });
                }
                return new(image.Id, bytes == null ? "unavailable" : "ready", name, bytes?.LongLength ?? 0, image.PixelWidth, image.PixelHeight, image.UnavailableReason, image.Notice);
            }
            var sent = turn.SentImage == null ? null : await Export(turn.SentImage);
            var received = new List<Media>();
            foreach (var image in turn.ResponseImages) received.Add(await Export(image));
            var saved = new Turn(TurnFormatVersion, turn.Id, turn.Chat, text.Question, text.Answer, turn.AgentName, turn.ImageName, sent, [..received], turn.ResponseMarkdown, turn.Origin, turn.GeneratedPrefix, turn.Failure);
            long size = Cost(saved);
            await Task.Run(() => {
                WriteJson(Path.Combine(staging, "turn.json"), saved);
                // An interrupted index commit may leave a complete but unindexed folder.
                // Replace only that deterministic owned folder before retrying the commit.
                if (Directory.Exists(destination)) DeleteTree(destination);
                CommitMove(() => Directory.Move(staging, destination));
                index.Turns.Add(new(turn.Id, folder, size, turn.Chat, turn.Failure));
            });
            changed = true;
        }
        await Task.Run(() => {
            if (removed != null) changed |= index.Turns.RemoveAll(t => removed.Contains(t.Id)) > 0;
            if (index.Turns.Count > depth) {
                index.Turns.RemoveRange(0, index.Turns.Count - depth);
                changed = true;
            }
            if (changed) WriteJson(Path.Combine(Root, "index.json"), index, MaxIndexBytes);
            // The published index owns the feed. A retry also finishes interrupted cleanup.
            if (!Directory.Exists(Root)) return;
            var retained = index.Turns.Select(t => t.Folder).ToHashSet(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateDirectories(Root)) {
                var name = Path.GetFileName(path);
                if ((ValidKey(name) && !retained.Contains(name)) ||
                    (name.EndsWith(".pending", StringComparison.Ordinal) && ValidKey(name[..^".pending".Length])))
                    DeleteTree(path);
            }
        });
    }
    static long Cost(Turn turn) => HistoryLimits.TurnBytes(
        turn.Question.Length + (turn.GeneratedPrefix?.Length ?? 0), turn.Answer.Length, turn.Received.Length + (turn.Sent == null ? 0 : 1));
    public Task<List<ChatTurn>> RestoreAsync(int maximumTurns, int? preload = null) => Task.Run(() => {
        var entries = ReadIndex().Turns.TakeLast(maximumTurns).ToArray();
        var result = new List<ChatTurn>(entries.Length);
        foreach (var entry in entries) {
            if (preload == null) { result.Add(ReadTurn(entry)); continue; }
            int fromTail = entries.Length - result.Count - 1;
            int page = fromTail < preload.Value ? 0 : 1 + (fromTail - preload.Value) / PageSize;
            var turn = new ChatTurn(entry.Id, entry.Chat, "") { Complete = true, Failure = entry.Failure,
                Submitted = entry.Failure is null or OrdinaryTurnFailure.ObservationInterrupted or OrdinaryTurnFailure.ReplyInterrupted, GenerationComplete = entry.Failure == null };
            turn.SetArchivePage(new(this, entry, page), loaded: false);
            result.Add(turn);
        }
        return result;
    });
    ChatTurn ReadTurn(IndexEntry entry)
    {
        const int JsonExpansionFactor = 6, JsonMetadataAllowanceBytes = 65_536;
        var directory = Path.Combine(Root, entry.Folder);
        var saved = ReadJson<Turn>(Path.Combine(directory, "turn.json"), Math.Min(MaxTurnJsonBytes, entry.TextBytes * JsonExpansionFactor + JsonMetadataAllowanceBytes));
        if (saved.Version != TurnFormatVersion || saved.Id != entry.Id || saved.Chat != entry.Chat || saved.Failure != entry.Failure || saved.Question == null || saved.Answer == null ||
            saved.Received == null || Cost(saved) != entry.TextBytes)
            throw UiMessage.Resource("BadSavedTurn").AsException(text => new InvalidDataException(text));
        ResponseImage Import(Media media)
        {
            if (media == null || string.IsNullOrEmpty(media.Id) || media.State is not ("ready" or "unavailable") || media.Length < 0 || media.Length > ImageSelection.MaxBytes)
                throw UiMessage.Resource("SavedImageMetadata").AsException(text => new InvalidDataException(text));
            string? path = null;
            if (media.State == "ready") {
                if (string.IsNullOrEmpty(media.File) || Path.GetFileName(media.File) != media.File || media.File.Contains(':') || media.File.Contains('\\') || media.File.Contains('/'))
                    throw UiMessage.Resource("SavedImagePath").AsException(text => new InvalidDataException(text));
                path = Path.Combine(directory, "images", media.File); NoLinks(path);
            }
            var image = new ResponseImage(media.Id, media.State) { ArchiveFile = path, EncodedLength = media.Length, UnavailableReason = media.UnavailableReason, Notice = media.Notice };
            image.SetDimensions(media.Width, media.Height); return image;
        }
        return new ChatTurn(saved.Id, saved.Chat, saved.Question, saved.GeneratedPrefix) { Response = saved.Answer, ResponseMarkdown = saved.Markdown, Complete = true, Failure = saved.Failure,
            Submitted = saved.Failure is null or OrdinaryTurnFailure.ObservationInterrupted or OrdinaryTurnFailure.ReplyInterrupted, GenerationComplete = saved.Failure == null, Origin = saved.Origin, AgentName = saved.AgentName, ImageName = saved.ImageName,
            SentImage = saved.Sent == null ? null : Import(saved.Sent), ResponseImages = saved.Received.Select(Import).ToArray() };
    }
    public static byte[] ReadImage(string path)
    {
        NoLinks(path);
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > ImageSelection.MaxBytes) throw UiMessage.Resource("SavedImageSize").AsException(text => new InvalidDataException(text));
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
    public Task<long> SizeAsync() => Task.Run(() => Inventory(Root).Files.Sum(f => new FileInfo(f).Length));
    public Task ClearAsync() => Task.Run(() => {
        var directory = legacyRoot ?? Root;
        // Keep the index authoritative even if deleting many media files is interrupted.
        if (Directory.Exists(directory)) {
            Inventory(directory);
            var clearing = directory + ".clearing";
            if (Directory.Exists(clearing)) DeleteTree(clearing);
            CommitMove(() => Directory.Move(directory, clearing));
            DeleteTree(clearing);
        } else FinishClear();
    });
    internal void FinishClear()
    {
        var clearing = (legacyRoot ?? Root) + ".clearing";
        if (Directory.Exists(clearing)) DeleteTree(clearing);
    }
    // Validate the entire tree before deleting anything; never traverse junctions or symlinks.
    static (List<string> Files, List<string> Directories) Inventory(string root)
    {
        root = Path.GetFullPath(root); NoLinks(root);
        var files = new List<string>(); var directories = new List<string>();
        if (!Directory.Exists(root)) return (files, directories);
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory)) {
            NoLinks(directory); directories.Add(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory)) {
                if (!Path.GetFullPath(path).StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw UiMessage.Resource("WrongHistoryPath").AsException(text => new IOException(text));
                NoLinks(path);
                if (Directory.Exists(path)) pending.Push(path); else files.Add(path);
            }
        }
        return (files, directories);
    }
    static void DeleteTree(string root)
    {
        var inventory = Inventory(root);
        foreach (var file in inventory.Files) File.Delete(file);
        foreach (var directory in inventory.Directories.AsEnumerable().Reverse()) Directory.Delete(directory);
    }
    public void OpenFolder()
    {
        NoLinks(Root);
        WindowsFolder.Open(Root);
    }
}

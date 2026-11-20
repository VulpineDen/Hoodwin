using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Only completed GameFox turns enter this archive. The remote conversation and receipt
// journal are never read or changed here. Callers serialize archive operations.
internal sealed class DurableHistory(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal sealed record IndexEntry(string Id, string Folder, long TextBytes);
    internal sealed record TextSource(DurableHistory Archive, string Chat, IndexEntry Entry, int Page)
    {
        public ChatTurn Read() => Archive.ReadTurn(Chat, Entry);
    }
    public const int PageSize = 7;
    const int IndexFormatVersion = 1, TurnFormatVersion = 1;
    const long MaxIndexBytes = 64L * 1024 * 1024, MaxTurnJsonBytes = 768L * 1024 * 1024;
    internal sealed record Index(int Version, string Chat, List<IndexEntry> Turns);
    internal sealed record Media(string Id, string State, string? File, long Length, int Width, int Height);
    internal sealed record Turn(int Version, string Id, string Chat, string Question, string Answer,
        string? AgentName, string? ImageName, Media? Sent, Media[] Received, bool Markdown = false);
    string ChatDirectory(string chat)
    {
        if (GameFoxSettings.ParseConversation(chat) != chat) throw new InvalidDataException("Invalid saved-history conversation.");
        return Path.Combine(Root, chat);
    }
    static string Key(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    static bool ValidKey(string key) => key != null && key.Length == SHA256.HashSizeInBytes * 2 && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static void CommitMove(Action move)
    {
        const int CommitRetryCount = 3, FirstCommitRetryDelayMs = 50;
        // Windows readers/scanners may briefly deny a rename after the last file close.
        // Retry only the atomic commit, on the IO worker; permanent failures stay visible.
        for (int attempt = 0; ; attempt++) {
            try { move(); return; }
            catch (IOException) when (attempt < CommitRetryCount) { Thread.Sleep(FirstCommitRetryDelayMs << attempt); }
        }
    }
    internal static void NoLinks(string path)
    {
        for (var item = new FileInfo(Path.GetFullPath(path)); item != null; item = item.Directory == null ? null : new FileInfo(item.Directory.FullName))
            if ((File.Exists(item.FullName) || Directory.Exists(item.FullName)) && (File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("History paths cannot contain links.");
    }
    static T ReadJson<T>(string path, long maximum)
    {
        NoLinks(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > maximum) throw new InvalidDataException("Saved history exceeds its file limit.");
        try { return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("Empty saved history."); }
        catch (JsonException ex) { throw new InvalidDataException("Saved history is damaged. Its files have been preserved.", ex); }
    }
    static void WriteJson<T>(string path, T value, long maximum = MaxTurnJsonBytes)
    {
        NoLinks(path); NoLinks(path + ".tmp");
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None)) {
            JsonSerializer.Serialize(stream, value, Json);
            if (stream.Length > maximum) throw new IOException("Saved history metadata limit reached. Existing files are preserved.");
            stream.Flush(true);
        }
        CommitMove(() => File.Move(path + ".tmp", path, true));
    }
    Index ReadIndex(string chat)
    {
        var directory = ChatDirectory(chat); NoLinks(directory);
        var file = Path.Combine(directory, "index.json");
        if (!File.Exists(file)) return new(IndexFormatVersion, chat, []);
        var index = ReadJson<Index>(file, MaxIndexBytes);
        if (index.Version != IndexFormatVersion || index.Chat != chat || index.Turns == null ||
            index.Turns.Any(t => t == null || string.IsNullOrEmpty(t.Id) || !ValidKey(t.Folder) || t.Folder != Key(t.Id) || t.TextBytes < HistoryLimits.TurnOverheadBytes) ||
            index.Turns.Select(t => t.Id).Distinct().Count() != index.Turns.Count)
            throw new InvalidDataException("Invalid saved-history index. Files have been preserved.");
        return index;
    }
    public async Task SaveAsync(HistoryBuffer buffer, IEnumerable<ChatTurn> turns)
    {
        foreach (var group in turns.Where(t => t.Complete && !t.ArchiveExcluded).GroupBy(t => t.Chat)) {
            var index = await Task.Run(() => ReadIndex(group.Key));
            var directory = ChatDirectory(group.Key);
            var known = index.Turns.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            bool changed = false;
            foreach (var turn in group) {
                if (!known.Add(turn.Id)) continue;
                var text = await buffer.ExportTextAsync(turn);
                var folder = Key(turn.Id); var destination = Path.Combine(directory, folder);
                var staging = Path.Combine(directory, folder + ".pending");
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
                    return new(image.Id, bytes == null ? "unavailable" : "ready", name, bytes?.LongLength ?? 0, image.PixelWidth, image.PixelHeight);
                }
                var sent = turn.SentImage == null ? null : await Export(turn.SentImage);
                var received = new List<Media>();
                foreach (var image in turn.ResponseImages) received.Add(await Export(image));
                var saved = new Turn(TurnFormatVersion, turn.Id, turn.Chat, text.Question, text.Answer, turn.AgentName, turn.ImageName, sent, [..received], turn.ResponseMarkdown);
                long size = Cost(saved);
                await Task.Run(() => {
                    WriteJson(Path.Combine(staging, "turn.json"), saved);
                    // An interrupted index commit may leave a complete but unindexed folder.
                    // Replace only that deterministic owned folder before retrying the commit.
                    if (Directory.Exists(destination)) DeleteTree(destination);
                    CommitMove(() => Directory.Move(staging, destination));
                    index.Turns.Add(new(turn.Id, folder, size));
                });
                changed = true;
            }
            // Commit the index once per batch, not once per turn in a long session.
            if (changed) await Task.Run(() => WriteJson(Path.Combine(directory, "index.json"), index, MaxIndexBytes));
        }
    }
    static long Cost(Turn turn) => HistoryLimits.TurnBytes(
        turn.Question.Length, turn.Answer.Length, turn.Received.Length + (turn.Sent == null ? 0 : 1));
    public Task<List<ChatTurn>> RestoreAsync(string chat, long budget, int maximumTurns, bool paged = false) => Task.Run(() => {
        var index = ReadIndex(chat); var result = new List<ChatTurn>(); long used = 0;
        foreach (var entry in index.Turns.AsEnumerable().Reverse()) {
            if (result.Count >= maximumTurns || entry.TextBytes > budget - used) break;
            var source = new TextSource(this, chat, entry, result.Count / PageSize);
            var turn = !paged || result.Count < PageSize ? ReadTurn(chat, entry)
                : new ChatTurn(entry.Id, chat, "") { Complete = true, Submitted = true, GenerationComplete = true };
            if (paged) turn.SetArchivePage(source, loaded: result.Count < PageSize);
            result.Add(turn); used += entry.TextBytes;
        }
        result.Reverse(); return result;
    });
    ChatTurn ReadTurn(string chat, IndexEntry entry)
    {
        const int JsonExpansionFactor = 6, JsonMetadataAllowanceBytes = 65_536;
        var directory = Path.Combine(ChatDirectory(chat), entry.Folder);
        var saved = ReadJson<Turn>(Path.Combine(directory, "turn.json"), Math.Min(MaxTurnJsonBytes, entry.TextBytes * JsonExpansionFactor + JsonMetadataAllowanceBytes));
        if (saved.Version != TurnFormatVersion || saved.Id != entry.Id || saved.Chat != chat || saved.Question == null || saved.Answer == null ||
            saved.Received == null || saved.Received.Length > ResponseContent.MaxImageEntries || Cost(saved) != entry.TextBytes)
            throw new InvalidDataException("Invalid saved-history turn. Files have been preserved.");
        ResponseImage Import(Media media)
        {
            if (media == null || string.IsNullOrEmpty(media.Id) || media.State is not ("ready" or "unavailable") || media.Length < 0 || media.Length > ImageSelection.MaxBytes)
                throw new InvalidDataException("Invalid saved image metadata.");
            string? path = null;
            if (media.State == "ready") {
                if (string.IsNullOrEmpty(media.File) || Path.GetFileName(media.File) != media.File || media.File.Contains(':') || media.File.Contains('\\') || media.File.Contains('/'))
                    throw new InvalidDataException("Invalid saved image path.");
                path = Path.Combine(directory, "images", media.File); NoLinks(path);
            }
            var image = new ResponseImage(media.Id, media.State) { ArchiveFile = path, EncodedLength = media.Length };
            image.SetDimensions(media.Width, media.Height); return image;
        }
        return new ChatTurn(saved.Id, chat, saved.Question) { Response = saved.Answer, ResponseMarkdown = saved.Markdown, Complete = true, Submitted = true,
            GenerationComplete = true, AgentName = saved.AgentName, ImageName = saved.ImageName,
            SentImage = saved.Sent == null ? null : Import(saved.Sent), ResponseImages = saved.Received.Select(Import).ToArray() };
    }
    public static byte[] ReadImage(string path)
    {
        NoLinks(path);
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > ImageSelection.MaxBytes) throw new InvalidDataException("Invalid saved image size.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
    public Task<long> SizeAsync() => Task.Run(() => Inventory(Root).Files.Sum(f => new FileInfo(f).Length));
    public Task ClearAsync() => Task.Run(() => { if (Directory.Exists(Root)) DeleteTree(Root); });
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
                    throw new IOException("History path is outside its root.");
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
        NoLinks(Root); Directory.CreateDirectory(Root);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + Root + "\"") { UseShellExecute = true });
    }
}

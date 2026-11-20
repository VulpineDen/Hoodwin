using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class DataSelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const string Other = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    static ChatTurn Turn(int number, int length = 800) => new("saved-" + number, Chat, new string((char)('a' + number % 20), length)) {
        Response = "Answer " + number + "\n\n  preserved spacing\nlast line", Complete = true, Submitted = true, GenerationComplete = true, AgentName = "Nova"
    };
    static byte[] Png()
    {
        var bitmap = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)180, 32 * 32 * 4).ToArray(), 32 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("saved history: " + name, pass);
        var root = Path.Combine(directory, "data"); Directory.CreateDirectory(root);
        var path = Path.Combine(root, "user.json"); var browser = new Stage3SelfTest.FakeBrowser();
        var limits = new HistoryLimits(16000, 1000, 4_000_000);
        using var user = new UserConversation(browser, path, limits);
        user.Buffer.Add(Turn(0)); await user.EndSessionAsync();
        Check("default off writes no durable files and starts empty", !new GameFoxSettings().SaveHistoryEnabled && !Directory.Exists(user.Archive.Root) && user.History.Count == 0);
        user.SaveHistoryEnabled = true; var png = Png();
        for (int i = 0; i < 18; i++) {
            var turn = Turn(i);
            turn.SentImage = new("sent", "ready", png.ToArray());
            turn.ResponseImages = [new("answer-image", "ready", png.ToArray())];
            _ = turn.SentImage.Bitmap; _ = turn.ResponseImages[0].Bitmap;
            user.Buffer.Add(turn);
        }
        await user.Buffer.TrimAsync();
        Check("fixture has text and images spilled before saving", !user.History[0].TextResident && user.History[0].SentImage!.Bytes == null);
        await user.EndSessionAsync();
        var archiveDirectory = Path.Combine(user.Archive.Root, Chat); var indexPath = Path.Combine(archiveDirectory, "index.json");
        DurableHistory.Index Index() => JsonSerializer.Deserialize<DurableHistory.Index>(File.ReadAllText(indexPath))!;
        Check("game-session end saves all completed RAM and spilled content", user.History.Count == 0 && Index().Turns.Count == 18 && Directory.GetFiles(archiveDirectory, "*.png", SearchOption.AllDirectories).Length == 36);
        using var restarted = new UserConversation(browser, path, limits) { SaveHistoryEnabled = true };
        restarted.Load();
        Check("startup does not restore before attachment", restarted.History.Count == 0);
        await restarted.BeginSessionAsync(Chat);
        Check("restart restores newest whole turns within quarter budget", restarted.History.Count == 1 && restarted.History[0].Id == "saved-17" && restarted.Buffer.TextBytes <= limits.TextHigh / 4 && restarted.History[0].Response == Turn(17).Response && restarted.History[0].AgentName == "Nova");
        var restored = restarted.History[0];
        Check("restoration loads descriptors without image bytes or pixels", restored.SentImage!.Bytes == null && restored.ResponseImages[0].CachedBitmap == null && restarted.Buffer.ImageBytes == 0);
        await restarted.Buffer.Images.SetLimitAsync(100000);
        using (var lease = restarted.Buffer.Images.Acquire(restored.ResponseImages[0], () => { })) {
            await lease.Ready;
            Check("incoming saved image loads lazily through the existing manager", lease.Bitmap != null && restored.ResponseImages[0].Bytes!.SequenceEqual(png));
        }
        using (var lease = restarted.Buffer.Images.Acquire(restored.SentImage!, () => { })) {
            await lease.Ready;
            Check("outgoing saved image loads lazily with original bytes", lease.Bitmap != null && restored.SentImage!.Bytes!.SequenceEqual(png));
        }
        await restarted.BeginSessionAsync(Chat); await restarted.BeginSessionAsync(Chat);
        Check("repeated attachment deduplicates and preserves older unloaded history", Index().Turns.Count == 18 && restarted.History.Count == 1);
        restarted.Buffer.Add(Turn(18)); await restarted.SaveHistoryAsync();
        Check("normal save appends only new turns", Index().Turns.Count == 19);
        long expected = Directory.GetFiles(restarted.Archive.Root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        Check("all saved files are included in exact byte count", await restarted.SavedHistorySizeAsync() == expected);
        await restarted.BeginSessionAsync(Other);
        Check("different conversation never imports another archive", restarted.History.Count == 0);
        await restarted.BeginSessionAsync(Chat);
        restarted.SaveHistoryEnabled = false; var sizeBefore = await restarted.SavedHistorySizeAsync();
        restarted.Buffer.Add(Turn(19)); await restarted.BeginSessionAsync(Chat);
        Check("disabled saving retains old files but neither writes nor restores", restarted.History.Count == 0 && Index().Turns.Count == 19 && await restarted.SavedHistorySizeAsync() == sizeBefore);
        restarted.SaveHistoryEnabled = true; await restarted.BeginSessionAsync(Chat);
        // The newest restored turn has no media. Include an older media turn for clear semantics.
        var older = await restarted.Archive.RestoreAsync(Chat, 100000, 100);
        var mediaTurn = older.First(); restarted.Buffer.Add(mediaTurn); restarted.Buffer.Images.Observe(mediaTurn);
        await restarted.ClearSavedHistoryAsync();
        Check("clear deletes every archive and completed current turn", await restarted.SavedHistorySizeAsync() == 0 && restarted.History.Count == 0);
        Check("clear releases cached images and temporary history without preserving copies", restarted.Buffer.Images.Count == 0 && mediaTurn.SentImage == null &&
            (!Directory.Exists(path + ".history") || !Directory.EnumerateFiles(path + ".history", "*", SearchOption.AllDirectories).Any()));
        restarted.Buffer.Add(Turn(20)); await restarted.SaveHistoryAsync();
        Check("cleared content is not silently rearchived but new turns are saved", Index().Turns.Count == 1 && Index().Turns[0].Id == "saved-20");
        await restarted.BeginSessionAsync(Chat); restarted.Buffer.Add(Turn(21, 10000)); await restarted.BeginSessionAsync(Chat);
        Check("oversized newest turn produces empty restore instead of truncation", restarted.History.Count == 0 && Index().Turns.Count == 2);

        var beforeCorruption = File.ReadAllText(indexPath); File.WriteAllText(indexPath, "{broken");
        restarted.Buffer.Add(Turn(22)); bool failed = false;
        try { await restarted.EndSessionAsync(); } catch (Exception ex) when (ex is IOException or InvalidDataException) { failed = true; }
        Check("damaged archive blocks cleanup and preserves current content", failed && restarted.History.Count == 1 && restarted.ArchiveNotice != null && File.ReadAllText(indexPath) == "{broken");
        File.WriteAllText(indexPath, beforeCorruption); await restarted.SaveHistoryAsync();
        Check("retry after archive repair adds exactly one turn", Index().Turns.Count == 3 && restarted.ArchiveNotice == null);
        // Simulate an interrupted replacement: the committed index remains authoritative.
        File.WriteAllText(indexPath + ".tmp", "{partial");
        await restarted.BeginSessionAsync(Chat);
        Check("interrupted index temp does not replace the committed archive", restarted.History.Count == 1 && restarted.History[0].Id == "saved-22");
        var valid = File.ReadAllText(indexPath);
        var hostile = Index() with { Turns = [new("saved-22", "..", 600)] }; File.WriteAllText(indexPath, JsonSerializer.Serialize(hostile));
        failed = false; try { await restarted.BeginSessionAsync(Chat); } catch (Exception ex) when (ex is IOException or InvalidDataException) { failed = true; }
        Check("archive path traversal is rejected without clearing current history", failed && restarted.History.Count == 1);
        File.WriteAllText(indexPath, valid);

        await ControllerCases(Path.Combine(root, "controller"), Check);
        await PendingCases(Path.Combine(root, "pending"), Check);
        Check("all history checks use local fake transport", browser.Sends == 0);
    }
    static async Task ControllerCases(string directory, Action<string, bool> check)
    {
        Directory.CreateDirectory(directory);
        var browser = new Stage3SelfTest.FakeBrowser(); var processes = new Stage3SelfTest.FakeProcesses();
        var store = new SettingsStore(Path.Combine(directory, "settings.json")); store.Save(new() { ConversationId = Chat, SaveHistoryEnabled = true });
        var user = new UserConversation(browser, Path.Combine(directory, "user.json"));
        var games = new GameSessions(processes, Path.Combine(directory, "games.json"));
        using var controller = new SetupController(browser, store, conversation: user, games: games,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "services.json")));
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        user.Buffer.Add(Turn(100)); await controller.AttachAsync(processes.Process);
        check("accepted same-process F8 saves and restores local history", user.History.Count == 1 && user.History[0].Id == "saved-100");
        processes.Process = processes.Process with { Executable = "another-game" };
        await controller.AttachAsync(processes.Process);
        check("changing games restores the selected conversation", user.History.Count == 1 && games.Current!.Name == "another-game");
        user.Buffer.Add(Turn(101)); processes.Alive = false; games.Poll();
        for (int i = 0; i < 100 && user.HistoryBusy; i++) await Task.Delay(20);
        check("game termination awaits save before clearing local history", user.History.Count == 0 && (await user.Archive.RestoreAsync(Chat, 100000, 100)).Count == 2);
        processes.Alive = true; await controller.AttachAsync(processes.Process);
        using (var form = new Form { Width = 650, Height = 900, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0) }) {
            var panel = new HistoryOptionsPanel(controller); form.Controls.Add(panel); form.Show(); await Task.Delay(80);
            var controls = Descendants(panel).ToArray();
            var option = controls.OfType<CheckBox>().Single(); option.Checked = false;
            check("one visible setting persists disabling both save and restore", !store.Load().SaveHistoryEnabled && !user.SaveHistoryEnabled);
            option.Checked = true;
            check("history controls expose exact size clear and open-folder actions", controls.OfType<Label>().Any(c => c.Text.Contains("bytes)")) && controls.OfType<Button>().Any(b => b.Text == "Clear history") && controls.OfType<Button>().Any(b => b.Text == "Open history folder"));
            using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); bitmap.Save(Path.Combine(directory, "history-options.png"));
        }
        user.Buffer.Add(Turn(102));
        await controller.PrepareExitAsync();
        check("normal Exit awaits all completed history before disposal", (await user.Archive.RestoreAsync(Chat, 100000, 100)).Count == 3 && controller.Busy);
    }
    static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
    static async Task PendingCases(string directory, Action<string, bool> check)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user.json");
        var browser = new Stage3SelfTest.FakeBrowser { Pause = true };
        using (var user = new UserConversation(browser, path) { SaveHistoryEnabled = true }) {
            user.Buffer.Add(Turn(200));
            var sending = user.SendAsync(Chat, "Response at game exit", CancellationToken.None);
            var id = user.Pending!.Id; await user.EndSessionAsync();
            check("game exit preserves a pending receipt without archiving partial text", user.Pending?.Id == id && user.History.Count == 1 && (await user.Archive.RestoreAsync(Chat, 100000, 100)).Count == 1);
            browser.Release.TrySetResult(true); await sending;
            check("late completed response is saved once then removed from ended session", user.History.Count == 0 && user.Pending == null && (await user.Archive.RestoreAsync(Chat, 100000, 100)).Count == 2);
            browser.Pause = true; browser.Release = new();
            using var cancel = new CancellationTokenSource();
            sending = user.SendAsync(Chat, "Clear while response is pending", cancel.Token);
            await user.ClearSavedHistoryAsync();
            check("clear retains receipt identity and persists its exclusion", user.Pending?.ExcludeFromHistory == true && File.Exists(path) && await user.SavedHistorySizeAsync() == 0);
            cancel.Cancel(); try { await sending; } catch (OperationCanceledException) { }
        }
        browser.Pause = false;
        using (var restarted = new UserConversation(browser, path) { SaveHistoryEnabled = true }) {
            restarted.Load(); var sends = browser.Sends; var reads = browser.UserCalls;
            bool refused = false;
            try { await restarted.SendAsync(Chat, null, CancellationToken.None); } catch (IOException) { refused = true; }
            await restarted.SaveHistoryAsync();
            check("an excluded interrupted receipt cannot be read resent or rearchived after restart", refused && restarted.Pending != null &&
                restarted.History.Single().ArchiveExcluded && !restarted.History.Single().Complete && browser.Sends == sends && browser.UserCalls == reads && await restarted.SavedHistorySizeAsync() == 0);
        }
        // A failed normal Exit must leave the buffer usable for a later retry.
        var exitDirectory = Path.Combine(directory, "exit"); Directory.CreateDirectory(exitDirectory);
        var exitBrowser = new Stage3SelfTest.FakeBrowser { Pause = true };
        var store = new SettingsStore(Path.Combine(exitDirectory, "settings.json")); store.Save(new() { ConversationId = Chat, SaveHistoryEnabled = true });
        var exiting = new UserConversation(exitBrowser, Path.Combine(exitDirectory, "user.json"));
        using var controller = new SetupController(exitBrowser, store, conversation: exiting,
            games: new GameSessions(new Stage3SelfTest.FakeProcesses(), Path.Combine(exitDirectory, "games.json")),
            services: new ServiceCoordinator(exitBrowser, Path.Combine(exitDirectory, "service.json")));
        await controller.StartAsync(); await controller.AttachAsync(new Stage3SelfTest.FakeProcesses().Process);
        exiting.Buffer.Add(Turn(201));
        var active = controller.SendTextAsync("Do not lose this pending receipt on Exit");
        File.WriteAllText(exiting.Archive.Root, "block archive directory creation"); bool failed = false;
        try { await controller.PrepareExitAsync(); } catch (IOException) { failed = true; }
        await active;
        check("failed Exit retains completed data and pending journal and releases closing gate", failed && !controller.Busy && exiting.History.Count == 2 && exiting.Pending != null && exiting.ArchiveNotice != null);
        File.Delete(exiting.Archive.Root); await controller.PrepareExitAsync();
        check("Exit retry saves completed turns while the interrupted receipt remains locally preserved", (await exiting.Archive.RestoreAsync(Chat, 100000, 100)).Count == 1 && File.Exists(Path.Combine(exitDirectory, "user.json")));
        bool rejected = false; try { await exiting.BeginSessionAsync(Chat); } catch (InvalidOperationException) { rejected = true; }
        check("new attachment cannot abandon an unresolved receipt", rejected && exiting.Pending != null);
        // A missing saved image should settle as an error without breaking text restoration.
        using var mediaUser = new UserConversation(browser, Path.Combine(directory, "media", "user.json")) { SaveHistoryEnabled = true };
        mediaUser.Buffer.Add(new("media-missing", Chat, "Readable text") { Complete = true, SentImage = new("sent", "ready", Png()) });
        await mediaUser.SaveHistoryAsync(); await mediaUser.BeginSessionAsync(Chat);
        var image = mediaUser.History.Last().SentImage!; File.Delete(image.ArchiveFile!);
        using var lease = mediaUser.Buffer.Images.Acquire(image, () => { }); await lease.Ready;
        check("missing image settles locally while restored text stays readable", lease.Error != null && mediaUser.History.Last().Text == "Readable text");
        await mediaUser.ClearSavedHistoryAsync();
        check("missing image does not prevent clearing the archive", await mediaUser.SavedHistorySizeAsync() == 0);
    }
}

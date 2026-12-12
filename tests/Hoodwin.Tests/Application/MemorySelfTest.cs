using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using B = System.Windows.Media.Imaging;

internal static class MemorySelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("memory: " + name, pass);
        var browser = new Stage3SelfTest.FakeBrowser();
        using var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "memory-user")), new(30_000, 20_000, 4_000_000));
        for (int i = 0; i < 12; i++) user.Buffer.Add(Turn(i, 2000));
        await user.Buffer.TrimAsync();
        Check("text spills to low watermark with stable ordered identities", user.Buffer.TextBytes <= 15_000 && user.History.Count == 12 &&
            user.History.Select(t => t.Id).SequenceEqual(Enumerable.Range(0, 12).Select(i => "turn-" + i)) && !user.History[0].TextResident);
        var png = Png();
        var textBefore = user.History.Select(t => t.TextResident).ToArray();
        user.History[0].SentImage = new("sent", "ready", png.ToArray());
        for (int i = 0; i < 8; i++) {
            user.History[i].ResponseImages = [new("image-" + i, "ready", png.ToArray())];
            _ = user.History[i].ResponseImages[0].Bitmap;
        }
        foreach (var turn in user.History) user.Buffer.Images.Observe(turn);
        var mediaBefore = user.Buffer.ImageBytes;
        await user.Buffer.TrimAsync();
        Check("decoded pixels count and image pressure never evicts text", mediaBefore > 20_000 && user.Buffer.ImageBytes <= 20_000 &&
            textBefore.SequenceEqual(user.History.Select(t => t.TextResident)) && user.History[0].ResponseImages[0].Bytes == null);
        for (int round = 0; round < 3; round++) {
            foreach (var i in new[] { 0, 7, 3, 10, 0 }) {
                var turn = user.History[i];
                using (user.Buffer.Pin(turn)) {
                    await user.Buffer.LoadTextAsync(turn, CancellationToken.None);
                    if (turn.Text != new string((char)('a' + i % 20), 2000) || turn.Response != "answer " + i) throw new InvalidOperationException("Page identity/content mismatch.");
                    if (i < 8) {
                        using var picture = user.Buffer.Images.Acquire(turn.ResponseImages[0], () => { }); await picture.Ready;
                        if (picture.Bitmap == null || !turn.ResponseImages[0].Bytes!.SequenceEqual(png)) throw new InvalidOperationException("Image round trip mismatch.");
                    }
                    if (i == 0) {
                        using var sent = user.Buffer.Images.Acquire(turn.SentImage!, () => { }); await sent.Ready;
                        if (sent.Bitmap == null || !turn.ImageBytes!.SequenceEqual(png)) throw new InvalidOperationException("Outgoing image round trip mismatch.");
                    }
                    await user.Buffer.TrimAsync();
                    if (!turn.TextResident) throw new InvalidOperationException("Visible text page evicted.");
                }
                await user.Buffer.TrimAsync();
            }
        }
        Check("repeated bidirectional paging preserves text, pixels and viewport pins", user.History.Count == 12 && browser.Sends == 0 && user.Buffer.TextBytes <= 30_000 && user.Buffer.ImageBytes <= 20_000);
        var cancel = new CancellationTokenSource(); cancel.Cancel(); bool cancelled = false;
        try { await user.Buffer.LoadTextAsync(user.History[0], cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check("cancelled read does not alter the session", cancelled && user.History.Count == 12);

        var root = Path.Combine(directory, "blocked-history"); File.WriteAllText(root, "block directory creation");
        using (var failed = new HistoryBuffer(root, new(2000, 2000))) {
            failed.Add(Turn(0, 2000)); failed.Add(Turn(1, 2000));
            await failed.TrimAsync();
            Check("failed spill retains its only copy and blocks additional sends", failed.Notice != null && !failed.CanAppend && failed.Turns[0].Text.Length == 2000);
            File.Delete(root); await failed.TrimAsync(retry: true);
            Check("storage retry recovers without losing or duplicating a turn", failed.Notice == null && failed.Turns.Count == 2 && failed.Turns[0].TextFile != null);
            File.Delete(failed.Turns[0].TextFile!); bool readFailed = false;
            try { await failed.LoadTextAsync(failed.Turns[0], CancellationToken.None); } catch (IOException) { readFailed = true; }
            Check("missing disk page reports failure without replacing content with empty text", readFailed && !failed.Turns[0].TextResident);
        }
        using (var quota = new HistoryBuffer(Path.Combine(directory, "quota-history"), new(2000, 2000, 16))) {
            quota.Add(Turn(0, 2000)); quota.Add(Turn(1, 2000)); await quota.TrimAsync();
            Check("disk quota retains resident content and stops growth", quota.Notice != null && quota.Turns.All(t => t.TextResident));
        }
        await user.EndSessionAsync();
        Check("session boundary clears RAM and owned spill files", user.History.Count == 0 && !Directory.EnumerateFiles(TestProfile.Create(Path.Combine(directory, "memory-user")).HistorySpill, "*", SearchOption.AllDirectories).Any());

        var leaseRoot = Path.Combine(directory, "orphan-history");
        using (var live = new SessionHistoryStore(leaseRoot, 1_000_000)) {
            var file = live.WriteText("live", "keep");
            var orphan = Path.Combine(leaseRoot, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(orphan);
            File.WriteAllText(Path.Combine(orphan, "lease"), ""); File.WriteAllText(Path.Combine(orphan, "data"), "old");
            SessionHistoryStore.CleanOrphans(leaseRoot);
            Check("orphan cleanup respects active leases", File.Exists(file) && !Directory.Exists(orphan));
        }

        var pendingBrowser = new Stage3SelfTest.FakeBrowser { Pause = true };
        var pendingProfile = TestProfile.Create(Path.Combine(directory, "pending-memory"));
        using (var pending = new UserConversation(pendingBrowser, pendingProfile)) {
            var sending = pending.SendAsync(Chat, "Keep receipt", CancellationToken.None, new(Game: "fixture-game"));
            await Task.Delay(30); var id = pending.Pending?.Id;
            await pending.EndSessionAsync();
            Check("game-exit boundary preserves an in-flight receipt", id != null && pending.Pending?.Id == id && pending.History.Single().DiscardOnComplete && File.Exists(pendingProfile.UserJournal));
            pendingBrowser.Release.TrySetResult(true); await sending;
            Check("late completion is discarded without resending into the next session", pending.Pending == null && pending.History.Count == 0 && pendingBrowser.Sends == 1);
        }

        await VerifyWindow(directory, Check);
        await VerifyDeferredImages(directory, Check);
        await VerifyImageEviction(directory, Check);
        await VerifyPendingSpillQuota(directory, Check);
        await VerifyOversizedTurnAsync(directory, Check);
    }

    static async Task VerifyOversizedTurnAsync(string directory, Action<string, bool> check)
    {
        const int textBudget = 4096;
        using var buffer = new HistoryBuffer(Path.Combine(directory, "oversized-turn"), new(TextHigh: textBudget));
        var older = new ChatTurn("earlier", Chat, "x") { Complete = true };
        // Two turns and two descriptors cost 2048 bytes. The two strings fill the remainder exactly.
        var latest = new ChatTurn("large", Chat, new string('x', 1023)) {
            Complete = true, SentImage = new("sent", "ready", Png()), ResponseImages = [new("received", "ready", Png())]
        };
        buffer.Add(older); buffer.Add(latest);
        using (buffer.Pin(older)) {
            check("an illustrated turn at the text boundary permits another send", buffer.TextBytes == textBudget && buffer.CanAppend);
            latest.Response = "x";
            await buffer.TrimAsync();
            check("an extra pinned text page still blocks admission over budget", buffer.TextBytes == textBudget + 2 && !buffer.CanAppend);
        }
        latest.Response = new string('y', textBudget);
        await buffer.TrimAsync();
        check("one oversized illustrated turn admits a successor after earlier text spills", !older.TextResident && buffer.CanAppend);
        buffer.Add(new("next", Chat, "next question"));
        await buffer.TrimAsync();
        check("the formerly protected turn spills intact once a next question is added",
            !latest.TextResident && (await buffer.ExportTextAsync(latest)).Answer.Length == textBudget);
    }
    static ChatTurn Turn(int i, int length = 100) => new("turn-" + i, Chat, new string((char)('a' + i % 20), length)) { Response = "answer " + i, Complete = true };
    internal static byte[] Png(int width = 32, int height = 32)
    {
        var pixels = Enumerable.Repeat((byte)160, width * height * 4).ToArray();
        var bitmap = B.BitmapSource.Create(width, height, 96, 96, M.PixelFormats.Bgra32, null, pixels, width * 4); bitmap.Freeze();
        var encoder = new B.PngBitmapEncoder(); encoder.Frames.Add(B.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    static async Task VerifyPendingSpillQuota(string directory, Action<string, bool> check)
    {
        var root = Path.Combine(directory, "pending-spill-quota");
        var firstBytes = Png();
        var lateBytes = Png(400, 400);
        // The large text page and late image each fit with the small images, but cannot coexist.
        var quota = lateBytes.Length + 2 * firstBytes.Length + 64;
        using var buffer = new HistoryBuffer(root, new(TextHigh: 1, ImageHigh: 1, Disk: quota));
        var previous = Turn(1, lateBytes.Length);
        previous.ResponseImages = [new("old-image", "ready", firstBytes)];
        var pending = new ChatTurn("pending", Chat, "Still receiving");
        var first = new ResponseImage("first", "ready", firstBytes);
        pending.ResponseImages = [first];
        buffer.Add(previous);
        buffer.Add(pending);
        await buffer.TrimAsync();
        int SpillFiles() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Count(path => Path.GetFileName(path) != "lease");
        var oldText = previous.TextFile;
        check("both text and image from the old turn spill beside the pending answer",
            buffer.Notice == null && oldText != null && File.Exists(oldText) && first.Bytes == null && SpillFiles() == 3);

        await buffer.ResetAsync(pending, strictCleanup: true);
        await buffer.ResetAsync(pending, strictCleanup: true);
        check("repeated detach retains only the pending image and its exact bytes",
            buffer.Turns.SequenceEqual([pending]) && buffer.Images.Count == 1 && !File.Exists(oldText) &&
            SpillFiles() == 1 && (await buffer.Images.ExportAsync(first))!.SequenceEqual(firstBytes));

        var late = buffer.Images.Receive(pending, new("late", "ready", lateBytes));
        pending.ResponseImages = [first, late];
        await buffer.TrimAsync();
        await buffer.ResetAsync(pending, strictCleanup: true);
        check("a later image uses reclaimed disk quota without returning earlier images to memory",
            buffer.Notice == null && first.Bytes == null && late.Bytes == null && SpillFiles() == 2 &&
            (await buffer.Images.ExportAsync(first))!.SequenceEqual(firstBytes) &&
            (await buffer.Images.ExportAsync(late))!.SequenceEqual(lateBytes));
        await buffer.RemoveAsync(pending);
        check("releasing the last pending row also releases its private spill directory",
            !Directory.EnumerateFileSystemEntries(root).Any());
    }

    static async Task VerifyWindow(string directory, Action<string, bool> check)
    {
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(directory, "memory-window-settings.json")); store.Save(new() { ConversationId = Chat });
        var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "memory-window-user")));
        using var controller = ControllerFixture.Create(browser, store, conversation: user);
        await controller.StartAsync();
        for (int i = 0; i < 600; i++) user.Buffer.Add(Turn(i, 50_000));
        await user.Buffer.TrimAsync();
        check("production text budget handles a long synthetic session", user.Buffer.TextBytes <= 25L * 1024 * 1024 && user.History.Count == 600);
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        try {
            window.Show(); window.UpdateLayout(); await Task.Delay(100); window.UpdateLayout();
            var list = Visuals(window).OfType<ChatHistoryView>().Single();
            check("long history realizes only viewport neighbors", list.RealizedCount > 0 && list.RealizedCount < 12);
            var scroll = Visuals(list).OfType<C.ScrollViewer>().First();
            user.History.Last().Response = new string('z', 40_000); list.Refresh();
            for (int i = 0; i < 20; i++) { await Task.Delay(25); window.UpdateLayout(); if (scroll.ScrollableHeight - scroll.VerticalOffset < 4) break; }
            if (scroll.ScrollableHeight - scroll.VerticalOffset >= 4) {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                File.WriteAllText(Path.Combine(directory, "tail-state.txt"), $"Offset={scroll.VerticalOffset}; Max={scroll.ScrollableHeight}; Extent={scroll.ExtentHeight}; Viewport={scroll.ViewportHeight}; Follow={typeof(ChatHistoryView).GetField("follow", flags)!.GetValue(list)}; Queued={typeof(ChatHistoryView).GetField("tailQueued", flags)!.GetValue(list)}; Rows={list.RealizedCount}");
            }
            check("tail following survives a response taller than the viewport", scroll.ScrollableHeight - scroll.VerticalOffset < 4);
            controller.SetChatAutoScroll(false);
            list.ReadTurn(user.History[0]); window.UpdateLayout(); await Task.Delay(100); window.UpdateLayout();
            check("scrolling reads an archived turn without loading all pages", user.History[0].TextResident && Visuals(window).OfType<SelectableHistoryText>().Any(t => t.Text == user.History[0].Text) && list.RealizedCount < 12);
            // Loading text completes before WPF settles the very tall row's pixel extent.
            // Measure the new-answer behavior only after that initial page-in has settled.
            double previousOffset = scroll.VerticalOffset; int stableFrames = 0;
            for (int i = 0; i < 30 && stableFrames < 3; i++) {
                await Task.Delay(20); window.UpdateLayout();
                stableFrames = Math.Abs(scroll.VerticalOffset - previousOffset) < 0.5 ? stableFrames + 1 : 0;
                previousOffset = scroll.VerticalOffset;
            }
            var offset = scroll.VerticalOffset;
            user.Buffer.Add(Turn(601)); list.Refresh(); await Task.Delay(50); window.UpdateLayout();
            check("new answers do not pull a reader away from older history", Math.Abs(scroll.VerticalOffset - offset) < 4);
            var bitmap = new B.RenderTargetBitmap(620, 660, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
            var encoder = new B.PngBitmapEncoder(); encoder.Frames.Add(B.BitmapFrame.Create(bitmap));
            using (var image = File.Create(Path.Combine(directory, "memory-history.png"))) encoder.Save(image);
            window.Hide(); await user.Buffer.TrimAsync();
            check("hidden chat releases text and image visuals", !Visuals(list).OfType<SelectableHistoryText>().Any(t => t.Text.Length > 100) && !Visuals(list).OfType<RichResponseText>().Any(t => t.Text.Length > 100) && !Visuals(list).OfType<C.Image>().Any(t => t.Source != null));
            window.Show(); window.UpdateLayout(); await Task.Delay(50);
            check("reopening restores the same reading position", Math.Abs(scroll.VerticalOffset - offset) < 4);
        } finally { window.Close(); }
    }
    static async Task VerifyDeferredImages(string directory, Action<string, bool> check)
    {
        var settingsPath = Path.Combine(directory, "deferred-settings.json");
        File.WriteAllText(settingsPath, "{}"); var settings = new SettingsStore(settingsPath);
        check("old settings acquire 50/80 MiB defaults", settings.Load() is { HistoryTextMemoryMiB: 50, HistoryImageMemoryMiB: 80 });
        settings.Save(settings.Load() with { ConversationId = Chat });
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool failRead = false; int reads = 0;
        async Task<byte[]> Read(string file) {
            reads++; await release.Task;
            if (failRead) throw new IOException("Synthetic image read failure.");
            return await Task.Run(() => SessionHistoryStore.ReadImageBytes(file));
        }
        var browser = new Stage3SelfTest.FakeBrowser();
        var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "deferred-user")), readImage: Read);
        using var controller = ControllerFixture.Create(browser, settings, conversation: user);
        await controller.StartAsync();
        await controller.SetHistoryMemoryAsync(500, 1024);
        check("memory settings persist and apply without restarting the session", settings.Load() is { HistoryTextMemoryMiB: 500, HistoryImageMemoryMiB: 1024 } && user.Buffer.Images.Limit == 1024L * 1024 * 1024);
        bool invalid = false;
        try { await controller.SetHistoryMemoryAsync(19, 49); } catch (InvalidDataException) { invalid = true; }
        check("invalid memory limits do not replace saved preferences", invalid && settings.Load().HistoryTextMemoryMiB == 500);
        await controller.SetHistoryMemoryAsync(50, 80);
        var turn = new ChatTurn("deferred", Chat, "Text appears before the image") { Response = "The fox marks the image while it loads.", Complete = true,
            ResponseImages = [new("picture", "ready", Png(320, 180))] };
        user.Buffer.Add(turn); user.Buffer.Images.Observe(turn);
        var image = turn.ResponseImages[0]; _ = image.Bitmap;
        await user.Buffer.Images.SetLimitAsync(1); await user.Buffer.Images.SetLimitAsync(80L * 1024 * 1024);
        check("eviction keeps ID and image geometry without retaining pixels", image.Bytes == null && image.CachedBitmap == null && image.PixelWidth == 320 && image.PixelHeight == 180);
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        try {
            window.Show(); window.UpdateLayout();
            for (int i = 0; i < 40 && reads == 0; i++) { await Task.Delay(10); window.UpdateLayout(); }
            var slot = Visuals(window).OfType<HistoryImageSlot>().Single();
            check("text and fox placeholder appear while disk image read is blocked", reads == 1 && slot.ShowingPlaceholder && !slot.ShowingImage &&
                Visuals(window).OfType<SelectableHistoryText>().Any(t => t.Text == turn.Text));
            var height = slot.ActualHeight;
            Render(window, Path.Combine(directory, "memory-fox-placeholder.png"));
            using (var textStore = new SessionHistoryStore(Path.Combine(directory, "independent-text"), 1_000_000)) {
                var older = new ChatTurn("older", Chat, "Independent text") { Complete = true, Response = "Readable while an image waits" };
                older.RecordSpill(textStore.WriteText(older.Text, older.Response), evictText: true);
                user.Buffer.Add(older);
                var loadingText = user.Buffer.LoadTextAsync(older, CancellationToken.None);
                check("image I/O cannot block loading a text page", await Task.WhenAny(loadingText, Task.Delay(1000)) == loadingText && older.Text == "Independent text");
                await user.Buffer.RemoveAsync(older);
            }
            using (var duplicate = user.Buffer.Images.Acquire(image, () => { })) {
                release.TrySetResult(true); await duplicate.Ready; await Task.Delay(30); window.UpdateLayout();
                slot = Visuals(window).OfType<HistoryImageSlot>().Single();
                check("requests share one ID load and replace only the placeholder", reads == 1 && duplicate.Bitmap != null && slot.ShowingImage && !slot.ShowingPlaceholder && Math.Abs(slot.ActualHeight - height) < 1);
            }
            Render(window, Path.Combine(directory, "memory-image-loaded.png"));
            window.Hide(); await user.Buffer.Images.SetLimitAsync(1); await user.Buffer.Images.SetLimitAsync(80L * 1024 * 1024);
            failRead = true;
            using (var failed = user.Buffer.Images.Acquire(image, () => { })) {
                await failed.Ready;
                check("image read failure leaves text usable and exposes retry", failed.Error != null && failed.Bitmap == null && turn.Text.Length > 0);
                failRead = false; failed.Retry(); await failed.Ready;
                check("image retry restores the original pixels without a send", failed.Bitmap != null && browser.Sends == 0);
            }
            await user.Buffer.Images.SetLimitAsync(1); await user.Buffer.Images.SetLimitAsync(80L * 1024 * 1024);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously); int previousReads = reads;
            using var stale = user.Buffer.Images.Acquire(image, () => { });
            for (int i = 0; i < 40 && reads == previousReads; i++) await Task.Delay(10);
            var reset = user.ClearSavedHistoryAsync(); release.TrySetResult(true); await stale.Ready; await reset;
            check("late image load cannot repopulate a cleared volatile feed", user.Buffer.Images.Count == 0 && image.CachedBitmap == null && user.History.Count == 0);
        } finally { release.TrySetResult(true); window.Close(); }
    }
    static async Task VerifyImageEviction(string directory, Action<string, bool> check)
    {
        using var buffer = new HistoryBuffer(Path.Combine(directory, "image-lru"));
        var pictures = new List<ResponseImage>();
        for (int i = 0; i < 5; i++) {
            var image = new ResponseImage("same-remote-id", "ready", Png(64, 64)); _ = image.Bitmap;
            var turn = Turn(i); turn.ResponseImages = [image]; buffer.Add(turn); buffer.Images.Observe(turn); pictures.Add(image);
        }
        await buffer.Images.SetLimitAsync(68_000);
        check("image index scopes repeated remote IDs to their own turns", buffer.Images.Count == 5 && pictures.All(buffer.Images.Contains) && pictures[0].Bytes == null);
        using var pinned = buffer.Images.Acquire(pictures[1], () => { }); await pinned.Ready;
        var original = pinned.Bitmap;
        await buffer.Images.SetLimitAsync(34_000);
        check("LRU eviction preserves a visible image while freeing older unpinned images", pinned.Bitmap == original && original != null && pictures[2].Bytes == null && pictures[3].Bytes == null && buffer.ImageBytes <= 34_000);
        using var waiting = buffer.Images.Acquire(pictures[2], () => { }); await waiting.Ready;
        check("insufficient room leaves a placeholder instead of evicting visible pixels", waiting.Waiting && waiting.Bitmap == null && pinned.Bitmap == original);
        await buffer.Images.SetLimitAsync(68_000); await waiting.Ready;
        check("raising the image budget resumes a waiting load", waiting.Bitmap != null && pinned.Bitmap == original && buffer.ImageBytes <= 68_000);
    }
    static void Render(W.Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new B.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new B.PngBitmapEncoder(); encoder.Frames.Add(B.BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
    internal static IEnumerable<W.DependencyObject> Visuals(W.DependencyObject parent)
    {
        for (int i = 0; i < M.VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = M.VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var nested in Visuals(child)) yield return nested;
        }
    }
}

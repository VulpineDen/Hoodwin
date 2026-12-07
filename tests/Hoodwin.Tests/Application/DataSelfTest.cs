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
        var limits = new HistoryLimits(160000, 1000, 4_000_000);
        using var user = new UserConversation(browser, path, limits);
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        Check("new installations save by default with independent depth and preload",
            store.Load() is { SaveHistoryEnabled: true, HistoryDepth: 50, HistoryPreload: 10 });
        File.WriteAllText(Path.Combine(root, "settings.json"), "{}");
        Check("an older file without a preference preserves the historical off default", !store.Load().SaveHistoryEnabled);
        Check("older settings default to hiding the game prefix", store.Load().HideGamePrefix);
        foreach (bool preference in new[] { true, false }) {
            store.Save(new() { SaveHistoryEnabled = preference });
            Check($"explicit saving preference {preference} survives upgrade", store.Load().SaveHistoryEnabled == preference);
        }
        var legacy = Path.Combine(root, "saved-history", Chat);
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "index.json"), "legacy fixture; do not read");
        File.WriteAllBytes(Path.Combine(legacy, "legacy-image.png"), Png());
        await user.BeginSessionAsync();
        Check("first use ignores legacy chat archives", user.History.Count == 0 && File.Exists(Path.Combine(legacy, "index.json")));

        var png = Png();
        var texts = Enumerable.Range(1, 51).Select(i => "Exchange " + i).ToArray();
        var origins = new[] { new HistoryOrigin("ChatGPT Web", "first", "A"), new HistoryOrigin("synthetic provider", "second", "B") };
        string? firstDirectory = null;
        var expectedIds = new List<string>();
        for (int i = 0; i < texts.Length; i++) {
            int context = i % 2;
            await user.SendAsync(context == 0 ? Chat : Other, texts[i], CancellationToken.None,
                image: i < 2 ? new(png, "shared.png", "image/png", "fixture") : null,
                agentName: context == 0 ? "Nova" : "Fox", origin: origins[context]);
            expectedIds.Add(user.History.Last().Id);
            if (i == 0) firstDirectory = Directory.GetDirectories(user.Archive.Root).Single();
        }
        var indexPath = Path.Combine(user.Archive.Root, "index.json");
        DurableHistory.Index Index() => JsonSerializer.Deserialize<DurableHistory.Index>(File.ReadAllText(indexPath))!;
        Check("at 51 completed sends across contexts exactly turns 2 through 51 remain in order",
            user.History.Select(t => t.Id).SequenceEqual(expectedIds.Skip(1)) && Index().Turns.Select(t => t.Id).SequenceEqual(expectedIds.Skip(1)));
        Check("trim deletes the first turn directory and its image while the second keeps the same bytes",
            !Directory.Exists(firstDirectory) && Directory.GetFiles(user.Archive.Root, "*.png", SearchOption.AllDirectories).Single() is { } retainedImage &&
            File.ReadAllBytes(retainedImage).SequenceEqual(png));
        await user.EndSessionAsync();
        using var restarted = new UserConversation(browser, path, limits);
        restarted.Load();
        Check("startup reads no completed messages", restarted.History.Count == 0);
        await restarted.BeginSessionAsync();
        Check("attachment reads only the ordered index and admits ten rows",
            restarted.History.Count == 50 && restarted.History.All(t => !t.TextResident) &&
            restarted.Buffer.VisibleTurns.Select(t => t.Id).SequenceEqual(expectedIds.TakeLast(10)));
        await restarted.Buffer.LoadTextAsync(restarted.History.Last(), CancellationToken.None);
        Check("opening the initial page loads only the ten newest texts",
            restarted.History.Count(t => t.TextResident) == 10 && restarted.Buffer.VisibleTurns.Select(t => t.Text).SequenceEqual(texts.TakeLast(10)));
        Check("lazy history uses the original game of each restored turn",
            restarted.History[^1].DisplayText(false) == "[Hoodwin | game=A] Exchange 51" &&
            restarted.History[^2].DisplayText(false) == "[Hoodwin | game=B] Exchange 50");
        var restored = await restarted.Archive.RestoreAsync(50);
        Check("restart retains source labels, ordinary replies and sent image descriptors",
            restored.Select(t => t.Text).SequenceEqual(texts.Skip(1)) && restored.All(t => t.Response.Contains("second increment")) &&
            restored[0] is { Chat: Other, AgentName: "Fox", SentImage.Bytes: null } && restored[0].Origin == origins[1] &&
            restored[1] is { Chat: Chat, AgentName: "Nova" } && restored[1].Origin == origins[0]);
        await restarted.BeginSessionAsync();
        Check("repeated attachment never duplicates history", Index().Turns.Count == 50 && restarted.History.Count == 50);

        await restarted.ConfigureHistoryAsync(50, 5);
        Check("changing preload alone preserves all fifty entries on disk", restarted.Buffer.VisibleTurns.Count == 5 && Index().Turns.Count == 50);
        restarted.SaveHistoryEnabled = false;
        await restarted.ConfigureHistoryAsync(3, 5);
        Check("lowering depth with saving off trims even unloaded files", Index().Turns.Count == 3 && restarted.History.Count == 3 &&
            !Directory.EnumerateFiles(user.Archive.Root, "*.png", SearchOption.AllDirectories).Any());
        await restarted.ConfigureHistoryAsync(50, 10);
        await restarted.SendAsync(Other, "temporary", CancellationToken.None, new(Game: "fixture-game"));
        await restarted.EndSessionAsync(); await restarted.BeginSessionAsync();
        Check("off-mode exchanges survive context changes without becoming durable",
            restarted.History.Last().Text == "temporary" && Index().Turns.Count == 3);
        restarted.SaveHistoryEnabled = true;
        await restarted.RestoreAfterEnablingAsync();
        await restarted.SendAsync(Chat, "durable again", CancellationToken.None, new(Game: "fixture-game"));
        using (var after = new UserConversation(browser, path)) {
            await after.BeginSessionAsync();
            var saved = await after.Archive.RestoreAsync(100);
            Check("growth after trim or re-enabling cannot revive removed or temporary turns",
                saved.Select(t => t.Text).SequenceEqual(texts.TakeLast(3).Append("durable again")));
        }

        var valid = File.ReadAllText(indexPath);
        File.WriteAllText(indexPath, "{broken");
        var sendsBefore = browser.Sends;
        await restarted.SendAsync(Chat, "already delivered", CancellationToken.None, new(Game: "fixture-game"));
        Check("local save failure preserves a completed response and leaves no send to recover",
            restarted.History.Last().Complete && restarted.Pending == null && restarted.ArchiveNotice != null && File.ReadAllText(indexPath) == "{broken");
        File.WriteAllText(indexPath, valid);
        await restarted.SaveHistoryAsync(); await restarted.SaveHistoryAsync();
        Check("retry writes the completed response once without resending", Index().Turns.Count == 5 &&
            browser.Sends == sendsBefore + 1 && restarted.ArchiveNotice == null);
        File.WriteAllText(indexPath + ".tmp", "{partial");
        await restarted.BeginSessionAsync();
        Check("interrupted replacement preserves the committed index", Index().Turns.Count == 5 && restarted.History.Count == 6);
        valid = File.ReadAllText(indexPath);
        File.WriteAllText(indexPath, JsonSerializer.Serialize(Index() with { Turns = [new("hostile", "..", 600, Chat)] }));
        bool failed = false;
        try { await restarted.BeginSessionAsync(); } catch (InvalidDataException) { failed = true; }
        Check("archive traversal is rejected before clearing current history", failed && restarted.History.Count == 6);
        File.WriteAllText(indexPath, valid);
        restarted.SaveHistoryEnabled = false;
        await restarted.ClearSavedHistoryAsync();
        Check("clear with saving off removes the global feed, cached material and legacy images",
            restarted.History.Count == 0 && restarted.Buffer.Images.Count == 0 && !Directory.Exists(legacy) && await restarted.SavedHistorySizeAsync() == 0);

        await CrossChatImageAsync(Path.Combine(root, "viewer"), Check);
        await MediaRetentionAsync(Path.Combine(root, "retention"), Check);
        await ControllerCases(Path.Combine(root, "controller"), Check);
        await PendingCases(Path.Combine(root, "pending"), Check);
    }
    static async Task CrossChatImageAsync(string directory, Action<string, bool> check)
    {
        var browser = new Stage3SelfTest.FakeBrowser();
        var path = Path.Combine(directory, "user.json");
        var png = Png();
        using (var previous = new UserConversation(browser, path))
            await previous.SendAsync(Chat, "Old chat image", CancellationToken.None, new(Game: "fixture-game"), new(png, "capture.png", "image/png", "fixture"));

        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { ConversationId = Other });
        var user = new UserConversation(browser, path);
        using var controller = ControllerFixture.Create(browser, store, conversation: user);
        await controller.StartAsync(); await user.BeginSessionAsync();
        var chat = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var viewer = new ScreenshotPreview { ShowActivated = false, Left = -2000 };
        ChatTurn? selected = null;
        chat.ImageOpenRequested += (turn, image) => { selected = turn; viewer.SetHistoryImage(image, user.Buffer.Images); };
        try {
            chat.Show();
            HistoryImageSlot? slot = null;
            for (int i = 0; i < 100 && slot?.ShowingImage != true; i++) {
                await Task.Delay(20); chat.UpdateLayout();
                slot = MemorySelfTest.Visuals(chat).OfType<HistoryImageSlot>().FirstOrDefault();
            }
            var click = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent };
            typeof(System.Windows.Input.MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(click, 2);
            slot?.RaiseEvent(click);
            var ready = await viewer.WaitForHistoryImageAsync();
            if (ready) viewer.Show();
            check("the current chat opens an earlier chat's saved image with its original pixels",
                ready && viewer.IsVisible && viewer.ViewingHistory && selected?.Chat == Chat && selected.SentImage!.Bytes!.SequenceEqual(png) &&
                controller.Settings.ConversationId == Other && browser.Sends == 1);
        } finally { viewer.Close(); chat.Close(); }
    }
    static async Task MediaRetentionAsync(string directory, Action<string, bool> check)
    {
        var path = Path.Combine(directory, "user.json");
        using var user = new UserConversation(new Stage3SelfTest.FakeBrowser(), path, new(5000, 1));
        var png = Png();
        var first = Turn(1, 4000); var second = Turn(2, 4000);
        second.Origin = new(Game: "legacy-game");
        foreach (var turn in new[] { first, second }) {
            turn.SentImage = new("sent", "ready", png.ToArray());
            turn.ResponseImages = [new("shared", "ready", png.ToArray())];
            user.Buffer.Add(turn);
        }
        await user.Buffer.TrimAsync();
        string[] TempFiles() => Directory.GetFiles(path + ".history", "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "lease").ToArray();
        var firstTextFile = first.TextFile;
        var before = TempFiles().Length;
        await user.SaveHistoryAsync();
        await user.ConfigureHistoryAsync(1, 10);
        var retainedFile = Directory.GetFiles(user.Archive.Root, "turn.json", SearchOption.AllDirectories).Single();
        var legacyRecord = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(retainedFile))!.AsObject();
        legacyRecord.Remove("GeneratedPrefix");
        File.WriteAllText(retainedFile, legacyRecord.ToJsonString());
        var saved = (await user.Archive.RestoreAsync(10)).Single();
        check("archived turns predating prefixes display their literal question with either preference",
            saved.Origin?.Game == "legacy-game" && saved.DisplayText(true) == second.Text && saved.DisplayText(false) == second.Text);
        check("eviction physically releases spilled text and both sent and received image copies",
            firstTextFile != null && !File.Exists(firstTextFile) && before - TempFiles().Length == 3 &&
            saved.Id == second.Id && saved.Text == second.Text &&
            File.ReadAllBytes(saved.SentImage!.ArchiveFile!).SequenceEqual(png) &&
            File.ReadAllBytes(saved.ResponseImages.Single().ArchiveFile!).SequenceEqual(png));
        // Simulate the gap between publishing a smaller index and cleaning its old folder.
        var orphan = Path.Combine(user.Archive.Root, new string('a', 64));
        Directory.CreateDirectory(orphan); File.WriteAllText(Path.Combine(orphan, "turn.json"), "evicted");
        await user.BeginSessionAsync();
        var retained = user.History.Single();
        await user.Buffer.LoadTextAsync(retained, CancellationToken.None);
        check("restart cleanup preserves a whole saved reply larger than the text budget",
            !Directory.Exists(orphan) && retained.Id == second.Id && retained.Text == saved.Text && retained.Response == saved.Response);
        await user.ClearSavedHistoryAsync();
        check("clear with saving on releases all saved and temporary attachments",
            await user.SavedHistorySizeAsync() == 0 && TempFiles().Length == 0 && user.Buffer.Images.Count == 0);
    }
    static async Task ControllerCases(string directory, Action<string, bool> check)
    {
        Directory.CreateDirectory(directory);
        var browser = new Stage3SelfTest.FakeBrowser(); var processes = new Stage3SelfTest.FakeProcesses();
        var store = new SettingsStore(Path.Combine(directory, "settings.json")); store.Save(new() { ConversationId = Chat, SaveHistoryEnabled = true });
        var user = new UserConversation(browser, Path.Combine(directory, "user.json"));
        var games = new GameSessions(processes, Path.Combine(directory, "games.json"));
        using var controller = ControllerFixture.Create(browser, store, conversation: user, games: games,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "services.json")));
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        user.Buffer.Add(Turn(100)); await controller.AttachAsync(processes.Process);
        check("accepted same-process F8 saves and restores local history", user.History.Count == 1 && user.History[0].Id == "saved-100");
        processes.Process = processes.Process with { Executable = "another-game" };
        await controller.AttachAsync(processes.Process);
        check("changing games restores the selected conversation", user.History.Count == 1 && games.Current!.Name == "another-game");
        user.Buffer.Add(Turn(101)); processes.Alive = false; games.Poll();
        for (int i = 0; i < 100 && user.HistoryBusy; i++) await Task.Delay(20);
        check("game termination awaits save before clearing local history", user.History.Count == 0 && (await user.Archive.RestoreAsync(100)).Count == 2);
        processes.Alive = true; await controller.AttachAsync(processes.Process);
        using (var form = new Form { Width = 650, Height = 900, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0) }) {
            var panel = new HistoryOptionsPanel(controller); form.Controls.Add(panel); form.Show(); await Task.Delay(80);
            var controls = Descendants(panel).ToArray();
            var option = controls.OfType<CheckBox>().Single(); option.Checked = false;
            check("one visible setting persists disabling both save and restore", !store.Load().SaveHistoryEnabled && !user.SaveHistoryEnabled);
            option.Checked = true;
            while (user.HistoryBusy) await Task.Delay(10);
            check("history controls expose exact size clear and open-folder actions", controls.OfType<Label>().Any(c => c.Text.Contains("bytes)")) && controls.OfType<Button>().Any(b => b.Text == "Clear history") && controls.OfType<Button>().Any(b => b.Text == "Open history folder"));
            controls.OfType<NumericUpDown>().Single(c => c.AccessibleName == "History depth").Value = 20;
            controls.OfType<NumericUpDown>().Single(c => c.AccessibleName == "Initial chat load").Value = 4;
            controls.OfType<Button>().Single(c => c.Text == "Apply").PerformClick();
            while (user.HistoryBusy) await Task.Delay(10);
            check("the separate Memory controls apply and persist both turn counts",
                user.HistoryDepth == 20 && user.Preload == 4 && store.Load() is { HistoryDepth: 20, HistoryPreload: 4 });
            using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); bitmap.Save(Path.Combine(directory, "history-options.png"));
        }
        user.Buffer.Add(Turn(102));
        await controller.PrepareExitAsync();
        check("normal Exit awaits all completed history before disposal", (await user.Archive.RestoreAsync(100)).Count == 3 && controller.Busy);
    }
    static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
    static async Task PendingCases(string directory, Action<string, bool> check)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "user.json");
        var browser = new Stage3SelfTest.FakeBrowser { Pause = true };
        using (var user = new UserConversation(browser, path) { SaveHistoryEnabled = true }) {
            user.Buffer.Add(Turn(200));
            var sending = user.SendAsync(Chat, "Response at game exit", CancellationToken.None, new(Game: "fixture-game"));
            var id = user.Pending!.Id; await user.EndSessionAsync();
            check("game exit preserves a pending receipt without archiving partial text", user.Pending?.Id == id && user.History.Count == 1 && (await user.Archive.RestoreAsync(100)).Count == 1);
            browser.Release.TrySetResult(true); await sending;
            check("late completed response is saved once then removed from ended session", user.History.Count == 0 && user.Pending == null && (await user.Archive.RestoreAsync(100)).Count == 2);
            browser.Pause = true; browser.Release = new();
            using var cancel = new CancellationTokenSource();
            sending = user.SendAsync(Chat, "Clear while response is pending", cancel.Token, new(Game: "fixture-game"));
            await user.ClearSavedHistoryAsync();
            check("clear retains receipt identity and persists its exclusion", user.Pending?.ExcludeFromHistory == true && File.Exists(path) && await user.SavedHistorySizeAsync() == 0);
            cancel.Cancel(); try { await sending; } catch (OperationCanceledException) { }
        }
        browser.Pause = false;
        using (var restarted = new UserConversation(browser, path) { SaveHistoryEnabled = true }) {
            restarted.Load(); var sends = browser.Sends; var reads = browser.UserCalls;
            bool refused = false;
            try { await restarted.SendAsync(Chat, null, CancellationToken.None, new(Game: "fixture-game")); } catch (IOException) { refused = true; }
            await restarted.SaveHistoryAsync();
            check("an excluded interrupted receipt cannot be read resent or rearchived after restart", refused && restarted.Pending != null &&
                restarted.History.Single().ArchiveExcluded && !restarted.History.Single().Complete && browser.Sends == sends && browser.UserCalls == reads && await restarted.SavedHistorySizeAsync() == 0);
        }
        using (var activeUser = new UserConversation(browser, Path.Combine(directory, "completed-after-clear", "user.json"))) {
            browser.Pause = true; browser.Release = new();
            var sending = activeUser.SendAsync(Chat, "Active at clear", CancellationToken.None, new(Game: "fixture-game"));
            activeUser.Draft = "Independent next draft";
            await activeUser.ClearSavedHistoryAsync();
            browser.Release.TrySetResult(true); await sending;
            check("completion after Clear releases the excluded turn and preserves the independent draft",
                activeUser.History.Count == 0 && activeUser.Pending == null && activeUser.Draft == "Independent next draft" &&
                await activeUser.SavedHistorySizeAsync() == 0);
            browser.Pause = false;
        }
        // A failed normal Exit must leave the buffer usable for a later retry.
        var exitDirectory = Path.Combine(directory, "exit"); Directory.CreateDirectory(exitDirectory);
        var exitBrowser = new Stage3SelfTest.FakeBrowser { Pause = true };
        var store = new SettingsStore(Path.Combine(exitDirectory, "settings.json")); store.Save(new() { ConversationId = Chat, SaveHistoryEnabled = true });
        var exiting = new UserConversation(exitBrowser, Path.Combine(exitDirectory, "user.json"));
        using var controller = ControllerFixture.Create(exitBrowser, store, conversation: exiting,
            games: new GameSessions(new Stage3SelfTest.FakeProcesses(), Path.Combine(exitDirectory, "games.json")),
            services: new ServiceCoordinator(exitBrowser, Path.Combine(exitDirectory, "service.json")));
        await controller.StartAsync(); await controller.AttachAsync(new Stage3SelfTest.FakeProcesses().Process);
        exiting.Buffer.Add(Turn(201));
        var active = controller.SendTextAsync("Do not lose this pending receipt on Exit");
        Directory.CreateDirectory(Path.GetDirectoryName(exiting.Archive.Root)!);
        File.WriteAllText(exiting.Archive.Root, "block archive directory creation"); bool failed = false;
        try { await controller.PrepareExitAsync(); } catch (IOException) { failed = true; }
        await active;
        check("failed Exit retains completed data and pending journal and releases closing gate", failed && !controller.Busy && exiting.History.Count == 2 && exiting.Pending != null && exiting.ArchiveNotice != null);
        File.Delete(exiting.Archive.Root); await controller.PrepareExitAsync();
        check("Exit retry saves completed turns while the interrupted receipt remains locally preserved", (await exiting.Archive.RestoreAsync(100)).Count == 1 && File.Exists(Path.Combine(exitDirectory, "user.json")));
        bool rejected = false; try { await exiting.BeginSessionAsync(); } catch (InvalidOperationException) { rejected = true; }
        check("new attachment cannot abandon an unresolved receipt", rejected && exiting.Pending != null);
        // A missing saved image should settle as an error without breaking text restoration.
        using var mediaUser = new UserConversation(browser, Path.Combine(directory, "media", "user.json")) { SaveHistoryEnabled = true };
        mediaUser.Buffer.Add(new("media-missing", Chat, "Readable text") { Complete = true, SentImage = new("sent", "ready", Png()) });
        await mediaUser.SaveHistoryAsync(); await mediaUser.BeginSessionAsync();
        await mediaUser.Buffer.LoadTextAsync(mediaUser.History.Last(), CancellationToken.None);
        var image = mediaUser.History.Last().SentImage!; File.Delete(image.ArchiveFile!);
        using var lease = mediaUser.Buffer.Images.Acquire(image, () => { }); await lease.Ready;
        check("missing image settles locally while restored text stays readable", lease.Error != null && mediaUser.History.Last().Text == "Readable text");
        await mediaUser.ClearSavedHistoryAsync();
        check("missing image does not prevent clearing the archive", await mediaUser.SavedHistorySizeAsync() == 0);
    }
}

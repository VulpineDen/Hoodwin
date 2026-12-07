using System.Text.Json;

internal static class Stage2SelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const string OtherChat = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var browser = new FakeService();
        var journal = Path.Combine(directory, "service.json");
        var service = new ServiceCoordinator(browser, journal);
        string? assigned = null;
        service.ConversationAssigned += id => assigned = id;
        var chat = await service.VerifyAsync(null, null, CancellationToken.None);
        check("stage 2: new-chat receipt supplies a permanent ID", chat == Chat && assigned == Chat && service.IsVerified(Chat) && service.Pending == null);
        await service.VerifyAsync(Chat, null, CancellationToken.None);
        check("stage 2: refreshing a verified connection does not resend", browser.Sends == 1);
        var first = new GameSession("first", "100:1", "Cyberpunk 2077");
        var second = new GameSession("second", "200:1", "Dota 2");
        await service.VerifyAsync(Chat, first, CancellationToken.None);
        await service.VerifyAsync(Chat, first, CancellationToken.None);
        check("stage 2: reopening the same game session does not resend", browser.Sends == 2);
        await service.VerifyAsync(Chat, second, CancellationToken.None);
        await service.VerifyAsync(Chat, first, CancellationToken.None);
        check("stage 2: game switches and switch-back keep the same chat", browser.Sends == 4 && browser.Targets.Skip(1).All(x => x == Chat));
        await service.VerifyAsync(Chat, first with { Name = null, Revision = 1 }, CancellationToken.None);
        check("stage 2: unknown game replaces prior context", browser.Sends == 5 && browser.Texts.Last().Contains("Unknown game"));
        await service.VerifyAsync(OtherChat, null, CancellationToken.None);
        await service.VerifyAsync(OtherChat, first, CancellationToken.None);
        check("stage 2: changing chats verifies connection and game context", browser.Sends == 7 && service.IsVerified(OtherChat));
        check("stage 2: journal does not store model replies", !File.ReadAllText(journal).Contains("response text"));

        var interrupted = new FakeService { Interrupt = true };
        var pendingFile = Path.Combine(directory, "pending.json");
        var pending = new ServiceCoordinator(interrupted, pendingFile);
        try { await pending.VerifyAsync(Chat, null, CancellationToken.None); } catch (OperationCanceledException) { }
        check("stage 2: uncertain send survives cancellation", pending.Pending?.MayHaveSent == true && interrupted.Sends == 1);
        interrupted.Interrupt = false;
        var recovered = new ServiceCoordinator(interrupted, pendingFile);
        recovered.Load();
        try { await recovered.VerifyAsync(OtherChat, null, CancellationToken.None); } catch (InvalidOperationException) { }
        check("stage 2: pending exchange cannot be routed to another chat", interrupted.Sends == 1 && !recovered.IsVerified(OtherChat));
        bool refusedOldReceipt = false, refusedRecoveryEntry = false;
        try { await recovered.VerifyAsync(Chat, null, CancellationToken.None); } catch (InvalidOperationException) { refusedOldReceipt = true; }
        try { await recovered.RecoverPendingAsync(CancellationToken.None); } catch (IOException) { refusedRecoveryEntry = true; }
        check("stage 2: both service entry points refuse an old receipt without reading or resending",
            refusedOldReceipt && refusedRecoveryEntry && interrupted.Sends == 1 && interrupted.Recoveries == 0 && recovered.Pending?.Id == pending.Pending?.Id);
        var rejectedBrowser = new FakeService { Reject = true };
        var rejected = new ServiceCoordinator(rejectedBrowser, Path.Combine(directory, "rejected.json"));
        try { await rejected.VerifyAsync(Chat, null, CancellationToken.None); } catch (ServiceResponseException) { }
        check("stage 2: completed non-acknowledgement fails without uncertain receipt", rejected.Pending == null && !rejected.IsVerified(Chat));
        rejectedBrowser.Reject = false;
        await rejected.VerifyAsync(Chat, null, CancellationToken.None);
        check("stage 2: explicit retry after a completed rejection can send a fresh check", rejectedBrowser.Sends == 2 && rejected.IsVerified(Chat));
        var blockedBrowser = new FakeService { BlockPreparation = true };
        var blocked = new ServiceCoordinator(blockedBrowser, Path.Combine(directory, "blocked.json"));
        try { await blocked.VerifyAsync(Chat, null, CancellationToken.None); } catch (IOException) { }
        blocked.ChangeSelection(OtherChat);
        blockedBrowser.BlockPreparation = false;
        await blocked.VerifyAsync(OtherChat, null, CancellationToken.None);
        check("stage 2: a definitely unsent check does not trap selection in its old chat", blockedBrowser.Sends == 1 && blocked.IsVerified(OtherChat) && blockedBrowser.Targets.Single() == OtherChat);

        var source = new FakeProcesses();
        var gamePath = Path.Combine(directory, "games.json");
        var games = new GameSessions(source, gamePath);
        var cp = new GameProcess(100, 1, "Cyberpunk2077", true, true);
        var dota = new GameProcess(200, 1, "dota2", false, true);
        source.Items = [cp, dota]; games.Poll();
        check("stage 3: process launch and foreground never attach", games.Current == null);
        games.Attach(cp); var session = games.Current;
        source.Items = [cp with { Foreground = false }, dota with { Foreground = true }]; games.Poll();
        check("stage 3: focus changes preserve explicit target and process-derived name", games.Current == session && session?.Name == "Cyberpunk2077");
        games.Attach(dota); games.Attach(cp);
        check("stage 3: explicit switch-back retains living session ID", games.Current?.Id == session?.Id);
        var restart = new GameSessions(source, gamePath); restart.Poll();
        check("stage 3: restart does not automatically attach", restart.Current == null);
        restart.Attach(cp);
        check("stage 3: explicit reattachment after restart reuses lifetime", restart.Current?.Id == session?.Id);
        source.Items = [cp with { StartedUtc = 2 }]; games.Poll();
        check("stage 3: PID reuse invalidates old attachment", games.Current == null);
        games.Attach(source.Items[0]);
        check("stage 3: explicit PID reuse gets a new session", games.Current?.Id != session?.Id);
        source.Items = []; games.Poll();
        check("stage 3: target exit detaches", games.Current == null);
        File.WriteAllText(gamePath, JsonSerializer.Serialize(new { Names = new { Cyberpunk2077 = "Old manual name" }, SelectedProcess = cp.Key, Sessions = new[] { session } }));
        source.Items = [cp]; var migrated = new GameSessions(source, gamePath); migrated.Poll(); migrated.Attach(cp);
        check("stage 3: legacy manual mappings cannot override process label", migrated.Current?.Name == "Cyberpunk2077");
        var setupBrowser = new ServiceSetupBrowser();
        var store = new SettingsStore(Path.Combine(directory, "stage2-settings.json"));
        var coordinator = new ServiceCoordinator(setupBrowser, Path.Combine(directory, "integrated-service.json"));
        var integratedProcesses = new FakeProcesses();
        using var controller = ControllerFixture.Create(setupBrowser, store, services: coordinator,
            games: new GameSessions(integratedProcesses, Path.Combine(directory, "integrated-games.json")));
        await controller.StartAsync(); await controller.NewChatAsync();
        check("stage 2: choosing a new chat saves intent without a handshake", controller.State == ConnectionState.Connected && store.Load().ConversationId == null && store.Load().NewChatPending && setupBrowser.Sends == 0);
        await controller.RefreshAsync();
        check("stage 2: reconnect preserves new-chat intent without a service send", controller.State == ConnectionState.Connected && store.Load().NewChatPending && setupBrowser.Sends == 0);
        integratedProcesses.Items = [cp]; await controller.AttachAsync(cp);
        check("stage 3: explicit attachment sends context through the connection gate", controller.State == ConnectionState.Ready && setupBrowser.Sends == 2 && controller.Settings.ConversationId == Chat);
        controller.SetOverlay(false); integratedProcesses.Items = [cp, dota]; await controller.MonitorAsync();
        check("stage 3: overlay off retains target without automatic context switch", setupBrowser.Sends == 2 && controller.Games!.Current?.Name == "Cyberpunk2077");
        controller.SetOverlay(true); await controller.MonitorAsync(); await controller.MonitorAsync();
        check("stage 3: overlay reenabled does not repeat acknowledged context", setupBrowser.Sends == 2);
        setupBrowser.Pause = true; integratedProcesses.Items = [cp, dota];
        var inflight = controller.AttachAsync(dota);
        await controller.SelectAsync(OtherChat);
        check("stage 2: chat change cannot overlap a service send", controller.Busy && controller.Settings.ConversationId == Chat && setupBrowser.Sends == 3);
        controller.Cancel(); await inflight;
        check("stage 2: cancellation retains uncertain exchange and releases gate", !controller.Busy && controller.State == ConnectionState.ServiceError && coordinator.Pending?.MayHaveSent == true);
        setupBrowser.Pause = false; await controller.RefreshAsync();
        check("stage 2: reconnect retires the cancelled game exchange without reading or resending", controller.State == ConnectionState.Connected && setupBrowser.Sends == 3 && setupBrowser.Recoveries == 0 && coordinator.Pending == null && controller.Games?.Current == null && controller.LastRecoveryRecord != null);
        await controller.AttachAsync(dota);
        check("stage 2: only a new explicit attachment starts fresh checks after cancellation", controller.State == ConnectionState.Ready && setupBrowser.Sends == 5 && setupBrowser.Recoveries == 0);
        using var form = new SetupForm(controller) { Opacity = 0, ShowInTaskbar = false };
        form.Show(); form.Size = form.MinimumSize; form.PerformLayout();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(directory, "stage2-layout.png"));
        check("settings: connection, overlay, memory and debug options are available", form.Controls.OfType<TabControl>().Single().TabPages.Cast<TabPage>().Select(p => p.Text).SequenceEqual(new[] { "Connection", "Overlay", "Memory", "Debug" }));
        form.Controls.OfType<TabControl>().Single().SelectedIndex = 1; form.PerformLayout();
        using var gameBitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(gameBitmap, new Rectangle(Point.Empty, form.Size));
        gameBitmap.Save(Path.Combine(directory, "stage2-game-layout.png"));
        var tabs = form.Controls.OfType<TabControl>().Single();
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Debug");
        var debug = tabs.SelectedTab.Controls.OfType<DebugOptionsPanel>().Single();
        var toggle = debug.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<CheckBox>().Single();
        var tracePath = Path.Combine(store.DataDirectory, "startup-timing.jsonl");
        controller.Timing.Mark("disabled_probe");
        check("debug: old settings default off without creating a timing log", !toggle.Checked && !controller.Timing.Enabled && !File.Exists(tracePath));
        toggle.Checked = true;
        await controller.RefreshAsync();
        using (var restarted = ControllerFixture.Create(new ServiceSetupBrowser(), store)) {
            await restarted.StartAsync();
            check("debug: explicit toggle persists through selection and restart", restarted.Settings.DebugStartupTimingEnabled && restarted.Timing.Enabled && File.Exists(tracePath));
        }
        toggle.Checked = false;
        var length = new FileInfo(tracePath).Length;
        controller.Timing.Mark("disabled_probe");
        check("debug: disabling stops writes immediately and persists", !controller.Timing.Enabled && !store.Load().DebugStartupTimingEnabled && new FileInfo(tracePath).Length == length);
        form.PerformLayout();
        using var debugBitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(debugBitmap, new Rectangle(Point.Empty, form.Size));
        debugBitmap.Save(Path.Combine(directory, "debug-options-layout.png"));
    }

    sealed class FakeProcesses : IGameProcesses
    {
        public GameProcess[] Items = [];
        public GameProcess? Find(int pid) => Items.FirstOrDefault(p => p.Pid == pid);
    }
    sealed class FakeService : IServiceBrowser
    {
        public int Sends, Recoveries;
        public bool Interrupt, Reject, BlockPreparation;
        public List<string?> Targets = [];
        public List<string> Texts = [];
        public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (BlockPreparation) throw new IOException("Existing unrelated draft.");
            if (request.MayHaveSent) Recoveries++;
            else { Sends++; Targets.Add(request.ConversationId); Texts.Add(request.Text); }
            var id = request.ConversationId ?? Chat;
            checkpoint(request with { MayHaveSent = true, ConversationId = id, MessageId = "message-" + Sends });
            if (Interrupt) throw new OperationCanceledException();
            if (Reject) throw new ServiceResponseException("Completed but not acknowledged.");
            return Task.FromResult(new ServiceReceipt(id, "message-" + Sends));
        }
    }
    sealed class ServiceSetupBrowser : ISetupBrowser, IServiceBrowser
    {
        string path = "/";
        public int Sends, Recoveries;
        public bool Pause;
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task NavigateAsync(string url, CancellationToken token) { path = new Uri(url).AbsolutePath; return Task.CompletedTask; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot("signedIn", [], path));
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public void Dispose() { }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (!request.MayHaveSent) Sends++; else Recoveries++;
            path = "/c/" + (request.ConversationId ?? Chat);
            checkpoint(request with { ConversationId = request.ConversationId ?? Chat, MayHaveSent = true, MessageId = "msg" });
            if (Pause) await Task.Delay(Timeout.Infinite, token);
            return new ServiceReceipt(request.ConversationId ?? Chat, "msg");
        }
    }
}

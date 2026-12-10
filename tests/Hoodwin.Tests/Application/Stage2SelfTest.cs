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
        var introduction = await HandshakeDeadline.RunAsync(
            deadline => service.IntroduceAsync(deadline, _ => { }, replaceDraftKey: null), CancellationToken.None);
        check("stage 2: the introduction assigns the permanent chat before its connection handshake",
            introduction.ConversationId == Chat && assigned == Chat && !service.IsVerified(Chat) && service.Pending == null);
        await service.VerifyAsync(Chat, null, CancellationToken.None, requireName: true, introductionMessageId: introduction.MessageId);
        await service.VerifyAsync(Chat, null, CancellationToken.None);
        check("stage 2: refreshing a verified connection does not resend", service.IsVerified(Chat) && browser.Sends == 2);
        await service.VerifyAsync(OtherChat, null, CancellationToken.None);
        check("stage 2: changing conversations verifies the new target once", browser.Targets.SequenceEqual([null, Chat, OtherChat]) && service.IsVerified(OtherChat));
        check("stage 2: the service journal omits the returned agent identity", service.NameFor(OtherChat) == FakeService.ReplyName &&
            !File.ReadAllText(journal).Contains(FakeService.ReplyName));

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
#if HOODWIN_DATA_MINIMIZATION
        check("PID reuse immediately retires the old identity from disk", !File.ReadAllText(gamePath).Contains(session!.Id));
#endif
        games.Attach(source.Items[0]);
        check("stage 3: explicit PID reuse gets a new session", games.Current?.Id != session?.Id);
        source.Items = []; games.Poll();
        check("stage 3: target exit detaches", games.Current == null);
#if HOODWIN_DATA_MINIMIZATION
        check("observed process exit removes the last disk mapping", JsonSerializer.Deserialize<GameSessionData>(File.ReadAllText(gamePath))!.Sessions.Count == 0);
        source.Items = [cp, dota];
        games.Attach(cp);
        var livingSession = games.Current;
        games.Attach(dota);
        source.Items = [cp];
        games.Detach(notifyLegacy: false);
        check("loss reported by the overlay prunes only the exited process", JsonSerializer.Deserialize<GameSessionData>(File.ReadAllText(gamePath))!.Sessions.SequenceEqual([livingSession!]));
        source.Items = [cp, dota];
        games.Attach(dota);
        games.Detach();
        source.Inaccessible = cp.Pid;
        source.Items = [];
        var reopened = new GameSessions(source, gamePath);
        reopened.Poll();
        check("startup removes exited games and preserves inaccessible identities", JsonSerializer.Deserialize<GameSessionData>(File.ReadAllText(gamePath))!.Sessions.SequenceEqual([livingSession!]));
        source.Inaccessible = null;
        source.Items = [cp];
        reopened.Attach(cp);
        check("same process reattaches with its original identity after an inaccessible startup", reopened.Current == livingSession);
#endif
        File.WriteAllText(gamePath, JsonSerializer.Serialize(new { Names = new { Cyberpunk2077 = "Old manual name" }, SelectedProcess = cp.Key, Sessions = new[] { session } }));
        source.Items = [cp]; var migrated = new GameSessions(source, gamePath); migrated.Poll(); migrated.Attach(cp);
        check("stage 3: legacy manual mappings cannot override process label", migrated.Current?.Name == "Cyberpunk2077");
    }

    sealed class FakeProcesses : IGameProcesses
    {
        public GameProcess[] Items = [];
#if HOODWIN_DATA_MINIMIZATION
        public int? Inaccessible;
        public bool? Matches(int pid, string key) => pid == Inaccessible ? null : Find(pid)?.Key == key;
#endif
        public GameProcess? Find(int pid) => Items.FirstOrDefault(p => p.Pid == pid);
    }
    sealed class FakeService : IServiceBrowser
    {
        public int Sends, Recoveries;
        public bool Interrupt, Reject, BlockPreparation;
        public List<string?> Targets = [];
        public const string ReplyName = "Fixture assistant";
        public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (BlockPreparation) throw new IOException("Existing unrelated draft.");
            if (request.MayHaveSent) Recoveries++;
            else { Sends++; Targets.Add(request.ConversationId); }
            var id = request.ConversationId ?? Chat;
            checkpoint(request with { MayHaveSent = true, ConversationId = id, MessageId = "message-" + Sends });
            if (Interrupt) throw new OperationCanceledException();
            if (Reject) throw new ServiceResponseException("Completed but not acknowledged.");
            return Task.FromResult(new ServiceReceipt(id, "message-" + Sends, ReplyName));
        }
    }
}

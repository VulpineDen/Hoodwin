using System.Text.Json;

// Local state and filesystem fixtures only: no website, game, clipboard or profile.
internal static class RecoveryActionsSelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    static readonly byte[] Pixels = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aM0cAAAAASUVORK5CYII=");

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("recovery actions: " + name, pass);
#if HOODWIN_DATA_MINIMIZATION
        CheckManualEventLog(NewFolder(directory), check);
#endif

        var endingFolder = NewFolder(directory);
        const string oldContext = "ended-fixture:0";
        var oldEnding = new ServiceJournal { GameChat = Chat, GameContext = oldContext,
            Endings = [new(oldContext, "ended-fixture", "Old game", Chat)] };
        File.WriteAllText(Path.Combine(endingFolder, "service.json"), JsonSerializer.Serialize(oldEnding));
        using (var ending = new Fixture(endingFolder))
        {
            await ending.Controller.StartAsync();
            using var record = ReadRecord(ending.Controller);
            var service = record.RootElement.GetProperty("ServiceJournal");
            Check("an old session ending without a pending turn is recorded locally before the next handshake",
                service.GetProperty("Pending").ValueKind == JsonValueKind.Null && service.GetProperty("GameContext").GetString() == oldContext &&
                service.GetProperty("Endings")[0].GetProperty("SessionId").GetString() == "ended-fixture" &&
                !ending.Services.HasEndings && ending.Browser.ServiceSends == 1 && ending.Browser.ServiceRecoveries == 0);
        }
        using (var again = new Fixture(endingFolder))
        {
            await again.Controller.StartAsync();
            Check("a second start never replays or archives the old ending again",
                again.Controller.LastRecoveryRecord == null && !again.Services.HasEndings &&
                again.Browser.ServiceSends == 1 && again.Browser.ServiceRecoveries == 0);
        }

        var restartFolder = NewFolder(directory);
        var missingService = SeedService(restartFolder, "game");
#if HOODWIN_DATA_MINIMIZATION
        var oldJournalPath = Path.Combine(restartFolder, "service.json");
        var oldJournal = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(oldJournalPath))!;
        oldJournal["Pending"]!["BaselineIds"] = new System.Text.Json.Nodes.JsonArray("old-private-message-id");
        File.WriteAllText(oldJournalPath, oldJournal.ToJsonString());
        var oldUser = JsonSerializer.SerializeToNode(new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Fixture text", Chat, true))!;
        oldUser["BaselineIds"] = new System.Text.Json.Nodes.JsonArray();
        File.WriteAllText(TestProfile.Create(restartFolder).UserJournal, oldUser.ToJsonString());
#endif
        using (var f = new Fixture(restartFolder)) {
            await f.Controller.StartAsync();
            using var record = ReadRecord(f.Controller);
#if HOODWIN_DATA_MINIMIZATION
            Check("restart migrates populated and empty legacy arrays to readiness flags without copying old IDs",
                record.RootElement.GetProperty("ServiceJournal").GetProperty("Pending").GetProperty("BaselineCaptured").GetBoolean() &&
                record.RootElement.GetProperty("UserRequest").GetProperty("BaselineCaptured").GetBoolean() &&
                !record.RootElement.GetRawText().Contains("BaselineIds") && !record.RootElement.GetRawText().Contains("old-private-message-id"));
#endif
            Check("startup preserves the interrupted service locally without looking up its old response",
                record.RootElement.GetProperty("ServiceJournal").GetProperty("Pending").GetProperty("Id").GetString() == missingService.Id &&
                f.Services.Pending == null && f.Controller.State == ConnectionState.Idle && f.Controller.CanOpenChatPicker &&
                !f.Controller.CanStopWaiting && f.Browser.ServiceRecoveries == 0 && f.Browser.ServiceSends == 1 && f.Browser.UserSends == 0 &&
                record.RootElement.GetProperty("Reason").GetString() == "application_restart");
            await f.Controller.ReconnectAsync();
            Check("Reconnect sends a fresh connection check after local retirement",
                f.Controller.State == ConnectionState.Idle && f.Browser.ServiceRecoveries == 0 && f.Browser.ServiceSends == 2 && f.Browser.UserSends == 0);
        }
        using (var restarted = new Fixture(restartFolder)) {
            await restarted.Controller.StartAsync();
            Check("restart after explicit stop stays usable without replaying the receipt",
                restarted.Controller.State == ConnectionState.Idle && restarted.Services.Pending == null &&
                restarted.Controller.CanOpenChatPicker && restarted.Browser.ServiceRecoveries == 0 && restarted.Browser.ServiceSends == 1);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            f.Browser.ServiceGate = new();
            f.Browser.FailService = true;
            var connection = f.Controller.StartAsync();
            await Until(() => f.Controller.BackgroundHandshake && f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Until(() => f.Controller.CanSend);
            await f.Controller.SendTextAsync("Queued fixture question");
            var queued = f.Conversation.History.Single();
            f.Conversation.Draft = "Independent next draft";
            f.Browser.ServiceGate.SetResult(true);
            await Task.WhenAll(attach, connection);
            f.Conversation.Buffer.Add(new ChatTurn(Guid.NewGuid().ToString("N"), Chat, "Unrelated completed question") { Complete = true, Response = "Unrelated completed answer" });
            Check("failed handshake leaves the immediate ordinary message local",
                f.Controller.HasQueuedMessage && f.Conversation.Pending == null && f.Browser.UserSends == 0 && f.Controller.CanStopWaiting);
            Check("interrupted active receipt exposes browser inspection and stop actions",
                f.Controller.CanOpenRecoveryBrowser && f.Controller.CanStopWaiting && !f.Controller.CanOpenChatPicker);
            var state = f.Controller.State;
            f.Controller.OpenRecoveryBrowser();
            Check("opening the existing page does not change state or send",
                f.Browser.Opens == 1 && f.Controller.State == state && f.Services.Pending != null && f.Browser.ServiceSends == 1 && f.Browser.ServiceRecoveries == 0);
            await f.Controller.StopWaitingAsync();
            await f.Controller.MonitorAsync();
            using var record = ReadRecord(f.Controller);
            var savedTurns = record.RootElement.GetProperty("Turns");
            Check("stop cancels queued send intent and preserves the independent draft",
                !f.Controller.HasQueuedMessage && !queued.Complete && queued.SubmissionError?.StartsWith("Not sent.") == true &&
                f.Conversation.Draft == "Independent next draft" && f.Browser.UserSends == 0);
            Check("attached game stays paused without an automatic replacement handshake",
                f.Controller.State == ConnectionState.Connected && !f.Controller.GameReady && f.Browser.ServiceSends == 1 && f.Services.Pending == null);
            Check("recovery record includes only associated queued content",
                record.RootElement.GetProperty("QueuedRequest").GetProperty("Id").GetString() == queued.Id && savedTurns.GetArrayLength() == 1 &&
                savedTurns[0].GetProperty("Text").GetString() == "Queued fixture question" && f.Conversation.History.Count == 2);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            f.Browser.FailService = false;
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Uncertain image question", new(Pixels, "fixture.png", "image/png", "fixture"));
            var turn = f.Conversation.History.Single();
            f.Conversation.Draft = "Keep this next draft";
            Check("interrupted ordinary receipt retains its partial response before stop",
                f.Conversation.Pending is { MayHaveSent: true } && turn.Response == "Partial fixture response" && !turn.Complete);
            await f.Controller.StopWaitingAsync();
            using var record = ReadRecord(f.Controller);
            var saved = record.RootElement.GetProperty("Turns")[0];
            var recordFolder = Path.GetDirectoryName(f.Controller.LastRecoveryRecord!)!;
            var imageFiles = saved.GetProperty("Images").EnumerateArray().Select(image => image.GetProperty("File").GetString()).ToArray();
            Check("stopped ordinary receipt preserves payload and partial response without claiming completion",
                f.Conversation.Pending == null && !turn.Complete && turn.Submitted && turn.SubmissionError?.Contains("unconfirmed") == true &&
                saved.GetProperty("Text").GetString() == "Uncertain image question" && saved.GetProperty("Response").GetString() == "Partial fixture response" &&
                f.Conversation.Draft == "Keep this next draft" && f.Browser.UserSends == 1);
            Check("recovery record preserves available sent and received image bytes separately",
                imageFiles.Length == 2 && imageFiles.All(file => file != null && File.ReadAllBytes(Path.Combine(recordFolder, file)).SequenceEqual(Pixels)) &&
                !record.RootElement.GetProperty("UserRequest").TryGetProperty("ImageBytes", out _));
            await f.Controller.MonitorAsync();
            Check("ordinary stop does not silently restart the active game handshake",
                f.Controller.State == ConnectionState.Connected && f.Browser.ServiceSends == 1 && f.Browser.UserSends == 1);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            f.Browser.FailService = false;
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Excluded private fixture payload", new(Pixels, "excluded.png", "image/png", "fixture"));
            await f.Conversation.ClearSavedHistoryAsync();
            await f.Controller.StopWaitingAsync();
            using var record = ReadRecord(f.Controller);
            var json = File.ReadAllText(f.Controller.LastRecoveryRecord!);
            Check("prior Clear history retains only receipt identity in the recovery record",
                record.RootElement.GetProperty("UserRequest").ValueKind == JsonValueKind.Null &&
                record.RootElement.GetProperty("UserIdentity").GetProperty("ExcludeFromHistory").GetBoolean() &&
                record.RootElement.GetProperty("Turns")[0].GetProperty("ExcludeFromHistory").GetBoolean() &&
                !json.Contains("Excluded private fixture payload") && !json.Contains("Partial fixture response") &&
                Directory.GetFiles(Path.GetDirectoryName(f.Controller.LastRecoveryRecord!)!, "image-*.bin").Length == 0);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            f.Browser.FailService = false;
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Question retained in active receipt", new(Pixels, "missing-cache.png", "image/png", "fixture"));
            var turn = f.Conversation.History.Single();
            // Simulate unavailable temporary cache content, not failed evidence
            // storage. The durable request still owns its exact original text.
            turn.ReleaseText();
            turn.ResponseImages.Single().ReleaseResident();
            await f.Controller.StopWaitingAsync();
            using var record = ReadRecord(f.Controller);
            var saved = record.RootElement.GetProperty("Turns")[0];
            var images = saved.GetProperty("Images");
            Check("unavailable text cache falls back to receipt text without blocking stop",
                f.Conversation.Pending == null && !f.Controller.CanStopWaiting &&
                saved.GetProperty("Text").GetString() == "Question retained in active receipt" &&
                saved.GetProperty("TextReadError").ValueKind == JsonValueKind.String && !turn.Complete);
            Check("unavailable image cache is recorded while other available pixels are preserved",
                images[0].GetProperty("File").ValueKind == JsonValueKind.String &&
                images[1].GetProperty("File").ValueKind == JsonValueKind.Null &&
                images[1].GetProperty("ReadError").ValueKind == JsonValueKind.String && f.Browser.UserSends == 1);
        }

        var failedFolder = NewFolder(directory);
        var failedService = SeedService(failedFolder, "game");
        File.WriteAllText(Path.Combine(failedFolder, "recovery-records"), "Synthetic path obstruction");
        using (var f = new Fixture(failedFolder)) {
            await f.Controller.StartAsync();
            await f.Controller.StopWaitingAsync();
            Check("failed recovery-record write retains the active durable blocker",
                f.Services.Pending?.Id == failedService.Id && f.Controller.CanStopWaiting && f.Controller.LastRecoveryRecord == null &&
                f.Controller.State == ConnectionState.ServiceError &&
                JsonSerializer.Deserialize<ServiceJournal>(File.ReadAllText(Path.Combine(failedFolder, "service.json")))?.Pending?.Id == failedService.Id);
        }

        var partialFolder = NewFolder(directory);
        var partialService = SeedService(partialFolder, "game_end", withEnding: true);
        var partialUser = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Synthetic dual-journal pending question", Chat, true, "pending-user");
        File.WriteAllText(TestProfile.Create(partialFolder).UserJournal, JsonSerializer.Serialize(partialUser));
        using (var f = new Fixture(partialFolder)) {
            using (var heldJournal = new FileStream(TestProfile.Create(partialFolder).UserJournal, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                await f.Controller.StartAsync();
                Check("partial journal-clear failure keeps the remaining blocker and record actionable",
                    f.Conversation.Pending?.Id == partialUser.Id && f.Services.Pending == null && !f.Services.HasEndings &&
                    f.Controller.CanStopWaiting && f.Controller.State == ConnectionState.ServiceError && f.Controller.LastRecoveryRecord != null &&
                    f.Controller.Message.Contains(f.Controller.LastRecoveryRecord));
                using var record = ReadRecord(f.Controller);
                Check("combined recovery record covers both sides of a partial journal commit",
                    record.RootElement.GetProperty("UserIdentity").GetProperty("Id").GetString() == partialUser.Id &&
                    record.RootElement.GetProperty("ServiceJournal").GetProperty("Pending").GetProperty("Id").GetString() == partialService.Id);
                var recoveries = f.Browser.UserRecoveries;
                var previousRecord = f.Controller.LastRecoveryRecord;
                await f.Controller.ReconnectAsync();
                using var retryRecord = ReadRecord(f.Controller);
                Check("Refresh retries an unfinished stop instead of recovering or sending another exchange",
                    f.Conversation.Pending?.Id == partialUser.Id && f.Controller.CanStopWaiting &&
                    f.Browser.UserRecoveries == recoveries && f.Browser.ServiceSends == 0 &&
                    retryRecord.RootElement.GetProperty("PreviousRecord").GetString() == previousRecord);
            }
            await f.Controller.StopWaitingAsync();
            Check("retrying stop releases the remaining ending without another dispatch",
                !f.Controller.CanStopWaiting && f.Services.Pending == null && !f.Services.HasEndings &&
                f.Controller.State == ConnectionState.Idle && f.Browser.ServiceSends == 0 && f.Browser.UserSends == 0);
        }
        using (var restarted = new Fixture(partialFolder)) {
            await restarted.Controller.StartAsync();
            Check("abandoned session ending cannot recreate itself after restart",
                restarted.Controller.State == ConnectionState.Idle && !restarted.Services.HasEndings &&
                restarted.Services.Pending == null && restarted.Browser.ServiceSends == 1 && restarted.Browser.UserSends == 0);
        }
    }

#if HOODWIN_DATA_MINIMIZATION
    static void CheckManualEventLog(string root, Action<string, bool> check)
    {
        const int fileLimit = 256 * 1024;
        var evidence = Directory.CreateDirectory(Path.Combine(root, "manual-transport", "transport-evidence")).FullName;
        var path = Path.Combine(evidence, "events.jsonl");
        var latestResult = Path.Combine(evidence, "last-result.json");
        var latestReply = Path.Combine(root, "manual-transport", "last-reply.txt");
        File.WriteAllText(latestResult, "{}");
        File.WriteAllText(latestReply, "fixture reply");
        var padding = new string('x', 4000);
        using (var legacy = File.CreateText(path))
        {
            for (int i = 0; i < 130; i++) legacy.WriteLine(JsonSerializer.Serialize(new { i, padding }));
            legacy.Write("{\"partial\":");
        }
        int[] ReadIds(string file) => File.ReadLines(file).Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("i").GetInt32()).ToArray();
        ManualTransportLog.Append(evidence, new { i = 130, padding });
        var files = new[] { path + ".previous", path };
        var migrated = files.Where(File.Exists).SelectMany(ReadIds).ToArray();
        check("Manual events migrate an oversized legacy log to complete recent records", migrated.First() > 0 && migrated.Last() == 130 &&
            migrated.SequenceEqual(Enumerable.Range(migrated.First(), migrated.Length)) && files.Where(File.Exists).All(f => new FileInfo(f).Length <= fileLimit));
        for (int i = 131; i < 310; i++) ManualTransportLog.Append(evidence, new { i, padding });
        var rotated = files.SelectMany(ReadIds).ToArray();
        check("Repeated rotation bounds both event logs and preserves the latest complete events", files.All(f => new FileInfo(f).Length <= fileLimit) &&
            rotated.First() > 130 && rotated.Last() == 309 && rotated.SequenceEqual(Enumerable.Range(rotated.First(), rotated.Length)));
        check("Rotating the event log preserves the latest manual result and reply", File.ReadAllText(latestResult) == "{}" &&
            File.ReadAllText(latestReply) == "fixture reply" && Directory.GetFiles(evidence).Length == 3);
    }
#endif
    static string NewFolder(string directory)
    {
        var folder = Path.Combine(directory, "recovery-actions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); return folder;
    }
    static ServiceRequest SeedService(string folder, string kind, bool withEnding = false)
    {
        var id = Guid.NewGuid().ToString("N");
        var request = new ServiceRequest(id, kind, "fixture-session:0", "[Hoodwin service " + id + "]\nSynthetic recovery check", Chat, true);
        var journal = new ServiceJournal { Pending = request, GameChat = withEnding ? Chat : null,
            GameContext = withEnding ? request.ContextKey : null,
            Endings = withEnding ? [new(request.ContextKey, "fixture-session", "fixture-game", Chat)] : [] };
        File.WriteAllText(Path.Combine(folder, "service.json"), JsonSerializer.Serialize(journal));
        return request;
    }
    static JsonDocument ReadRecord(SetupController controller) => JsonDocument.Parse(File.ReadAllText(controller.LastRecoveryRecord ?? throw new IOException("No recovery record was produced.")));
    static async Task Until(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready()) { if (Environment.TickCount64 >= deadline) throw new TimeoutException("Recovery action fixture did not settle."); await Task.Delay(10); }
    }

    sealed class Fixture : IDisposable
    {
        public readonly FakeBrowser Browser = new();
        public readonly Stage3SelfTest.FakeProcesses Processes = new();
        public readonly ServiceCoordinator Services;
        public readonly UserConversation Conversation;
        public readonly SetupController Controller;
        public Fixture(string folder)
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            if (!File.Exists(Path.Combine(folder, "settings.json"))) store.Save(new() { ConversationId = Chat });
            Services = new(Browser, Path.Combine(folder, "service.json"));
            Conversation = new(Browser, TestProfile.Create(folder));
            var games = new GameSessions(Processes, Path.Combine(folder, "games.json"));
            Controller = ControllerFixture.Create(Browser, store, services: Services, games: games, conversation: Conversation);
        }
        public void Dispose() => Controller.Dispose();
    }
    sealed class FakeBrowser : ISetupBrowser, IServiceBrowser, IUserBrowser, IIdleBrowser
    {
        public bool FailService;
        public TaskCompletionSource<bool>? ServiceGate;
        public int ServiceSends, ServiceRecoveries, UserSends, UserRecoveries, Opens;
        string path = "/";
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task NavigateAsync(string url, CancellationToken token) { path = new Uri(url).AbsolutePath; return Task.CompletedTask; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot("signedIn", [new(Chat, "Fixture conversation")], path));
        public void ShowSignIn() => Opens++;
        public void HideSignIn() { }
        public Task ReleaseAsync(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (request.MayHaveSent) ServiceRecoveries++; else ServiceSends++;
            checkpoint(request with { MayHaveSent = true });
            if (ServiceGate != null) await ServiceGate.Task.WaitAsync(token);
            if (FailService) throw new IOException("Synthetic persisted send is uncertain and its message is not rendered.");
            checkpoint(request with { MayHaveSent = true, MessageId = "service-" + request.Id });
            return new(request.ConversationId ?? Chat, "service-" + request.Id, "Fixture");
        }
        public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
        {
            if (!request.MayHaveSent) UserSends++; else UserRecoveries++;
            checkpoint(request with { MayHaveSent = true, MessageId = request.MessageId ?? "ordinary-fixture", ImageBytes = null });
            progress(new("Partial fixture response", [new("received-fixture", "ready", Pixels)]));
            throw new IOException("Synthetic interrupted ordinary response.");
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
    }
}

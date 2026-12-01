using System.Text.Json;

// Synthetic cold-reconnect fixtures. No website, real game or user profile is used.
internal static class ReconnectSelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("reconnect: " + name, pass);

        var settingsFolder = NewFolder(directory);
        var settingsFile = Path.Combine(settingsFolder, "settings.json");
        var settingsStore = new SettingsStore(settingsFile);
        File.WriteAllText(settingsFile, JsonSerializer.Serialize(new { Version = 1, ConversationId = Chat }));
        Check("older settings default the handshake deadline to fifteen seconds", settingsStore.Load().HandshakeTimeoutSeconds == 15);
        Check("legacy selection restores the signed-in ChatGPT destination", settingsStore.Load().SelectedChat is { Id: Chat, Scope: var scope } && scope == ChatGptProvider.SignedInAccount);
        using (var f = new Fixture(settingsFolder)) {
            await f.Controller.StartAsync();
            using (var form = new MainSettingsForm(f.Controller) { Opacity = 0, ShowInTaskbar = false }) {
                form.Show(); form.Size = form.MinimumSize; form.PerformLayout();
                var timeout = Descendants(form).OfType<NumericUpDown>().Single(c => c.AccessibleName == "Handshake timeout in seconds");
                Check("main Connection settings expose the fifteen-second default", timeout.Value == 15 && timeout.Enabled);
                Check("the handshake editor offers one through three hundred seconds", timeout.Minimum == 1 && timeout.Maximum == 300);
                timeout.Value = 37;
                Descendants(form).OfType<Button>().Single(b => b.AccessibleName == "Apply handshake timeout").PerformClick();
                await Until(() => !f.Controller.Busy && f.Controller.State == ConnectionState.Idle);
                Check("saving a timeout leaves the existing handshake untouched", f.Browser.Exchanges == 1 && f.Controller.LauncherConnected);
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(directory, "main-settings-reconnect.png"));
            }
            await f.Controller.ReconnectAsync();
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.SelectAsync(Chat);
            await f.Controller.CloseChatPickerAsync();
            Check("configured timeout persists through reconnect and conversation selection",
                f.Controller.Settings.HandshakeTimeoutSeconds == 37 && settingsStore.Load().HandshakeTimeoutSeconds == 37 && f.Browser.Exchanges == 2);
            bool rejected = false;
            try { await f.Controller.SetHandshakeTimeoutSeconds(0); } catch (InvalidDataException) { rejected = true; }
            Check("out-of-range timeout edits leave the saved preference unchanged",
                rejected && f.Controller.Settings.HandshakeTimeoutSeconds == 37 && settingsStore.Load().HandshakeTimeoutSeconds == 37);
        }
        using (var restarted = new Fixture(settingsFolder)) {
            await restarted.Controller.StartAsync();
            Check("process restart restores the configured timeout", restarted.Controller.Settings.HandshakeTimeoutSeconds == 37);
        }
        bool normalized = true;
        foreach (var invalid in new[] { 0, 301 }) {
            File.WriteAllText(settingsFile, JsonSerializer.Serialize(new GameFoxSettings { ConversationId = Chat, HandshakeTimeoutSeconds = invalid }));
            normalized &= settingsStore.Load().HandshakeTimeoutSeconds == 15;
        }
        Check("invalid persisted timeout values safely use the default", normalized);
        foreach (int endpoint in new[] { 1, 300 }) {
            settingsStore.Save(new GameFoxSettings { ConversationId = Chat, HandshakeTimeoutSeconds = endpoint });
            Check($"a {endpoint}-second timeout survives a settings round trip", settingsStore.Load().HandshakeTimeoutSeconds == endpoint);
        }

        var startupFolder = NewFolder(directory);
        var startupReceipts = SeedPending(startupFolder);
        using (var f = new Fixture(startupFolder)) {
            bool inspectedActiveReceipt = false;
            f.Browser.BeforePageWork = () => inspectedActiveReceipt |= PendingOnDisk(startupFolder);
            await f.Controller.StartAsync();
            Check("startup deactivates persisted receipts before opening or reading the selected page",
                !inspectedActiveReceipt && f.Services.Pending == null && f.Conversation.Pending == null &&
                !f.Services.HasEndings && f.Browser.Navigations > 0 && f.Browser.Reads > 0);
            Check("startup performs no old receipt exchange or ordinary send",
                f.Browser.Exchanges == 1 && f.Browser.ServiceRecoveries == 0 && f.Browser.UserCalls == 0 && f.Browser.DraftDiscards == 0 &&
                f.Controller.State == ConnectionState.Idle && f.Controller.CanOpenChatPicker && !f.Controller.GameReady);
            using var record = ReadRecord(f.Controller);
            Check("cold startup preserves old identities locally without claiming completion",
                record.RootElement.GetProperty("ServiceJournal").GetProperty("Pending").GetProperty("Id").GetString() == startupReceipts.Service.Id &&
                record.RootElement.GetProperty("UserIdentity").GetProperty("Id").GetString() == startupReceipts.User.Id &&
                f.Conversation.History.All(t => t.Id != startupReceipts.User.Id || !t.Complete));
            await f.Controller.ReconnectAsync();
            Check("another cold reconnect stays idle without resurrecting archived work",
                f.Controller.State == ConnectionState.Idle && !f.Controller.Busy &&
                f.Browser.Exchanges == 2 && f.Browser.UserCalls == 0 && !PendingOnDisk(startupFolder));
        }
        using (var restarted = new Fixture(startupFolder)) {
            await restarted.Controller.StartAsync();
            Check("later process startup remains usable with the old journals inactive",
                restarted.Controller.State == ConnectionState.Idle && restarted.Browser.Exchanges == 1 &&
                restarted.Browser.UserCalls == 0 && restarted.Controller.CanOpenChatPicker);
        }

        var unsentFolder = NewFolder(directory);
        var unsentImage = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Unsent image comment", Chat,
            ImageName: "unsent.png", ImageMime: "image/png");
        File.WriteAllText(Path.Combine(unsentFolder, "user.json"), JsonSerializer.Serialize(unsentImage));
        using (var f = new Fixture(unsentFolder))
        {
            await f.Controller.StartAsync();
            using var record = ReadRecord(f.Controller);
            var archived = record.RootElement.GetProperty("UserRequest");
            Check("startup preserves known-unsent image metadata before retiring the local receipt",
                archived.GetProperty("Id").GetString() == unsentImage.Id && archived.GetProperty("Text").GetString() == unsentImage.Text &&
                archived.GetProperty("ImageName").GetString() == unsentImage.ImageName && !archived.GetProperty("MayHaveSent").GetBoolean() &&
                f.Controller.Message.Contains("unsent screenshot") && f.Conversation.Pending == null &&
                f.Browser.UserCalls == 0 && f.Browser.DraftDiscards == 0);
        }

        var blockedFolder = NewFolder(directory);
        var blockedReceipts = SeedPending(blockedFolder);
        File.WriteAllText(Path.Combine(blockedFolder, "recovery-records"), "Synthetic local archive obstruction");
        using (var f = new Fixture(blockedFolder)) {
            await f.Controller.StartAsync();
            Check("failed local archival prevents startup page activity and keeps receipts",
                f.Browser.Initializations == 0 && f.Browser.Recreates == 0 && f.Browser.Navigations == 0 && f.Browser.Reads == 0 &&
                f.Browser.Exchanges == 0 && f.Browser.UserCalls == 0 &&
                f.Services.Pending?.Id == blockedReceipts.Service.Id && f.Conversation.Pending?.Id == blockedReceipts.User.Id &&
                f.Controller.State is ConnectionState.Error or ConnectionState.ServiceError && !f.Controller.Busy);
            await f.Controller.ReconnectAsync();
            Check("reconnect retries local archival without inspecting the remote receipt",
                f.Browser.Navigations == 0 && f.Browser.Reads == 0 && f.Browser.Exchanges == 0 && f.Browser.UserCalls == 0 &&
                f.Services.Pending?.Id == blockedReceipts.Service.Id && f.Conversation.Pending?.Id == blockedReceipts.User.Id);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            f.Browser.ServiceGate = new();
            var initial = f.Controller.StartAsync();
            await Until(() => f.Controller.BackgroundHandshake && f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Until(() => f.Controller.CanSend);
            await f.Controller.SendTextAsync("Question waiting behind a handshake");
            f.Conversation.Draft = "Independent next draft";
            Check("fixture has one active handshake and one locally waiting ordinary message",
                f.Controller.Busy && f.Controller.HasQueuedMessage && f.Browser.ServiceSends == 1 && f.Browser.UserCalls == 0);
            var resetsBefore = f.Browser.Recreates + f.Browser.Releases;
            f.Browser.ServiceGate = null;
            await f.Controller.ReconnectAsync();
            await Task.WhenAll(attach, initial);
            Check("reconnect cancels and drains the active handshake without submitting the queued message",
                f.Browser.ServiceCancellations == 1 && f.Browser.Exchanges == 2 && f.Browser.UserCalls == 0 &&
                !f.Controller.HasQueuedMessage && f.Services.Pending == null && !f.Controller.Busy);
            Check("reconnect detaches game resources and returns to cold idle",
                f.Controller.Games?.Current == null && f.ResourceReleases > 0 && f.Controller.State == ConnectionState.Idle &&
                !f.Controller.GameReady && f.Browser.Recreates + f.Browser.Releases > resetsBefore &&
                f.Conversation.Draft == "Independent next draft");
            await f.Controller.MonitorAsync();
            Check("idle monitoring cannot restart the cancelled handshake",
                f.Controller.State == ConnectionState.Idle && f.Browser.ServiceSends == 2 && f.Browser.UserCalls == 0);
            f.Browser.ServiceGate = null;
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("later explicit attachment uses the fresh handshake",
                f.Controller.GameReady && f.Browser.ServiceSends == 2 && f.Browser.ServiceRecoveries == 0 && f.Browser.UserCalls == 0);
        }

        using (var f = new Fixture(NewFolder(directory), saveHistory: true)) {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            var completed = new ChatTurn(Guid.NewGuid().ToString("N"), Chat, "Completed local fixture question") {
                Response = "Completed local fixture answer", Complete = true, Submitted = true, GenerationComplete = true
            };
            f.Conversation.Buffer.Add(completed);
            f.Browser.UserGate = new();
            var send = f.Controller.SendTextAsync("Interrupted ordinary fixture question");
            await Until(() => f.Conversation.Pending?.MayHaveSent == true);
            var pendingId = f.Conversation.Pending!.Id;
            f.Conversation.Draft = "Next draft survives reconnect";
            await f.Controller.ReconnectAsync();
            await send;
            var saved = await f.Conversation.Archive.RestoreAsync(20);
            Check("reconnect drains the ordinary receiver and does not inspect or resend its old receipt",
                f.Browser.UserCancellations == 1 && f.Browser.UserCalls == 1 && f.Browser.UserSends == 1 &&
                f.Conversation.Pending == null && f.Browser.Exchanges == 2 && f.Controller.State == ConnectionState.Idle);
            Check("completed dirty history is saved while the unfinished turn stays uncompleted",
                saved.Any(t => t.Id == completed.Id && t.Text == "Completed local fixture question" && t.Response == "Completed local fixture answer") &&
                saved.All(t => t.Id != pendingId) && f.Conversation.Draft == "Next draft survives reconnect");
            using var record = ReadRecord(f.Controller);
            var pendingTurn = record.RootElement.GetProperty("Turns").EnumerateArray().Single(t => t.GetProperty("Id").GetString() == pendingId);
            Check("the cancelled receiver keeps its request and partial response in local evidence",
                record.RootElement.GetProperty("UserIdentity").GetProperty("Id").GetString() == pendingId &&
                pendingTurn.GetProperty("Text").GetString() == "Interrupted ordinary fixture question" &&
                pendingTurn.GetProperty("Response").GetString() == "Partial fixture response");
        }

        using (var f = new Fixture(NewFolder(directory))) {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.Fail();
            var recreates = f.Browser.Recreates;
            var reads = f.Browser.Reads;
            var exchanges = f.Browser.Exchanges;
            await f.Controller.MonitorAsync();
            await f.Controller.MonitorAsync();
            Check("browser failure requires explicit reconnect without automatic recreation or receipt work",
                f.Browser.Recreates == recreates && f.Browser.Reads == reads && f.Browser.Exchanges == exchanges &&
                f.Browser.UserCalls == 0 && f.Browser.NeedsRecovery && !f.Controller.Busy &&
                f.Controller.State is ConnectionState.Error or ConnectionState.ServiceError);
            await f.Controller.ReconnectAsync();
            Check("explicit reconnect after browser failure only validates the saved selection",
                !f.Browser.NeedsRecovery && f.Controller.State == ConnectionState.Idle && f.Controller.Games?.Current == null &&
                f.Browser.Exchanges == exchanges + 1 && f.Browser.UserCalls == 0 && f.Browser.Reads > reads);
        }

        using (var f = new Fixture(NewFolder(directory))) {
            await f.Controller.StartAsync();
            int failureEvents = 0;
            bool failedWithoutEvent = false;
            f.Browser.Failed += () => failureEvents++;
            f.Controller.Changed += () => failedWithoutEvent |= f.Controller.State == ConnectionState.Error && f.Browser.NeedsRecovery;
            f.Browser.FailInitialization = true;
            await f.Controller.ReconnectAsync();
            var message = f.Controller.Message;
            Check("initialization failure after cold reset reports an explicit actionable error without a Failed event",
                failedWithoutEvent && failureEvents == 0 && f.Controller.State == ConnectionState.Error && !f.Controller.Busy &&
                f.Controller.CanReconnect && message.Contains("Synthetic initialization failure") && f.Browser.Exchanges == 1 && f.Browser.UserCalls == 0);
            await f.Controller.MonitorAsync();
            Check("failed initialization remains an error instead of an indefinite checking state",
                f.Controller.State == ConnectionState.Error && f.Controller.Message == message && !f.Controller.Busy);
            f.Browser.FailInitialization = false;
            await f.Controller.ReconnectAsync();
            Check("a later explicit reconnect recovers readiness with a fresh handshake after initialization failure",
                f.Controller.State == ConnectionState.Idle && f.Browser.Exchanges == 2 && f.Browser.UserCalls == 0);
        }

        var signedOutFolder = NewFolder(directory);
        SeedPending(signedOutFolder);
        using (var f = new Fixture(signedOutFolder)) {
            f.Browser.PageState = "signIn";
            await f.Controller.StartAsync();
            Check("signed-out cold startup requests manual sign-in without recovering old exchanges",
                f.Controller.State == ConnectionState.SignInRequired && f.Controller.CanSignIn &&
                f.Services.Pending == null && f.Conversation.Pending == null && f.Browser.Exchanges == 0 && f.Browser.UserCalls == 0);
        }

        var timeoutFolder = NewFolder(directory);
        using (var f = new Fixture(timeoutFolder, handshakeTimeout: TimeSpan.FromMilliseconds(80))) {
            f.Browser.ServiceGate = new();
            int errorTransitions = 0;
            var previousState = f.Controller.State;
            var previousMessage = f.Controller.Message;
            f.Controller.Changed += () => {
                if ((f.Controller.State is ConnectionState.Error or ConnectionState.ServiceError) &&
                    (f.Controller.State != previousState || f.Controller.Message != previousMessage)) errorTransitions++;
                previousState = f.Controller.State; previousMessage = f.Controller.Message;
            };
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            await f.Controller.StartAsync();
            Check("handshake uses the shared fifteen-second policy and a bounded synthetic override",
                HandshakeDeadline.Timeout == TimeSpan.FromSeconds(15) && elapsed.Elapsed < TimeSpan.FromSeconds(3) &&
                f.Browser.ServiceCancellations == 1 && !f.Controller.Busy &&
                (f.Controller.State is ConnectionState.Error or ConnectionState.ServiceError) &&
                f.Controller.Message.Contains("0.08 seconds") && errorTransitions == 1);
            await f.Controller.MonitorAsync();
            await f.Controller.MonitorAsync();
            var errors = Path.Combine(timeoutFolder, "connection-errors.jsonl");
            var entries = File.Exists(errors) ? File.ReadAllLines(errors) : [];
            Check("expired handshake records one error and never starts another exchange automatically",
                f.Browser.Exchanges == 1 && f.Browser.UserCalls == 0 && entries.Length == 1 && errorTransitions == 1 &&
                JsonDocument.Parse(entries[0]).RootElement.GetProperty("failure").GetProperty("reasonCode").GetString() == "handshake_timeout");
        }

        using (var f = new Fixture(NewFolder(directory))) {
            await f.Controller.StartAsync();
            f.Browser.ServiceGate = new();
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            await f.Controller.SetHandshakeTimeoutSeconds(1);
            Check("editing the timeout leaves the established connection active", f.Controller.LauncherConnected && f.Browser.ServiceCancellations == 0);
            await f.Controller.ReconnectAsync();
            Check("the saved nondefault deadline controls the handshake and its error message",
                elapsed.Elapsed >= TimeSpan.FromMilliseconds(800) && elapsed.Elapsed < TimeSpan.FromSeconds(4) &&
                f.Browser.ServiceCancellations == 1 && f.Controller.Message.Contains("within 1 second.") &&
                (f.Controller.State is ConnectionState.Error or ConnectionState.ServiceError) && !f.Controller.Busy);
        }
    }

    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls) {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    static string NewFolder(string directory)
    {
        var folder = Path.Combine(directory, "reconnect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); return folder;
    }
    static (ServiceRequest Service, ServiceRequest User) SeedPending(string folder)
    {
        var service = new ServiceRequest(Guid.NewGuid().ToString("N"), "game", "old-fixture-session:0", "Synthetic old handshake", Chat, true);
        var user = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Synthetic persisted question", Chat, true, "old-user-message", []);
        File.WriteAllText(Path.Combine(folder, "service.json"), JsonSerializer.Serialize(new ServiceJournal {
            Pending = service, GameChat = Chat, GameContext = service.ContextKey,
            Endings = [new(service.ContextKey, "old-fixture-session", "old-fixture-game", Chat)]
        }));
        File.WriteAllText(Path.Combine(folder, "user.json"), JsonSerializer.Serialize(user));
        return (service, user);
    }
    static bool PendingOnDisk(string folder)
    {
        var serviceFile = Path.Combine(folder, "service.json");
        var userFile = Path.Combine(folder, "user.json");
        return (File.Exists(serviceFile) && JsonSerializer.Deserialize<ServiceJournal>(File.ReadAllText(serviceFile)) is { Pending: not null }) ||
            (File.Exists(userFile) && JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(userFile)) != null);
    }
    static JsonDocument ReadRecord(SetupController controller) => JsonDocument.Parse(File.ReadAllText(controller.LastRecoveryRecord ?? throw new IOException("No local recovery record was produced.")));
    static async Task Until(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready()) { if (Environment.TickCount64 >= deadline) throw new TimeoutException("Reconnect fixture did not settle."); await Task.Delay(10); }
    }

    sealed class Fixture : IDisposable
    {
        public readonly FakeBrowser Browser = new();
        public readonly Stage3SelfTest.FakeProcesses Processes = new();
        public readonly ServiceCoordinator Services;
        public readonly UserConversation Conversation;
        public readonly SetupController Controller;
        public int ResourceReleases;
        public Fixture(string folder, bool saveHistory = false, TimeSpan? handshakeTimeout = null)
        {
            var store = new SettingsStore(Path.Combine(folder, "settings.json"));
            if (!File.Exists(Path.Combine(folder, "settings.json"))) store.Save(new() { ConversationId = Chat, SaveHistoryEnabled = saveHistory });
            Services = new(Browser, Path.Combine(folder, "service.json"));
            Conversation = new(Browser, Path.Combine(folder, "user.json"));
            var games = new GameSessions(Processes, Path.Combine(folder, "games.json"));
            Controller = ControllerFixture.Create(Browser, store, picker: () => new FakeBrowser(), services: Services, games: games, conversation: Conversation, manageLifecycle: true,
                handshakeTimeout: handshakeTimeout);
            Controller.SessionResourcesReleased += () => ResourceReleases++;
        }
        public void Dispose() => Controller.Dispose();
    }
    sealed class FakeBrowser : ISetupBrowser, IServiceBrowser, IUserBrowser, IIdleBrowser, IRecoverableBrowser
    {
        public bool NeedsRecovery { get; private set; }
        public event Action? Failed;
        public Action? BeforePageWork;
        public string PageState = "signedIn";
        public bool FailInitialization;
        public TaskCompletionSource<bool>? ServiceGate, UserGate;
        public int Initializations, Recreates, Releases, Navigations, Reads, Exchanges, ServiceSends, ServiceRecoveries,
            ServiceCancellations, UserCalls, UserSends, UserCancellations, DraftDiscards;
        string path = "/";
        public void Fail() { NeedsRecovery = true; Failed?.Invoke(); }
        public Task InitializeAsync(CancellationToken token) {
            Initializations++; BeforePageWork?.Invoke();
            if (FailInitialization) { NeedsRecovery = true; throw new IOException("Synthetic initialization failure"); }
            NeedsRecovery = false; return Task.CompletedTask;
        }
        public Task RecreateAsync(CancellationToken token) { Recreates++; BeforePageWork?.Invoke(); NeedsRecovery = false; return Task.CompletedTask; }
        public Task NavigateAsync(string url, CancellationToken token) { Navigations++; BeforePageWork?.Invoke(); path = new Uri(url).AbsolutePath; return Task.CompletedTask; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) { Reads++; BeforePageWork?.Invoke(); return Task.FromResult(new PageSnapshot(PageState, [new(Chat, "Fixture conversation")], path)); }
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public Task ReleaseAsync(CancellationToken token) { Releases++; NeedsRecovery = false; return Task.CompletedTask; }
        public void Dispose() { }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            Exchanges++;
            if (request.MayHaveSent) ServiceRecoveries++; else ServiceSends++;
            checkpoint(request with { MayHaveSent = true });
            try { if (ServiceGate != null) await ServiceGate.Task.WaitAsync(token); }
            catch (OperationCanceledException) { ServiceCancellations++; throw; }
            checkpoint(request with { MayHaveSent = true, MessageId = "service-" + request.Id });
            return new(request.ConversationId ?? Chat, "service-" + request.Id, "Fixture");
        }
        public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
        {
            UserCalls++;
            if (!request.MayHaveSent) UserSends++;
            checkpoint(request with { MayHaveSent = true, MessageId = request.MessageId ?? "ordinary-fixture", BaselineIds = [] });
            progress(new("Partial fixture response", []));
            try { if (UserGate != null) await UserGate.Task.WaitAsync(token); }
            catch (OperationCanceledException) { UserCancellations++; throw; }
            progress(new("Completed fixture response", [], true));
            return new(request.ConversationId ?? Chat, request.MessageId ?? "ordinary-fixture");
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) { DraftDiscards++; return Task.CompletedTask; }
    }
}

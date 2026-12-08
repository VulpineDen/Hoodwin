using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

// Explicit measurement harness only. Does not select a production idle policy.
// Real mode uses the owned profile/selected chat, isolated journals and connection
// checks only. Synthetic session content never reaches the website or clipboard.
internal sealed class LifecycleDiagnostics(bool localOnly) : Form
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    readonly List<object> evidence = [];
    string report = "";
    protected override bool ShowWithoutActivation => true;
    internal void Start() { Opacity = 0; ShowInTaskbar = false; Shown += async (_, _) => await RunAsync(); }
    void Record(object value) {
        evidence.Add(value);
        File.WriteAllText(report, JsonSerializer.Serialize(new { localOnly, evidence }, new JsonSerializerOptions { WriteIndented = true }));
    }
    async Task RunAsync()
    {
        bool handshakeOnly = Environment.GetCommandLineArgs().Any(a => a is "--handshake-measure" or "--handshake-local");
        var root = Hoodwin.Tests.ManualProbes.ArtifactsRoot;
        var privateDir = Path.Combine(root, "private");
        var work = Path.Combine(privateDir, "lifecycle-probe", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(work);
        report = Path.Combine(root, "evidence", handshakeOnly ? (localOnly ? "handshake-local.json" : "handshake-measurement.json") : localOnly ? "lifecycle-local.json" : "lifecycle-measurement.json");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        var timing = new StartupTiming();
            using var singleton = Hoodwin.Tests.ManualProbes.AcquireApplicationMutex(out bool exclusive);
        try {
            if (!exclusive) throw new IOException("Close the main Hoodwin before measuring its browser profile.");
            if (Environment.GetCommandLineArgs().Contains("--lifecycle-release-local")) { await CheckLocalRelease(work); return; }
            var saved = localOnly ? new HoodwinSettings { ConversationId = "12345678-1234-1234-1234-123456789abc" } : new SettingsStore(Path.Combine(privateDir, "settings.json")).Load();
            if (saved.ConversationId == null || saved.NewChatPending) throw new IOException("An existing selected chat is required.");
            if (!localOnly) {
                var userPath = Path.Combine(privateDir, "user-journal.json");
                if (File.Exists(userPath) && JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(userPath)) != null) throw new IOException("Recover the pending user request first.");
                var servicePath = Path.Combine(privateDir, "service-journal.json");
                if (File.Exists(servicePath) && JsonSerializer.Deserialize<ServiceJournal>(File.ReadAllText(servicePath))?.Pending != null) throw new IOException("Recover the pending service request first.");
            }
            // Settings and synthetic history are isolated. User settings/archives are untouched.
            var store = new SettingsStore(Path.Combine(work, "settings.json"));
            store.Save(saved with { OverlayEnabled = false, SaveHistoryEnabled = false, DebugStartupTimingEnabled = handshakeOnly });
            using var browser = new ProbeBrowser(Path.Combine(privateDir, "browser-profile"), localOnly, timing);
            var services = new ServiceCoordinator(browser, Path.Combine(work, "service-journal.json"));
            var processes = new Stage3SelfTest.FakeProcesses();
            var games = new GameSessions(processes, Path.Combine(work, "games.json"));
            var user = new UserConversation(browser, Path.Combine(work, "user-journal.json"));
            using var controller = ControllerFixture.Create(browser, store, services: services, games: games, conversation: user, startupTiming: timing);
            using var launcher = new LauncherForm(controller, () => { });
            using var overlay = new OverlayController(controller, processes, _ => { });
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            using var cancel = deadline.Token.Register(controller.Cancel);
            if (handshakeOnly) Record(new { phase = "method", scope = "Three connection checks after full browser allocation; existing bounded StartupTiming enabled only in isolated settings. No synthetic images/history, game context or ordinary sends. DOM observations have the existing 300 ms polling interval, not server-side timestamps." });
            else Record(new { phase = "method", syntheticFrame = "3840x2160 FP16", syntheticHistory = "8 completed text turns, about 16 MiB UTF-16", memory = "Private committed bytes and working set; summed working sets can double-count shared pages. No forced GC in primary samples.", scope = "Hidden launcher, overlay and controller with probe-owned connection checks. No game context or ordinary sends. GPU allocations and crashpad are not counted." });
            browser.BeginCycle();
            await controller.StartAsync();
            RequireReady(controller, services, user);
            Record(new { phase = "initial_ready", timings = browser.Timings() });
            if (handshakeOnly) {
                for (int i = 0; i < 2; i++) {
                    double releaseMs = await browser.ReleaseAsync(deadline.Token);
                    services.Invalidate();
                    Record(new { phase = "browser_processes_exited", cycle = i + 1, releaseMs });
                    browser.BeginCycle();
                    await controller.RefreshAsync();
                    RequireReady(controller, services, user);
                    Record(new { phase = "restored_ready", cycle = i + 1, timings = browser.Timings() });
                }
                Record(new { phase = "complete", pass = true, connectionExchanges = browser.Exchanges, userSends = 0, productionPolicyChanged = false });
                return;
            }
            await Samples("initial_idle", browser, user, overlay, deadline.Token);

            games.Attach(processes.Process);
            Seed(user, overlay, saved.ConversationId, processes.Process);
            await user.Buffer.TrimAsync();
            await Samples("synthetic_session_loaded", browser, user, overlay, deadline.Token);
            processes.Alive = false; games.Poll();
            while (user.HistoryBusy) await Task.Delay(20, deadline.Token);
            await Samples("existing_game_exit_cleanup", browser, user, overlay, deadline.Token);
            if (user.History.Count != 0) throw new IOException("Completed history was not released.");
            // Exercise the existing explicit draft-release method only in this harness.
            // Production game-exit behavior remains unchanged pending its own implementation.
            typeof(OverlayController).GetMethod("ReleaseScreenshot", Fields)!.Invoke(overlay, null);
            await Samples("draft_released_browser_retained", browser, user, overlay, deadline.Token);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            await Samples("diagnostic_gc_browser_retained", browser, user, overlay, deadline.Token);

            for (int i = 0; i < (localOnly ? 1 : 3); i++) {
                RequireReady(controller, services, user);
                double releaseMs = await browser.ReleaseAsync(deadline.Token);
                services.Invalidate();
                Record(new { phase = "browser_processes_exited", cycle = i + 1, releaseMs });
                await Samples("browser_released_" + (i + 1), browser, user, overlay, deadline.Token);
                browser.BeginCycle();
                await controller.RefreshAsync();
                RequireReady(controller, services, user);
                Record(new { phase = "restored_ready", cycle = i + 1, timings = browser.Timings() });
                await Samples("restored_idle_" + (i + 1), browser, user, overlay, deadline.Token);
            }
            Record(new { phase = "complete", pass = true, connectionExchanges = browser.Exchanges, userSends = 0, productionPolicyChanged = false });
        } catch (Exception ex) { Record(new { phase = "error", error = ex.GetType().Name, ex.Message }); Environment.ExitCode = 1; }
        finally {
            if (handshakeOnly) {
                timing.SetEnabled(false, work);
                var trace = Path.Combine(work, "startup-timing.jsonl");
                if (File.Exists(trace)) File.Copy(trace, Path.Combine(root, "evidence", localOnly ? "handshake-local-timing.jsonl" : "handshake-timing.jsonl"), true);
            }
            Close();
        }
    }
    static void RequireReady(SetupController controller, ServiceCoordinator services, UserConversation user) {
        if (controller.State != ConnectionState.Ready || controller.Busy || services.Pending != null || user.Pending != null)
            throw new IOException("Measurement stopped before readiness: " + controller.State + ". " + controller.Message);
    }
    async Task CheckLocalRelease(string work) {
        File.WriteAllText(Path.Combine(work, "index.html"), "<!doctype html><html><body>Local release fixture</body></html>");
        foreach (bool explicitControl in new[] { false, true }) {
            using var browser = new SetupBrowser(Path.Combine(work, "profile"), configure: core => core.SetVirtualHostNameToFolderMapping("chatgpt.com", work, CoreWebView2HostResourceAccessKind.DenyCors));
            using var token = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await browser.InitializeAsync(token.Token);
            await browser.NavigateAsync("https://chatgpt.com/index.html", token.Token);
            var env = browser.BrowserControl.CoreWebView2.Environment;
            int pid = (int)browser.BrowserControl.CoreWebView2.BrowserProcessId;
            using var process = Process.GetProcessById(pid); _ = process.Handle;
            var exited = new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2BrowserProcessExitedEventArgs> handler = (_, _) => exited.TrySetResult(true);
            env.BrowserProcessExited += handler;
            var watch = Stopwatch.StartNew();
            if (explicitControl) browser.BrowserControl.Dispose();
            browser.Dispose();
            await process.WaitForExitAsync(token.Token).WaitAsync(TimeSpan.FromSeconds(20), token.Token);
            bool received = exited.Task.IsCompleted;
            bool alive;
            try { using var p = Process.GetProcessById(pid); alive = !p.HasExited; } catch (ArgumentException) { alive = false; }
            Record(new { phase = "local_release", explicitControl, received, alive, elapsedMs = watch.Elapsed.TotalMilliseconds, browserDisposed = browser.IsDisposed, controlDisposed = browser.BrowserControl.IsDisposed });
            env.BrowserProcessExited -= handler;
            if (alive) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Delay(2000, token.Token); }
        }
    }
    static void Seed(UserConversation user, OverlayController overlay, string chat, GameProcess process) {
        for (int i = 0; i < 8; i++) user.Buffer.Add(new("probe-" + i, chat, new string((char)('a' + i), 512 * 1024)) { Response = new string('r', 512 * 1024), Submitted = true, Complete = true, GenerationComplete = true });
        var frame = HdrSelfTest.Fixture(i => new System.Numerics.Vector3((i % 255) / 100f), 3840, 2160);
        var source = new ScreenshotSource(frame);
        var draft = new ScreenshotDraft(source.Render(false), chat, new(IntPtr.Zero, process), source);
        typeof(OverlayController).GetField("screenshot", Fields)!.SetValue(overlay, draft);
        ((ScreenshotPreview)typeof(OverlayController).GetField("preview", Fields)!.GetValue(overlay)!).SetDraft(draft);
    }
    async Task Samples(string phase, ProbeBrowser browser, UserConversation user, OverlayController overlay, CancellationToken token) {
        for (int i = 0; i < (localOnly ? 1 : 5); i++) {
            await Task.Delay(localOnly ? 20 : 2000, token);
            using var app = Process.GetCurrentProcess();
            var rows = browser.Processes();
            Record(new { phase, sample = i + 1, appPrivateBytes = app.PrivateMemorySize64, appWorkingSetBytes = app.WorkingSet64,
                webPrivateBytes = rows.Sum(r => r.PrivateBytes), webWorkingSetBytes = rows.Sum(r => r.WorkingSetBytes), processes = rows,
                managedBytes = GC.GetTotalMemory(false), historyTurns = user.History.Count, historyTextBytes = user.Buffer.TextBytes,
                historyImageBytes = user.Buffer.ImageBytes, retainedScreenshot = typeof(OverlayController).GetField("screenshot", Fields)!.GetValue(overlay) != null });
        }
    }
    internal sealed record ProcessMemory(int Pid, string Kind, long PrivateBytes, long WorkingSetBytes);
    // Forwarding is confined to this probe: keep the same controller/UI while disposing
    // its owned browser and recreating it through the existing recovery path.
    sealed class ProbeBrowser(string profile, bool local, StartupTiming timing) : ISetupBrowser, IServiceBrowser, IUserBrowser, IRecoverableBrowser
    {
        ISetupBrowser? current;
        readonly Stopwatch cycle = new();
        double allocationMs, pageReadyMs, exchangeStartMs, exchangeEndMs;
        public int Exchanges { get; private set; }
        public bool NeedsRecovery => current == null || (current as IRecoverableBrowser)?.NeedsRecovery == true;
        public event Action? Failed;
        public void BeginCycle() { allocationMs = pageReadyMs = exchangeStartMs = exchangeEndMs = 0; cycle.Restart(); }
        public object Timings() => new { allocationMs, pageReadyMs, exchangeStartMs, exchangeEndMs, fullReadyMs = cycle.Elapsed.TotalMilliseconds };
        public async Task InitializeAsync(CancellationToken token) {
            current = local ? new Stage3SelfTest.FakeBrowser() : new SetupBrowser(profile, startupTiming: timing);
            if (current is IRecoverableBrowser recovery) recovery.Failed += () => Failed?.Invoke();
            await current.InitializeAsync(token); allocationMs = cycle.Elapsed.TotalMilliseconds;
        }
        public async Task RecreateAsync(CancellationToken token) { if (current != null) throw new InvalidOperationException("Release first."); await InitializeAsync(token); }
        public Task NavigateAsync(string url, CancellationToken token) => current!.NavigateAsync(url, token);
        public async Task<PageSnapshot> ReadAsync(CancellationToken token) {
            var page = await current!.ReadAsync(token);
            if (page.State == "signedIn" && pageReadyMs == 0) pageReadyMs = cycle.Elapsed.TotalMilliseconds;
            return page;
        }
        public void ShowSignIn() => throw new IOException("Finish sign-in manually in the main app before measuring.");
        public void HideSignIn() => current!.HideSignIn();
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) {
            if (request.Kind != "connection") throw new IOException("This probe permits connection checks only.");
            exchangeStartMs = cycle.Elapsed.TotalMilliseconds; Exchanges++;
            var receipt = await ((IServiceBrowser)current!).ExchangeAsync(request, checkpoint, token, progress, deadline);
            exchangeEndMs = cycle.Elapsed.TotalMilliseconds; return receipt;
        }
        public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token) => throw new IOException("Ordinary sends are forbidden in this probe.");
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => throw new IOException("Draft mutation is forbidden in this probe.");
        public ProcessMemory[] Processes() {
            if (current is not SetupBrowser live) return [];
            var rows = new List<ProcessMemory>();
            foreach (var info in live.BrowserControl.CoreWebView2.Environment.GetProcessInfos()) {
                try { using var p = Process.GetProcessById(info.ProcessId); rows.Add(new(info.ProcessId, info.Kind.ToString(), p.PrivateMemorySize64, p.WorkingSet64)); }
                catch (ArgumentException) { }
            }
            return rows.ToArray();
        }
        public async Task<double> ReleaseAsync(CancellationToken token) {
            var watch = Stopwatch.StartNew();
            var owned = new List<Process>();
            foreach (var row in Processes()) {
                try { var p = Process.GetProcessById(row.Pid); _ = p.Handle; owned.Add(p); }
                catch (ArgumentException) { }
            }
            try {
                current?.Dispose(); current = null;
                // Observe actual owned process handles. The local Runtime fixture exits
                // without delivering BrowserProcessExited to the extra environment wrapper.
                await Task.WhenAll(owned.Select(p => p.WaitForExitAsync(token))).WaitAsync(TimeSpan.FromSeconds(20), token);
            } finally { foreach (var p in owned) p.Dispose(); }
            return watch.Elapsed.TotalMilliseconds;
        }
        public void Dispose() { current?.Dispose(); current = null; }
    }
}

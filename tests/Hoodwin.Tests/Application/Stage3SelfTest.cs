using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Stage3SelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("stage 3: " + name, pass);
        var browser = new FakeBrowser();
        var source = new FakeProcesses();
        var userPath = Path.Combine(directory, "user.json");
        var conversation = new UserConversation(browser, userPath);
        var store = new SettingsStore(Path.Combine(directory, "overlay-settings.json"));
        store.Save(new() { ConversationId = Chat });
        var services = new ServiceCoordinator(browser, Path.Combine(directory, "overlay-services.json"));
        using var controller = ControllerFixture.Create(browser, store, services: services,
            games: new GameSessions(source, Path.Combine(directory, "overlay-games.json")), conversation: conversation);
        await controller.StartAsync();
        Check("initial readiness check has no handshake, game or ordinary history", browser.Services == 0 && controller.State == ConnectionState.Connected && !controller.GameReady && conversation.History.Count == 0);
        await controller.AttachAsync(source.Process);
        Check("explicit attachment verifies game context", controller.GameReady && browser.Services == 2);
        await controller.AttachAsync(source.Process);
        Check("explicit repeat attachment refreshes the game handshake", browser.Services == 3);
        Check("composer sends on Enter by default and on Ctrl+Enter when selected",
            ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None, false) &&
            !ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control, false) &&
            ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control, true) &&
            !ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None, true) &&
            !ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift, true) &&
            !ChatOverlay.ShouldSend(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift, false));
        Check("default hotkeys distinct and ESC disabled", controller.Settings.AttachHotkey != controller.Settings.ChatHotkey && !controller.Settings.SendEscapeToGame);
        controller.SetHotkeys(HotkeySpec.Parse("Ctrl+Shift+G"), HotkeySpec.Parse("Alt+F9"), false);
        Check("hotkey settings persist", store.Load().AttachHotkey == new HotkeySpec(6, (int)Keys.G));
        bool rejected = false;
        try { controller.SetHotkeys(new(3, 119), new(3, 119), false); } catch (InvalidDataException) { rejected = true; }
        Check("duplicate hotkeys rejected without replacing saved choices", rejected && store.Load().AttachHotkey == new HotkeySpec(6, (int)Keys.G));

        var window = new ChatOverlay(controller) { ShowActivated = false };
        var toast = new StatusToast();
        try {
            conversation.Draft = "A draft\nwith a second line";
            window.Show();
            Check("chat excludes Alt+Tab while retaining an interactive layered window", (Native.GetWindowLong(window.Handle, -20) & (0x80 | 0x40000 | 0x08000000 | 0x20 | 0x80000)) == (0x80 | 0x80000) && !window.ShowInTaskbar);
            window.Hide(); window.Show();
            Check("chat keeps task-switcher exclusion after hide and reopen", (Native.GetWindowLong(window.Handle, -20) & (0x80 | 0x40000)) == 0x80);
            Check("opening and closing preserves draft without a service exchange", conversation.Draft.Contains("second line") && browser.Services == 3);
            browser.Pause = true;
            var sending = controller.SendTextAsync("First question\nSecond line");
            Check("ordinary send streams under the shared operation gate", controller.Busy && browser.Sends == 1 && conversation.History.Single().Response == "First increment");
            window.Hide();
            await controller.SelectAsync("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            await controller.AttachAsync(source.Process with { Pid = 42 });
            await controller.SendTextAsync("No overlapping send");
            controller.SetOverlay(false);
            Check("overlay off during response retains transport and serializes changes", !controller.Settings.OverlayEnabled && controller.Settings.ConversationId == Chat && browser.Sends == 1 && controller.Busy);
            browser.Release.TrySetResult(true); await sending;
            Check("hidden chat receives completion and retains one ordinary turn", !window.IsVisible && conversation.History.Single().Complete && conversation.History.Single().Response.Contains("second increment") && conversation.Pending == null);
            controller.SetOverlay(true); window.Show();
            Check("reopening after response does not resend or expose service turns", browser.Services == 3 && browser.Sends == 1 && conversation.History.Count == 1);
            conversation.Draft = "Next question…";
            window.UpdateLayout(); Render(window, Path.Combine(directory, "stage3-chat.png"));
            toast.SetText("Hoodwin · handshake in progress…");
            var foreground = Native.GetForegroundWindow(); toast.Show(); toast.UpdateLayout();
            var styles = Native.GetWindowLong(toast.Handle, -20);
            Check("status toast is nonactivating and click-through", foreground == Native.GetForegroundWindow() && (styles & 0x08000020) == 0x08000020 && !toast.ShowActivated && !toast.IsHitTestVisible);
            Render(toast, Path.Combine(directory, "stage3-toast.png"));
            Check("WPF chat is frameless and background-only translucent", window.WindowStyle == System.Windows.WindowStyle.None && window.AllowsTransparency && window.Opacity == 1);
            rejected = false;
            try { AttachedWindow.Capture(window.Handle, new WindowsGameProcesses()); } catch (InvalidOperationException) { rejected = true; }
            Check("own application cannot be attached", rejected);
        } finally { window.Close(); toast.Close(); }

        browser.Pause = false; browser.Interrupt = true;
        await controller.SendTextAsync("Repeat me");
        Check("interrupted user send retains receipt and partial response", controller.State == ConnectionState.ServiceError && conversation.Pending?.MayHaveSent == true && conversation.History.Last().Response.Length > 0);
        int count = browser.Sends;
        int calls = browser.UserCalls;
        var interruptedId = conversation.Pending!.Id;
        browser.Interrupt = false;
        using (var restored = new UserConversation(browser, userPath)) {
            restored.Load();
            bool oldReadRejected = false;
            try { await restored.SendAsync(Chat, null, CancellationToken.None, new(Game: "fixture-game")); }
            catch (IOException) { oldReadRejected = true; }
            Check("restored uncertain request cannot start an old response reader", oldReadRejected && browser.UserCalls == calls && browser.Sends == count && restored.Pending?.Id == interruptedId && !restored.History.Single().Complete);
        }
        await controller.RefreshAsync();
        Check("controller reconnect retires the pending response locally and requires fresh attachment", controller.State == ConnectionState.Connected && controller.Games?.Current == null && !controller.CanSend && conversation.Pending == null && browser.UserCalls == calls && browser.Sends == count && browser.Services == 3 && controller.LastRecoveryRecord != null);
        await controller.AttachAsync(source.Process);
        await controller.SendTextAsync("Repeat me");
        Check("explicit send after fresh attachment gives repeated text a distinct turn", browser.Sends == count + 1 && conversation.History.Last().Id != interruptedId && conversation.History.Last().Complete && conversation.History.All(t => t.Id != interruptedId));
        Check("completed replies are not persisted to the recovery journal", File.ReadAllText(userPath) == "null");
        source.Alive = false; await controller.MonitorAsync();
        Check("target exit blocks fresh ordinary sends", !controller.CanSend && controller.Games?.Current == null);

        var startupBrowser = new FakeBrowser { Pause = true, PageReady = new() };
        var startupJournal = Path.Combine(directory, "startup-recovery.json");
        File.WriteAllText(startupJournal, System.Text.Json.JsonSerializer.Serialize(new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Earlier request", Chat, true, "existing-message", [])));
        using var startup = ControllerFixture.Create(startupBrowser, store,
            services: new ServiceCoordinator(startupBrowser, Path.Combine(directory, "startup-service.json")),
            conversation: new UserConversation(startupBrowser, startupJournal));
        var starting = startup.StartAsync();
        startupBrowser.Chats = [new(Chat, "Late sidebar entry")];
        var pageDeadline = Environment.TickCount64 + 5000;
        while (startupBrowser.Navigations == 0) {
            if (Environment.TickCount64 >= pageDeadline) throw new TimeoutException("Startup page fixture did not begin.");
            await Task.Delay(10);
        }
        Check("startup retires the old receipt before waiting for page readiness", startup.Busy && startup.Conversation?.Pending == null && startup.LastRecoveryRecord != null && startupBrowser.Services == 0 && startupBrowser.UserCalls == 0);
        startup.Cancel(); await starting;
        Check("Cancel releases startup readiness gate without reactivating the archived receipt", !startup.Busy && startup.State == ConnectionState.Error && startup.Conversation?.Pending == null && startupBrowser.UserCalls == 0);
        startupBrowser.PageReady.TrySetResult(true); startupBrowser.Pause = false; await startup.RefreshAsync();
        Check("Reconnect refreshes the selected page and sidebar without old response or handshake", startup.State == ConnectionState.Connected && startup.Chats.Count == 1 && startup.Conversation?.Pending == null && startupBrowser.Services == 0 && startupBrowser.UserCalls == 0);

        using var first = new OverlayHotkeys(); using var second = new OverlayHotkeys();
        var one = new HotkeySpec(7, (int)Keys.F23); var two = new HotkeySpec(7, (int)Keys.F24);
        var registration = first.Configure(true, one, two);
        Check("two native hotkeys register: " + (registration ?? "success"), registration == null);
        Check("native hotkey conflict is reported", second.Configure(true, one, two) != null);
        first.Configure(false, one, two);
        Check("Overlay Off unregisters both native hotkeys", second.Configure(true, one, two) == null);
    }
    static void Render(System.Windows.Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
    internal sealed class FakeProcesses : IGameProcesses
    {
        public GameProcess Process = new(100, 1, "fixture-game");
        public bool Alive = true;
        public GameProcess? Find(int pid) => Alive && pid == Process.Pid ? Process : null;
    }
    internal sealed class FakeBrowser : ISetupBrowser, IServiceBrowser, IUserBrowser
    {
        public ChatChoice[] Chats = [];
        public int Services, Sends, UserCalls, Navigations;
        public string? AgentName = "ChatGPT";
        public string? LastServiceText;
        public bool Pause, Interrupt;
        public bool FailPreparation, Uncertain;
        public ServiceRequest? LastRequest;
        public int Discards;
        public TaskCompletionSource<bool> Release = new();
        public TaskCompletionSource<bool>? UploadReady;
        public TaskCompletionSource<bool>? FirstReplyReady;
        public Action<ResponseContent>? LastProgress;
        public TaskCompletionSource<bool>? PageReady;
        string path = "/c/" + Chat;
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public async Task NavigateAsync(string url, CancellationToken token) { Navigations++; if (PageReady != null) await PageReady.Task.WaitAsync(token); path = new Uri(url).AbsolutePath; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot("signedIn", Chats, path));
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public void Dispose() { }
        public Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            Services++; LastServiceText = request.Text; checkpoint(request with { MayHaveSent = true, MessageId = "service" + Services });
            return Task.FromResult(new ServiceReceipt(request.ConversationId ?? Chat, "service" + Services, AgentName));
        }
        public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
        {
            UserCalls++;
            LastRequest = request;
            if (UploadReady != null) await UploadReady.Task.WaitAsync(token);
            if (FailPreparation) throw new IOException("Simulated upload failure before Send");
            if (!request.MayHaveSent) Sends++;
            if (Uncertain) { checkpoint(request with { MayHaveSent = true, BaselineIds = [] }); throw new IOException("Simulated uncertain submission"); }
            checkpoint(request with { MayHaveSent = true, MessageId = request.MessageId ?? "user" + Sends, BaselineIds = [] });
            LastProgress = progress;
            if (FirstReplyReady != null)
            {
                progress(new("", []) { Activity = new(AgentActivity.Thinking) });
                await FirstReplyReady.Task.WaitAsync(token);
            }
            progress("First increment");
            if (Interrupt) throw new IOException("Simulated interruption");
            if (Pause) await Release.Task.WaitAsync(token);
            progress("First increment\nThe second increment arrived while the chat was closed.");
            return new(Chat, request.MessageId ?? "user" + Sends);
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) { Discards++; return Task.CompletedTask; }
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Hoodwin.Tests;
using C = System.Windows.Controls;

internal static class GameSwitchChecks
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("game switch: " + name, pass);
        var area = Screen.PrimaryScreen!.WorkingArea;
        using var a = await GameWindow.OpenAsync("Fixture A", new(area.Left + 36, area.Top + 48, 490, 390));
        using var b = await GameWindow.OpenAsync("Fixture B", new(area.Left + 165, area.Top + 95, 565, 440));
        var processes = new GameWindows(a, b);
        var connection = new LifecycleSelfTest.FakeBrowser();
        var gameplay = new LifecycleSelfTest.FakeBrowser();
        var root = Path.Combine(directory, "game-switch");
        var settings = new SettingsStore(Path.Combine(root, "settings.json"));
        settings.Save(new() { ConversationId = Chat });
        using var feed = new UserConversation(gameplay, TestProfile.Create(root));
        var games = new GameSessions(processes, Path.Combine(root, "games.json"));
        using var controller = ControllerFixture.Create(connection, settings, services: new ServiceCoordinator(connection, Path.Combine(root, "service.json")),
            games: games, conversation: feed, gameplayBrowser: gameplay);
        var captures = new System.Collections.Concurrent.ConcurrentQueue<(nint Window, Rectangle Bounds)>();
        var captureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool holdA = false;
        var reports = new List<string>();
        using var owner = new OverlayController(controller, processes, reports.Add, (window, _) => {
            var bounds = Native.ClientBounds(window.Handle) ?? throw new IOException("Fixture client geometry unavailable.");
            captures.Enqueue((window.Handle, bounds));
            if (window.Handle == a.Handle && Volatile.Read(ref holdA)) {
                captureStarted.TrySetResult();
                releaseCapture.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            }
            using var image = new Bitmap(bounds.Width, bounds.Height);
            using (var graphics = Graphics.FromImage(image)) graphics.Clear(window.Handle == a.Handle ? Color.SteelBlue : Color.DarkOliveGreen);
            return new(ScreenshotEncoding.SelectionSource(image));
        }, Path.Combine(root, "capture.jsonl"));

        T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, Fields)!.GetValue(owner)!;
        object? Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, Fields)!.Invoke(owner, args);
        var chat = Field<ChatOverlay>("chat");
        var shield = Field<GameInputShield>("inputShield");
        var toast = Field<StatusToast>("toast");
        var response = Field<ResponseToast>("response");
        ScreenshotPreview Preview() => owner.ImageField<ScreenshotPreview>("preview");
        string ToastText() => string.Join(" ", MemorySelfTest.Visuals(toast).OfType<C.TextBlock>().Select(block => block.Text));
        bool AlreadyAttached() => toast.IsVisible && ToastText() == "Already attached";
        bool Attached(GameWindow window) => games.Current?.ProcessKey == window.Identity.Key &&
            Field<AttachedWindow?>("target")?.Handle == window.Handle && !Field<bool>("attaching") && controller.GameReady;
        bool PanelsClosed() => !chat.IsVisible && !Preview().IsVisible && !shield.IsVisible && !response.IsVisible && Field<object?>("suspended") == null;
        async Task AttachAsync(GameWindow window, Keys key)
        {
            await FocusAsync(window.Handle);
            Hotkey(window.Handle, key);
            await UntilAsync(() => Attached(window), $"Attach to {window.Identity.Executable}; reports: {string.Join(", ", reports)}");
        }
        async Task OpenChatAsync(GameWindow window)
        {
            await FocusAsync(window.Handle);
            Hotkey(window.Handle, Keys.C);
            await UntilAsync(() => chat.IsVisible && Native.GetForegroundWindow() == chat.Handle, $"chat on {window.Identity.Executable}");
        }
        async Task<ScreenshotDraft> CaptureAsync(GameWindow window)
        {
            await FocusAsync(window.Handle);
            Hotkey(window.Handle, Keys.S);
            await UntilAsync(() => Preview().IsVisible && owner.ImageField<ScreenshotDraft?>("screenshot") != null, $"capture on {window.Identity.Executable}");
            return owner.ImageField<ScreenshotDraft>("screenshot");
        }

        await controller.StartAsync();
        await AttachAsync(b, Keys.H);
        string freshNotice = ToastText();
        Check("a fresh attachment uses B's usual confirmation", toast.IsVisible && freshNotice.Contains(b.Identity.Executable));
        await OpenChatAsync(b);
        var freshChat = Native.WindowBounds(chat.Handle);
        var freshCapture = await CaptureAsync(b);
        var freshFrame = Native.WindowBounds(Preview().Handle);
        var freshBytes = freshCapture.Image.Bytes;
        Check("fresh full capture uses B's client bounds", freshCapture.Target.Handle == b.Handle &&
            captures.Last() == (b.Handle, Native.ClientBounds(b.Handle)!.Value));
        owner.ImageCommand("CancelDraft");
        await UntilAsync(() => !toast.IsVisible && PanelsClosed(), "all B overlays closed");
        await AttachAsync(a, Keys.H);
        Check("the regular Attach shortcut switches with every overlay closed", Attached(a) && b.Alive && PanelsClosed());

        await OpenChatAsync(a);
        var sessionA = games.Current;
        var targetA = Field<AttachedWindow>("target");
        feed.Draft = "Unsent shared text";
        using var draftPixels = new Bitmap(12, 12);
        Check("A has an unsent image and shared text", chat.AttachScreenshot(ScreenshotEncoding.Encode(draftPixels, "fixture"), Chat, sessionA!.ContextKey));
        await FocusAsync(b.Handle);
        await UntilAsync(() => !shield.IsVisible, "A's shield yields to B");
        Check("foreground alone leaves the original attachment in place", ReferenceEquals(games.Current, sessionA) && chat.IsVisible && !shield.IsVisible);
        await FocusAsync(a.Handle);
        await UntilAsync(() => shield.IsVisible, "A's shield returns on focus");
        Check("returning by focus keeps A's open chat and text", ReferenceEquals(Field<AttachedWindow>("target"), targetA) && chat.IsVisible && feed.Draft == "Unsent shared text");
        int releasesBeforeRepeat = gameplay.Releases;
        Hotkey(a.Handle, Keys.H);
        await UntilAsync(AlreadyAttached, "already attached notice from the idle game");
        Check("repeating the default Attach keeps the idle game session and its draft and chat", ReferenceEquals(games.Current, sessionA) &&
            ReferenceEquals(Field<AttachedWindow>("target"), targetA) && chat.IsVisible && feed.Draft == "Unsent shared text" &&
            typeof(ChatOverlay).GetField("attachment", Fields)!.GetValue(chat) != null && gameplay.Releases == releasesBeforeRepeat);

        var reassigned = new HotkeySpec(1, (int)Keys.F21);
        controller.SetHotkeys(reassigned, controller.Settings.ChatHotkey, controller.Settings.SendEscapeToGame);
        await FocusAsync(b.Handle);
        Hotkey(b.Handle, Keys.H);
        await Task.Delay(180);
        Check("the former shortcut leaves A attached after reassignment", Attached(a) && settings.Load().AttachHotkey == reassigned);

        Call("Notify", TestProgram.OverlayNotice("Old notice from fixture A"), 30);
        var releaseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gameplay.OnRelease = () => { releaseStarted.TrySetResult(); return allowRelease.Task; };
        try {
            Hotkey(b.Handle, Keys.F21);
            await releaseStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check("one reassigned hotkey removes A's session and UI before B opens", games.Current == null && Field<AttachedWindow?>("target") == null &&
                PanelsClosed() && !toast.IsVisible && Field<DateTime>("toastUntil") == default &&
                typeof(ChatOverlay).GetField("attachment", Fields)!.GetValue(chat) == null && Native.GetForegroundWindow() == b.Handle);
        } finally { gameplay.OnRelease = null; allowRelease.TrySetResult(); }
        await UntilAsync(() => Attached(b), "B attached after A is released");
        Check("one reassigned press produces the fresh B notice and no provider exchange", freshNotice == ToastText() && toast.IsVisible &&
            a.Alive && connection.Requests.Count == 1 && gameplay.User.UserCalls == 0);
        await FocusAsync(a.Handle);
        Hotkey(a.Handle, Keys.C);
        Hotkey(a.Handle, Keys.S);
        Hotkey(a.Handle, Keys.T);
        await Task.Delay(180);
        Check("A no longer hosts chat or responds to its capture shortcuts", Attached(b) && PanelsClosed() && captures.Count == 1);
        await OpenChatAsync(b);
        Check("B's chat matches a fresh attachment and keeps the shared draft", Native.WindowBounds(chat.Handle) == freshChat && feed.Draft == "Unsent shared text");
        var switchedCapture = await CaptureAsync(b);
        Check("B's full capture and preview match a fresh attachment", switchedCapture.Target.Handle == b.Handle &&
            Native.WindowBounds(Preview().Handle) == freshFrame && switchedCapture.Image.Bytes.SequenceEqual(freshBytes));

        await AttachAsync(a, Keys.F21);
        Check("reattaching to live A clears B's preview and creates a new attachment", switchedCapture.Source == null && PanelsClosed() &&
            !ReferenceEquals(Field<AttachedWindow>("target"), targetA) && ToastText().Contains(a.Identity.Executable));
        Volatile.Write(ref holdA, true);
        var oldCaptureFinished = (Task)Call("OpenCaptureAsync", a.Handle, false)!;
        await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var oldCapture = owner.ImageField<CaptureOperation>("activeCapture");
        try {
            await AttachAsync(b, Keys.F21);
            Check("switching cancels an A capture that is still acquiring pixels", oldCapture.Canceled && owner.ImageField<CaptureOperation?>("activeCapture") == null && PanelsClosed());
            Hotkey(b.Handle, Keys.T);
            await UntilAsync(() => owner.ImageField<CaptureOperation?>("activeCapture")?.Selector != null, "B's native region selector");
            var newCapture = owner.ImageField<CaptureOperation>("activeCapture");
            var selector = newCapture.Selector!;
            releaseCapture.TrySetResult();
            await oldCaptureFinished.WaitAsync(TimeSpan.FromSeconds(5));
            Check("late A capture leaves B's region selector and operation in place", ReferenceEquals(owner.ImageField<CaptureOperation>("activeCapture"), newCapture) &&
                selector.IsVisible && selector.CaptureBounds == Native.ClientBounds(b.Handle) && captures.Last().Window == b.Handle);
            selector.Cancel();
            await UntilAsync(() => owner.ImageField<CaptureOperation?>("activeCapture") == null, "B's region selector closes");
        } finally { releaseCapture.TrySetResult(); }

        await AttachAsync(a, Keys.F21);
        gameplay.User.Pause = true;
        int releasesBeforeReply = gameplay.Releases;
        var receiving = controller.SendTextAsync("A's streaming turn");
        try {
            await UntilAsync(() => response.IsVisible && feed.Pending?.MessageId != null, "A's streaming popup");
            var pending = feed.Pending!;
            Check("A has an acknowledged reply still streaming into its popup", !receiving.IsCompleted &&
                feed.History.Last().Origin?.Game == a.Identity.Executable);
            var popupSession = games.Current;
            Hotkey(a.Handle, Keys.F21);
            await UntilAsync(AlreadyAttached, "already attached notice during the popup stream");
            Check("repeating the mapped Attach during a popup stream keeps the popup and receipt", ReferenceEquals(games.Current, popupSession) &&
                response.IsVisible && !receiving.IsCompleted && feed.Pending?.Id == pending.Id && gameplay.Releases == releasesBeforeReply);

            await AttachAsync(b, Keys.F21);
            Check("one Attach switches during streaming and closes A's popup without releasing the receipt", PanelsClosed() &&
                toast.IsVisible && ToastText() == freshNotice && !receiving.IsCompleted && feed.Pending?.Id == pending.Id &&
                gameplay.Releases == releasesBeforeReply && !controller.CanSend);
            await FocusAsync(a.Handle);
            Check("returning focus to A does not restore its popup", Attached(b) && !response.IsVisible);

            await AttachAsync(a, Keys.F21);
            await OpenChatAsync(a);
            gameplay.User.LastProgress!("First increment while the chat is open in A");
            await UntilAsync(() => chat.IsVisible && feed.History.Last().Response.EndsWith("the chat is open in A"), "reply streaming with A's chat open");
            var chatSession = games.Current;
            Hotkey(chat.Handle, Keys.F21);
            await UntilAsync(AlreadyAttached, "already attached notice from the streaming chat");
            Check("repeating Attach from the focused streaming chat keeps it open and preserves ownership", ReferenceEquals(games.Current, chatSession) &&
                chat.IsVisible && Native.GetForegroundWindow() == chat.Handle && !receiving.IsCompleted && feed.Pending?.Id == pending.Id &&
                gameplay.Releases == releasesBeforeReply);
            await AttachAsync(b, Keys.F21);
            Check("one Attach switches during streaming with A's chat open and keeps focus in B", PanelsClosed() &&
                Native.GetForegroundWindow() == b.Handle && !receiving.IsCompleted && feed.Pending?.Id == pending.Id &&
                gameplay.Releases == releasesBeforeReply);

            gameplay.User.LastProgress!("First increment with a late update from A");
            await UntilAsync(() => feed.History.Last().Response.EndsWith("late update from A"), "late reply text in the shared history");
            var captureWhileReceiving = await CaptureAsync(b);
            Check("B can capture while late reply text stays in the feed without opening a popup", !receiving.IsCompleted &&
                captureWhileReceiving.Target.Handle == b.Handle && !response.IsVisible);
            owner.ImageCommand("CancelDraft");

            gameplay.User.Release.TrySetResult(true);
            await receiving.WaitAsync(TimeSpan.FromSeconds(5));
            Check("the original reply completes once with A's origin and no popup in B", feed.Pending == null &&
                feed.History.Last() is { Complete: true, Failure: null } completed && completed.Id == pending.Id &&
                completed.Origin?.Game == a.Identity.Executable && !response.IsVisible && controller.CanSend && gameplay.User.UserCalls == 1);
        } finally {
            gameplay.User.Pause = false;
            gameplay.User.Release.TrySetResult(true);
        }

        await controller.SendTextAsync("B's own turn");
        Check("the next explicit send uses B's origin and shows its normal popup", response.IsVisible && gameplay.User.UserCalls == 2 &&
            feed.History.Last().Origin?.Game == b.Identity.Executable && gameplay.User.LastRequest?.SubmittedText.StartsWith($"[Hoodwin | game={b.Identity.Executable}]") == true);

        a.Close();
        await controller.MonitorAsync();
        Check("closing A leaves B attached and usable", Attached(b) && !a.Alive && controller.CanSend);
        await OpenChatAsync(b);
        Call("OnHotkey", OverlayHotkeys.AttachId, Native.GetDesktopWindow());
        Check("an ineligible foreground window leaves B attached", Attached(b) && chat.IsVisible && gameplay.User.UserCalls == 2);

        using var candidate = await GameWindow.OpenAsync("Closing fixture", new(area.Left + 36, area.Top + 48, 490, 390));
        processes.Add(candidate);
        await FocusAsync(candidate.Handle);
        releaseStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        allowRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        gameplay.OnRelease = () => { releaseStarted.TrySetResult(); return allowRelease.Task; };
        try {
            Hotkey(candidate.Handle, Keys.F21);
            await releaseStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            candidate.Close();
        } finally { gameplay.OnRelease = null; allowRelease.TrySetResult(); }
        await UntilAsync(() => !Field<bool>("attaching"), "failed switch finishes");
        Check("a target that closes during teardown leaves no phantom attachment", games.Current == null &&
            Field<AttachedWindow?>("target") == null && PanelsClosed() && !toast.IsVisible && reports.Last().StartsWith("Attachment failed:"));
        await AttachAsync(b, Keys.F21);
        Check("a fresh retry after target loss shows the normal confirmation", toast.IsVisible && ToastText() == freshNotice && connection.Requests.Count == 1);
    }

    static async Task UntilAsync(Func<bool> ready, string condition)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready()) {
            if (Environment.TickCount64 >= deadline) throw new IOException("Missing " + condition + ".");
            await Task.Delay(15);
        }
    }

    static Task FocusAsync(nint window) => FixtureForeground.ActivateExternalAsync(window);

    static void Hotkey(nint fixture, Keys key)
    {
        if (Native.GetForegroundWindow() != fixture || Native.HotkeyModifiersDown() || GetAsyncKeyState((int)key) < 0)
            throw new IOException("The test window must have foreground with released shortcut keys.");
        const uint keyUp = 2;
        keybd_event((byte)Keys.Menu, 0, 0, 0);
        try {
            keybd_event((byte)key, 0, 0, 0);
            keybd_event((byte)key, 0, keyUp, 0);
        } finally { keybd_event((byte)Keys.Menu, 0, keyUp, 0); }
    }

    sealed class GameWindows(params GameWindow[] initialWindows) : IGameProcesses
    {
        readonly List<GameWindow> windows = [.. initialWindows];
        internal void Add(GameWindow window) => windows.Add(window);
        public GameProcess? Find(int pid) => windows.FirstOrDefault(window => window.Identity.Pid == pid && window.Alive)?.Identity;
    }

    sealed class GameWindow(Process process, nint handle, GameProcess identity) : IDisposable
    {
        internal nint Handle => handle;
        internal GameProcess Identity => identity;
        internal bool Alive => !process.HasExited;

        internal static async Task<GameWindow> OpenAsync(string name, Rectangle outer)
        {
            var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"), "attachment-window") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            }) ?? throw new IOException("Could not start fixture window.");
            try {
                var handle = (nint)long.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!);
                if (Native.ProcessId(handle) != process.Id || !Native.SetWindowPos(handle, 0, outer.X, outer.Y, outer.Width, outer.Height, Native.NoActivate | Native.NoZOrder))
                    throw new IOException("Could not place fixture window.");
                return new(process, handle, new(process.Id, process.StartTime.ToUniversalTime().Ticks, name));
            } catch {
                Stop(process);
                process.Dispose();
                throw;
            }
        }

        internal void Close() => Stop(process);
        public void Dispose() { Close(); process.Dispose(); }

        static void Stop(Process process)
        {
            if (process.HasExited) return;
            process.CloseMainWindow();
            if (!process.WaitForExit(2000)) { process.Kill(); process.WaitForExit(2000); }
        }
    }
}

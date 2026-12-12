using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using C = System.Windows.Controls;
using W = System.Windows;
using I = System.Windows.Input;
using M = System.Windows.Media;
using System.Windows.Media.Imaging;

// Synthetic captures and fake transport. The opt-in native probe samples only its solid fixture backdrop.
internal static class ScreenshotAttachmentSelfTest
{
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        if (Environment.GetCommandLineArgs().Contains("--native-preview")) { await RunNativeAsync(directory, check); return; }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        void Check(string name, bool pass) => check("preview: " + name, pass);
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "preview-fixture") };
        var store = new SettingsStore(Path.Combine(directory, "preview-settings.json")); store.Save(new() { NewChatPending = true });
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "preview-user")));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "preview-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "preview-game.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        const Keys FullShortcut = Keys.F20, RegionShortcut = Keys.F23;
        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false,
            screenshot: new(HotkeySpec.Alt, (int)FullShortcut), region: new(HotkeySpec.Alt, (int)RegionShortcut));
        using var game = new Form { Text = "Hoodwin synthetic preview fixture", ClientSize = new(800, 600) };
        using var fullscreen = new Form { Text = "Hoodwin synthetic fullscreen game", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Bounds = Screen.PrimaryScreen!.Bounds, TopMost = true };
        int captureCount = 0;
        var captureLog = Path.Combine(directory, "preview-capture.jsonl");
        using var owner = new OverlayController(controller, processes, _ => { }, (window, _) => {
            Interlocked.Increment(ref captureCount);
            using var pixels = new Bitmap(Native.ClientBounds(window.Handle)!.Value.Width, Native.ClientBounds(window.Handle)!.Value.Height);
            using (var g = Graphics.FromImage(pixels)) g.Clear(Color.CornflowerBlue);
            return new ScreenshotSource(ScreenshotEncoding.SelectionSource(pixels));
        }, captureLog);
        T? Field<T>(object value, string name) => (T?)value.GetType().GetField(name, flags)!.GetValue(value);
        void Set(object value, string name, object? field) => value.GetType().GetField(name, flags)!.SetValue(value, field);
        object? Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, flags)!.Invoke(owner, args);
        var preview = owner.ImageField<ScreenshotPreview>("preview")!;
        var chat = Field<ChatOverlay>(owner, "chat")!;
        var composer = Field<ComposerText>(chat, "composer")!;
        var attach = Field<C.Button>(preview, "attach")!;
        var cancel = Field<C.Button>(preview, "cancel")!;
        void CurrentPreview() {
            preview = owner.ImageField<ScreenshotPreview>("preview")!;
            attach = Field<C.Button>(preview, "attach")!; cancel = Field<C.Button>(preview, "cancel")!;
        }
        static async Task SystemCloseAsync(W.Window window)
        {
            const uint systemCommand = 0x0112;
            const int closeCommand = 0xf060;
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            await FixtureForeground.ActivateExternalAsync(handle);
            SendMessage(handle, systemCommand, closeCommand, IntPtr.Zero);
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        await FixtureForeground.ShowAndActivateAsync(game);
        var target = new AttachedWindow(game.Handle, processes.Process); Set(owner, "target", target);
        bool PreviewUsesClientFrame(Form targetWindow) => Native.ClientBounds(targetWindow.Handle) is { } client &&
            ScreenshotPreview.Frame(client) is { } frame && Native.WindowBounds(preview.Handle) == frame;
        async Task CheckTracking(string mode)
        {
            var timer = Field<System.Windows.Forms.Timer>(owner, "timer")!;
            var shield = Field<GameInputShield>(owner, "inputShield")!;
            var original = game.Bounds;
            var originalPreview = Native.WindowBounds(preview.Handle);
            var foreground = Native.GetForegroundWindow();
            timer.Stop();
            try {
                game.SetBounds(original.Left + 31, original.Top + 24, original.Width - 56, original.Height - 38);
                bool Followed() => preview.IsVisible && PreviewUsesClientFrame(game) &&
                    shield.IsVisible && Native.WindowBounds(shield.Handle) == Native.ClientBounds(game.Handle);
                for (int attempt = 0; attempt < 50 && !Followed(); attempt++) await Task.Delay(10);
                Check(mode + " and input shield follow a move and resize without polling",
                    Followed() && Native.WindowBounds(preview.Handle) != originalPreview && Native.GetForegroundWindow() == foreground);
            } finally { game.Bounds = original; timer.Start(); }
        }
        controller.SetOverlay(true);
        var response = Field<ResponseToast>(owner, "response")!;
        var hotkeyWindow = Field<OverlayHotkeys>(owner, "hotkeys")!.Handle;
        void CaptureHotkey(bool region) => SendMessage(hotkeyWindow, 0x0312,
            region ? OverlayHotkeys.RegionId : OverlayHotkeys.ScreenshotId, IntPtr.Zero);
        conversation.Buffer.Add(new("capture-fixture", chatId, "Earlier question") { Complete = true, Response = "Saved reply" });
        await conversation.BeginSessionAsync();
        composer.Text = "Keep this capture draft";
        foreach (var (region, openChat, showPopup) in new[] { (false, true, false), (true, true, true), (false, false, true), (true, false, true) }) {
            if (openChat) Call("OpenChat");
            else {
                await FixtureForeground.ShowAndActivateAsync(fullscreen);
                Set(owner, "target", new AttachedWindow(fullscreen.Handle, processes.Process));
            }
            var captureWindow = openChat ? game : fullscreen;
            var center = new Point(fullscreen.Left + fullscreen.Width / 2, fullscreen.Top + fullscreen.Height / 2);
            if (showPopup) response.Show();
            var origin = Native.GetForegroundWindow();
            int before = captureCount;
            if (openChat) CaptureHotkey(region);
            else FixtureForeground.AltShortcutFrom(fullscreen, region ? RegionShortcut : FullShortcut);
            if (region) {
                for (int i = 0; i < 200 && owner.ImageField<CaptureOperation>("activeCapture")?.Selector == null; i++) await Task.Delay(10);
                var selector = owner.ImageField<CaptureOperation>("activeCapture")?.Selector ?? throw new IOException("Region hotkey did not open selection.");
                if (!openChat)
                    Check("fullscreen region selector receives input above the game", WindowFromPoint(center) == selector.Handle);
                Field<RegionDrag>(selector, "drag")!.Begin(new(20, 20)); selector.EndDrag(new(120, 100));
            }
            for (int i = 0; i < 200 && !preview.IsVisible; i++) await Task.Delay(10);
            string scenario = $"{(region ? "region" : "full")} capture from {(openChat ? "focused chat" : "game")}{(showPopup ? " with popup" : "")}";
            Check(scenario + " opens preview on the first hotkey",
                origin == (openChat ? chat.Handle : fullscreen.Handle) && captureCount == before + 1 && preview.IsVisible &&
                !chat.IsVisible && !response.IsVisible && composer.Text == "Keep this capture draft" && browser.Sends == 0);
            Check(scenario + " centers preview over the visible game client", PreviewUsesClientFrame(captureWindow));
            if (!openChat) {
                // A borderless game can reassert its topmost position without taking keyboard focus.
                Native.SetWindowPos(fullscreen.Handle, Native.Topmost, 0, 0, 0, 0, Native.NoMove | Native.NoSize | Native.NoActivate);
                bool PreviewExposed() => WindowFromPoint(center) == preview.Handle && Native.GetForegroundWindow() == preview.Handle;
                for (int i = 0; i < 150 && !PreviewExposed(); i++) await Task.Delay(10);
                Check(scenario + $" exposes the focused preview above a topmost fullscreen game (hit={WindowFromPoint(center)}, " +
                    $"foreground={Native.GetForegroundWindow()}, preview={preview.Handle}, game={fullscreen.Handle})", PreviewExposed());
            }
            var phases = File.ReadLines(captureLog).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToList();
            var hiding = phases.Last(p => p.GetProperty("phase").GetString() == "before-hide").GetProperty("ownWindows").EnumerateArray().ToArray();
            var hidden = phases.Last(p => p.GetProperty("phase").GetString() == "after-hide");
            Check(scenario + " hides its overlays before reading the foreground target",
                hiding.Single(w => w.GetProperty("role").GetString() == "chat").GetProperty("wpfVisible").GetBoolean() == openChat &&
                hiding.Single(w => w.GetProperty("role").GetString() == "response").GetProperty("wpfVisible").GetBoolean() == showPopup &&
                hidden.GetProperty("foreground").GetProperty("handle").GetString() == hidden.GetProperty("target").GetProperty("handle").GetString() &&
                hidden.GetProperty("ownWindows").EnumerateArray().All(w => !w.GetProperty("native").GetProperty("visible").GetBoolean()));
            if (before == 0) await CheckTracking("capture preview");
            bool escapeSent = Native.SendEscape(preview.Handle);
            for (int i = 0; i < 50 && preview.IsVisible; i++) await Task.Delay(10);
            Check(scenario + " closes with one native Escape",
                escapeSent && !preview.IsVisible && owner.ImageField<ScreenshotDraft>("screenshot") == null &&
                Native.GetForegroundWindow() == captureWindow.Handle && browser.Sends == 0);
        }
        fullscreen.Hide();
        Set(owner, "target", target);
        await FixtureForeground.ShowAndActivateAsync(game);
        using (var switchedTo = new Form { Text = "Synthetic focus switch" }) {
            Call("OpenChat"); int before = captureCount;
            CaptureHotkey(region: false);
            switchedTo.Show(); switchedTo.Activate(); Native.SetForegroundWindow(switchedTo.Handle);
            for (int i = 0; i < 200 && owner.ImageField<CaptureOperation>("activeCapture") != null; i++) await Task.Delay(10);
            Check("switching away during the capture handoff keeps the other window focused and skips the frame",
                Native.GetForegroundWindow() == switchedTo.Handle && captureCount == before && !preview.IsVisible && owner.ImageField<ScreenshotDraft>("screenshot") == null);
        }
        if (Environment.GetCommandLineArgs().Contains("--capture-hotkeys-only")) return;
        await conversation.ClearSavedHistoryAsync();
        Check("attachment after new-chat verification uses the assigned conversation",
            controller.InteractionChat == chatId && controller.HistoryChat == chatId);
        var source = new ScreenshotSource(HdrSelfTest.Fixture(i => i < 8000 ? new(.05f, .1f, .2f) : new System.Numerics.Vector3(6)));
        ScreenshotDraft Open(ScreenshotSource? input = null) {
            input ??= source;
            owner.CloseChat(); Native.SetForegroundWindow(game.Handle);
            bool correction = controller.Settings.HdrCorrectionEnabled;
            var draft = new ScreenshotDraft(input.Render(correction), controller.InteractionChat!, target, input, correction);
            owner.SetImageField("screenshot", draft); preview.SetDraft(draft); preview.Show(); Native.SetForegroundWindow(preview.Handle); preview.FocusActions(); Call("TrackVisibility"); preview.UpdateLayout();
            return draft;
        }
        bool Released(ScreenshotDraft draft) => draft.Source == null && Field<ImageSelection>(draft, "image") == null &&
            owner.ImageField<ScreenshotDraft>("screenshot") == null && Field<ScreenshotDraft>(preview, "draft") == null && Field<C.Image>(preview, "image")!.Source == null;
        async Task<ScreenshotDraft> Capture(bool region) {
            owner.CloseChat(); Native.SetForegroundWindow(game.Handle);
            var operation = (Task)Call("OpenCaptureAsync", game.Handle, region)!;
            var capture = owner.ImageField<CaptureOperation>("activeCapture")!;
            if (region) {
                for (int i = 0; i < 40 && capture.Selector == null && !operation.IsCompleted; i++) await Task.Delay(25);
                var selector = capture.Selector ?? throw new IOException("Busy region capture did not open.");
                Field<RegionDrag>(selector, "drag")!.Begin(new(20, 20)); selector.EndDrag(new(120, 100));
            }
            await operation;
            return owner.ImageField<ScreenshotDraft>("screenshot") ?? throw new IOException($"Busy capture did not open preview (cancelled={capture.Canceled}, target={Field<AttachedWindow>(owner, "target") == target}, history={controller.HistoryChat == chatId}, enabled={controller.Settings.OverlayEnabled}, disposed={Field<bool>(owner, "disposed")}).");
        }
        composer.Text = "Keep text\nSecond line";
        using var oldPixels = new Bitmap(16, 12); using (var g = Graphics.FromImage(oldPixels)) g.Clear(Color.Orange);
        var oldImage = ScreenshotEncoding.Encode(oldPixels, "fixture");
        // Check ownership independently of the OS foreground grant used by the double-click scenario below.
        var assignedImage = new ResponseImage("sent", "ready", oldImage.Bytes);
        var assignedTurn = new ChatTurn("assigned-history-row", chatId, "") { Complete = true, SentImage = assignedImage };
        conversation.Buffer.Add(assignedTurn);
        var viewType = owner.ImageSession().GetType().GetNestedType("HistoryView", BindingFlags.NonPublic)!;
        bool OwnsSelectedRow(string localChat)
        {
            var view = Activator.CreateInstance(viewType, assignedTurn, assignedImage, target,
                controller.Games!.Current!.ContextKey, localChat)!;
            return (bool)owner.ImageCommand("OwnsHistoryView", view)!;
        }
        Check("viewer accepts the assigned history row in its original attachment only",
            OwnsSelectedRow(controller.InteractionChat!) && !OwnsSelectedRow("expired-attachment-scope"));
        assignedTurn.BindToChat("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "Previous agent");
        Check("an image from a different chat belongs to the feed in the current attachment",
            OwnsSelectedRow(controller.InteractionChat!) && !OwnsSelectedRow("expired-attachment-scope"));
        await conversation.Buffer.RemoveAsync(assignedTurn);
        chat.AttachScreenshot(oldImage, controller.InteractionChat!, controller.Games!.Current!.ContextKey);
        var draft = Open();
        Check($"synthetic target and preview own focus (visible={preview.IsVisible}, foreground={Native.GetForegroundWindow() == preview.Handle}, enabled={attach.IsEnabled}, scope={draft.Matches(controller.InteractionChat, target)}, session={controller.Games.Current?.ProcessKey == target.Process.Key}, valid={target.Valid(processes)}, targetVisible={Native.IsWindowVisible(game.Handle)}, iconic={Native.IsIconic(game.Handle)}, enabledOverlay={controller.Settings.OverlayEnabled}, fgPid={Native.ProcessId(Native.GetForegroundWindow())}, self={Environment.ProcessId})", preview.IsVisible && Native.GetForegroundWindow() == preview.Handle && attach.IsEnabled);
        var small = new ScreenshotPreview { Width = 560, Height = 420, ShowActivated = false };
        try {
            foreach (var window in new[] { preview, small }) {
                window.SetDraft(draft); window.Present(true, ""); window.SetCorrection(false, false); window.Show(); window.UpdateLayout();
                var a = Field<C.Button>(window, "attach")!; var c = Field<C.Button>(window, "cancel")!;
                var toggle = Field<C.CheckBox>(window, "correction")!; var info = Field<C.TextBlock>(window, "status")!;
                var picture = Field<C.Image>(window, "image")!;
                W.Rect Bounds(W.FrameworkElement e) => new(e.TranslatePoint(new(), window), e.RenderSize);
                var ab = Bounds(a); var cb = Bounds(c); var tb = Bounds(toggle); var ib = Bounds(info); var pb = Bounds(picture);
                Check("layout at " + window.Width + " DIP has one Cancel, centered Attach and metadata below image",
                    !MemorySelfTest.Visuals(window).OfType<C.TextBox>().Any() && MemorySelfTest.Visuals(window).OfType<C.Button>().Count(button => button.IsVisible) == 2 &&
                    cb.Right > window.ActualWidth / 2 && cb.Bottom < pb.Top && tb.Left < ib.Left && tb.Top >= pb.Bottom && ib.Bottom <= ab.Top &&
                    Math.Abs(ab.Left + ab.Width / 2 - window.ActualWidth / 2) < 1 && ab.Bottom < window.ActualHeight && info.Text.Contains("MiB"));
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, "preview-" + window.Width + ".png")); encoder.Save(file);
            }
        } finally { small.Close(); }
        Native.SetForegroundWindow(preview.Handle); preview.FocusActions(); Call("TrackVisibility");
        int sends = browser.Sends, turns = conversation.History.Count;
        preview.HandleKey(I.Key.Enter, I.ModifierKeys.Control); preview.HandleKey(I.Key.Enter, I.ModifierKeys.Shift); preview.HandleKey(I.Key.Enter, I.ModifierKeys.None, repeat: true);
        Check("modified and repeated Enter leave preview and transport untouched", preview.IsVisible && browser.Sends == sends && Field<ImageSelection>(chat, "attachment") == oldImage);
        controller.SetHdrCorrection(true);
        for (int i = 0; i < 200 && owner.ImageField<bool>("correcting"); i++) await Task.Delay(10);
        var selected = draft.Image;
        // A paste started earlier must not replace a newer explicit screenshot attachment.
        var pasted = new W.DataObject();
        using var pasteBytes = new MemoryStream(oldImage.Bytes, false);
        pasted.SetData("PNG", pasteBytes, false);
        composer.RaiseEvent(new W.DataObjectPastingEventArgs(pasted, false, "PNG"));
        var paste = chat.PasteOperation;
        bool handledAtTransfer = false;
        var key = new I.KeyEventArgs(I.Keyboard.PrimaryDevice, W.PresentationSource.FromVisual(preview), 0, I.Key.Enter) { RoutedEvent = I.Keyboard.PreviewKeyDownEvent };
        preview.AttachRequested += fromEnter => handledAtTransfer = fromEnter && key.Handled;
        preview.RaiseEvent(key);
        await paste;
        Check("Enter transfers exact corrected encoding, replaces image and preserves text without sending", handledAtTransfer && key.Handled && !preview.IsVisible && chat.IsVisible &&
            Field<ImageSelection>(chat, "attachment") == selected && selected.Bytes.SequenceEqual(source.Render(true).Bytes) && composer.Text == "Keep text\nSecond line" &&
            browser.Sends == sends && conversation.History.Count == turns && conversation.Pending == null && !controller.HasQueuedMessage && Released(draft));
        composer.RaiseEvent(new I.KeyEventArgs(I.Keyboard.PrimaryDevice, W.PresentationSource.FromVisual(chat), 0, I.Key.Enter) { RoutedEvent = I.Keyboard.PreviewKeyUpEvent });
        using var sdrPixels = new Bitmap(80, 60); using (var g = Graphics.FromImage(sdrPixels)) g.Clear(Color.CornflowerBlue);
        var regionSource = new ScreenshotSource(ScreenshotEncoding.SelectionSource(sdrPixels)).Crop(new(5, 7, 30, 20));
        draft = Open(regionSource); var regionImage = draft.Image;
        attach.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
        Check("button transfers encoded SDR crop with text and releases preview resources", Field<ImageSelection>(chat, "attachment") == regionImage && regionImage.Bytes.SequenceEqual(regionSource.Render(false).Bytes) && composer.Text.Contains("Second line") && Released(draft));
        draft = Open(); controller.SetHdrCorrection(false);
        bool wasCorrecting = owner.ImageField<bool>("correcting");
        cancel.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 200 && owner.ImageField<bool>("correcting"); i++) await Task.Delay(10);
        Check("Cancel invalidates pending HDR work and releases capture while preserving previous draft", wasCorrecting && Released(draft) && !preview.IsVisible && Field<ImageSelection>(chat, "attachment") == regionImage && composer.Text.Contains("Second line") && browser.Sends == sends);
        draft = Open(); Call("HidePreview"); controller.SetOverlay(false); controller.SetOverlay(true);
        Check("temporary hiding keeps the retained source and encoded image", owner.ImageField<ScreenshotDraft>("screenshot") == draft && draft.Source == source && !preview.IsVisible);
        preview.Show(); Native.SetForegroundWindow(preview.Handle); Call("TrackVisibility"); preview.HandleKey(I.Key.Escape, I.ModifierKeys.None, repeat: true);
        Check("an Escape marked as repeated still cancels without changing the chat draft", Released(draft) && !preview.IsVisible && Field<ImageSelection>(chat, "attachment") == regionImage && composer.Text.Contains("Second line"));
        browser.UploadReady = new(); browser.Pause = true;
        var send = chat.SendComposerAsync(); var pending = conversation.Pending;
        draft = await Capture(false); bool fullOpened = preview.IsVisible;
        cancel.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
        Check("full capture opens during upload and Cancel preserves the independent request", fullOpened && controller.Busy && conversation.Pending == pending && pending != null && Released(draft) && composer.Text.Length == 0 && Field<ImageSelection>(chat, "attachment") == null);
        browser.UploadReady.TrySetResult(true);
        for (int i = 0; i < 100 && browser.Sends == sends; i++) await Task.Delay(10);
        draft = await Capture(true); var next = draft.Image; attach.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent)); composer.Text = "Next draft";
        bool sendBlocked = controller.Busy && !Field<C.Button>(chat, "send")!.IsEnabled;
        await chat.SendComposerAsync();
        var receiving = conversation.Pending;
        var chatHandle = chat.Handle;
        await SystemCloseAsync(chat);
        Check("system close hides the chat, returns focus to the game and preserves the next draft and active receipt",
            !chat.IsVisible && Native.IsWindow(chatHandle) && Native.GetForegroundWindow() == game.Handle &&
            receiving?.MessageId != null && conversation.Pending == receiving && !send.IsCompleted &&
            Field<ImageSelection>(chat, "attachment") == next && composer.Text == "Next draft");
        Call("OnHotkey", OverlayHotkeys.ChatId, game.Handle);
        Check("the same chat reopens with its staged image and text",
            chat.IsVisible && chat.Handle == chatHandle && Field<ImageSelection>(chat, "attachment") == next && composer.Text == "Next draft");
        var cancelled = await Capture(false);
        var captureHandle = preview.Handle;
        await SystemCloseAsync(preview);
        Check("system close cancels the capture, returns game focus and leaves the independent send and chat draft intact",
            Released(cancelled) && !preview.IsVisible && Native.IsWindow(captureHandle) && Native.GetForegroundWindow() == game.Handle &&
            conversation.Pending == receiving && !send.IsCompleted && Field<ImageSelection>(chat, "attachment") == next && composer.Text == "Next draft");
        browser.Release.TrySetResult(true); await send;
        Check("region capture attaches during streaming while shared Send stays blocked and preserves both payloads", sendBlocked && browser.Sends == sends + 1 && browser.LastRequest?.ImageBytes == regionImage.Bytes &&
            browser.LastRequest.SubmittedText == "[Hoodwin | game=preview-fixture] Keep text\nSecond line" && Field<ImageSelection>(chat, "attachment") == next && composer.Text == "Next draft" && Released(draft));
        draft = Open();
        Check("the capture preview reopens after system close", preview.IsVisible && preview.Handle == captureHandle);
        Set(owner, "target", target with { Handle = IntPtr.Zero }); owner.ImageCommand("AttachScreenshot", false);
        Check("stale target cannot replace the current attachment", Field<ImageSelection>(chat, "attachment") == next && owner.ImageField<ScreenshotDraft>("screenshot") == draft && browser.Sends == sends + 1);
        Set(owner, "target", target); owner.ImageCommand("CancelDraft");

        // Shared-window viewing uses the same isolated game/transport and real history cache.
        var history = Field<ChatHistoryView>(chat, "history")!;
        var shield = Field<GameInputShield>(owner, "inputShield")!;
        // Put both panels on overlapping native pixels, with an exposed chat edge.
        var screen = Screen.FromHandle(game.Handle).WorkingArea;
        game.Size = new(Math.Min(1100, screen.Width - 40), Math.Min(800, screen.Height - 40));
        game.Location = new(screen.Left + (screen.Width - game.Width) / 2, screen.Top + (screen.Height - game.Height) / 2);
        controller.SetChatPosition(new(0, .5));
        controller.SetChatAutoScroll(false);
        var turn = new ChatTurn("viewer-fixture", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "Synthetic gallery from the previous chat") { Complete = true, Response = "Two distinct received images",
            SentImage = new("sent", "ready", oldImage.Bytes), ResponseImages = [new("first", "ready", regionImage.Bytes), new("second", "ready", source.Render(false).Bytes)] };
        conversation.Buffer.Add(turn); conversation.Buffer.Images.Observe(turn);
        var expectedDraft = Field<ImageSelection>(chat, "attachment");
        int viewerSends = browser.Sends;
        async Task<HistoryImageSlot> ShowSlot(ResponseImage selectedImage) {
            Native.SetForegroundWindow(game.Handle); if (!chat.IsVisible) Call("OnHotkey", 2, game.Handle);
            history.Refresh(); history.ReadTurn(turn); chat.UpdateLayout();
            var slot = MemorySelfTest.Visuals(history).OfType<HistoryImageSlot>().Single(s => Field<ResponseImage>(s, "image") == selectedImage);
            slot.BringIntoView(); chat.UpdateLayout();
            for (int i = 0; i < 80 && !slot.ShowingImage; i++) { await Task.Delay(10); chat.UpdateLayout(); }
            // Input targets a painted row, after BringIntoView and virtualized estimates settle.
            await Task.Delay(80); chat.UpdateLayout();
            Native.SetForegroundWindow(chat.Handle);
            return slot;
        }
        static void ClickImage(HistoryImageSlot slot, int count) {
            var click = new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, I.MouseButton.Left) { RoutedEvent = W.UIElement.MouseLeftButtonDownEvent };
            typeof(I.MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(click, count);
            slot.RaiseEvent(click);
        }
        async Task OpenImage(ResponseImage selectedImage) {
            var slot = await ShowSlot(selectedImage); ClickImage(slot, 2);
            CurrentPreview();
            for (int i = 0; i < 80 && (!preview.IsVisible || Field<C.Image>(preview, "image")!.Source == null); i++) await Task.Delay(10);
            preview.UpdateLayout();
        }
        foreach (var selectedImage in new[] { turn.SentImage!, turn.ResponseImages[0], turn.ResponseImages[1] }) {
            var slot = await ShowSlot(selectedImage);
            ClickImage(slot, 1);
            bool singleClosed = !preview.IsVisible;
            var scroll = MemorySelfTest.Visuals(history).OfType<C.ScrollViewer>().First();
            double reading = scroll.VerticalOffset, readingY = slot.TranslatePoint(new(), history).Y;
            ClickImage(slot, 2); CurrentPreview(); await Task.Delay(40); preview.UpdateLayout();
            double openedY = slot.TranslatePoint(new(), history).Y;
            preview.HandleKey(I.Key.Enter, I.ModifierKeys.None); preview.HandleKey(I.Key.Enter, I.ModifierKeys.Control);
            Check("viewing selects " + selectedImage.Id + " only on double click without capture, HDR or Attach", singleClosed && preview.IsVisible && chat.IsVisible &&
                preview.ViewingHistory && Field<C.Image>(preview, "image")!.Source == selectedImage.CachedBitmap &&
                attach.Visibility == W.Visibility.Collapsed && Field<C.CheckBox>(preview, "correction")!.Visibility == W.Visibility.Collapsed &&
                (string)cancel.Content == "Close · Esc" && owner.ImageField<ScreenshotDraft>("screenshot") == null && browser.Sends == viewerSends);
            Check("viewing centers " + selectedImage.Id + " over the visible game client", PreviewUsesClientFrame(game));
            preview.HandleKey(I.Key.Escape, I.ModifierKeys.None); await Task.Delay(30);
            Check($"viewing close releases {selectedImage.Id} while preserving history, draft and reading position (opening drift={openedY - readingY:F2}, closing drift={slot.TranslatePoint(new(), history).Y - openedY:F2}, offset change={scroll.VerticalOffset - reading:F2})", !preview.IsVisible && chat.IsVisible &&
                !preview.ViewingHistory && Field<HistoryImageCache.Lease>(preview, "imageLease") == null && Field<C.Image>(preview, "image")!.Source == null &&
                Field<ImageSelection>(chat, "attachment") == expectedDraft && composer.Text == "Next draft" && conversation.History.Contains(turn) &&
                // Virtualization may revise its estimated offset while the displayed image stays fixed.
                slot.IsVisible && Math.Abs(slot.TranslatePoint(new(), history).Y - readingY) < 1 && browser.Sends == viewerSends);
        }
        await OpenImage(turn.ResponseImages[1]);
        await CheckTracking("history preview");
        var viewingBitmap = Field<C.Image>(preview, "image")!.Source;
        using var other = new Form { Text = "Hoodwin synthetic foreground", Size = new(240, 160) };
        other.Show(); Native.SetForegroundWindow(other.Handle); Call("TrackVisibility");
        bool bothRetained = preview.IsVisible && chat.IsVisible && preview.ViewingHistory && !shield.IsVisible && Native.GetForegroundWindow() == other.Handle;
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        for (int i = 0; i < 80 && Field<bool>(preview, "preparingNativeShow"); i++) await Task.Delay(10);
        ScreenshotCapture.DwmFlush();
        var chatBounds = Native.ClientBounds(chat.Handle)!.Value;
        var previewBounds = Native.ClientBounds(preview.Handle)!.Value;
        var overlap = Rectangle.Intersect(chatBounds, previewBounds);
        var chatPoints = new[] { new Point(chatBounds.Left + 10, chatBounds.Top + 10), new Point(chatBounds.Right - 10, chatBounds.Top + 10),
            new Point(chatBounds.Left + 10, chatBounds.Bottom - 10), new Point(chatBounds.Right - 10, chatBounds.Bottom - 10) };
        Check($"Alt+Tab keeps the viewer and chat open; returning keeps the same image above the chat (retained={bothRetained}, overlap={overlap})", bothRetained && preview.IsVisible && chat.IsVisible &&
            Native.GetForegroundWindow() == game.Handle && Field<C.Image>(preview, "image")!.Source == viewingBitmap &&
            overlap.Width > 0 && overlap.Height > 0 && WindowFromPoint(new(overlap.Left + overlap.Width / 2, overlap.Top + overlap.Height / 2)) == preview.Handle &&
            chatPoints.Any(point => !previewBounds.Contains(point) && WindowFromPoint(point) == chat.Handle));
        Native.SetForegroundWindow(preview.Handle);
        var chatClick = new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, I.MouseButton.Left) { RoutedEvent = I.Mouse.PreviewMouseDownEvent };
        composer.RaiseEvent(chatClick);
        Check("a chat click closes and releases the viewer without activating the clicked control", chatClick.Handled && !preview.IsVisible && !preview.ViewingHistory &&
            chat.IsVisible && Native.GetForegroundWindow() == chat.Handle && Field<HistoryImageCache.Lease>(preview, "imageLease") == null && browser.Sends == viewerSends);
        await OpenImage(turn.ResponseImages[0]);
        shield.RaiseEvent(new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, I.MouseButton.Left) { RoutedEvent = I.Mouse.PreviewMouseUpEvent });
        Check("outside click releases viewing, hides both windows and returns control to target", !preview.IsVisible && !chat.IsVisible && !shield.IsVisible &&
            !preview.ViewingHistory && Field<HistoryImageCache.Lease>(preview, "imageLease") == null && Native.GetForegroundWindow() == game.Handle);
        foreach (bool region in new[] { false, true }) {
            await OpenImage(turn.ResponseImages[1]);
            var captureTask = (Task)Call("OpenCaptureAsync", preview.Handle, region)!;
            if (region) {
                for (int i = 0; i < 80 && owner.ImageField<CaptureOperation>("activeCapture")?.Selector == null && !captureTask.IsCompleted; i++) await Task.Delay(10);
                var selector = owner.ImageField<CaptureOperation>("activeCapture")?.Selector ?? throw new IOException("Viewer-to-region capture did not open.");
                Field<RegionDrag>(selector, "drag")!.Begin(new(20, 20)); selector.EndDrag(new(120, 100));
            }
            await captureTask;
            CurrentPreview();
            var captured = owner.ImageField<ScreenshotDraft>("screenshot")!;
            Check((region ? "region" : "full") + " capture replaces viewing and hides chat without mutating its draft", preview.IsVisible && !preview.ViewingHistory && !chat.IsVisible &&
                captured != null && Field<HistoryImageCache.Lease>(preview, "imageLease") == null && attach.Visibility == W.Visibility.Visible &&
                Field<ImageSelection>(chat, "attachment") == expectedDraft && composer.Text == "Next draft" && browser.Sends == viewerSends);
            shield.RaiseEvent(new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, I.MouseButton.Left) { RoutedEvent = I.Mouse.PreviewMouseUpEvent });
            Check("outside click fully releases " + (region ? "region" : "full") + " capture", Released(captured!) && !preview.IsVisible && !chat.IsVisible);
        }
        CurrentPreview(); draft = Open(); controller.SetHdrCorrection(!controller.Settings.HdrCorrectionEnabled);
        Call("OnHotkey", 2, preview.Handle);
        await OpenImage(turn.SentImage!);
        for (int i = 0; i < 200 && owner.ImageField<bool>("correcting"); i++) await Task.Delay(10);
        Check("opening chat cancels capture and late HDR work cannot replace history viewing", draft.Source == null && Field<ImageSelection>(draft, "image") == null &&
            owner.ImageField<ScreenshotDraft>("screenshot") == null && preview.ViewingHistory && Field<C.Image>(preview, "image")!.Source == turn.SentImage!.CachedBitmap);
        controller.SetChatAutoScroll(true);
        browser.Release = new(); browser.Pause = true;
        var active = conversation.SendAsync(chatId, "Synthetic viewer streaming", CancellationToken.None, new(Game: "fixture-game"));
        await Task.Delay(40); var activeTurn = conversation.Pending;
        composer.Text = "Next draft";
        var imageSlot = MemorySelfTest.Visuals(history).OfType<HistoryImageSlot>().FirstOrDefault(s => Field<ResponseImage>(s, "image") == turn.SentImage);
        double? anchorY = imageSlot?.TranslatePoint(new(), history).Y;
        conversation.History.Last().Response += "\nAnother synthetic increment"; history.Refresh(); chat.UpdateLayout(); await Task.Delay(30);
        Check("streaming while viewing keeps the reading anchor and receipt independent", preview.ViewingHistory && activeTurn != null && conversation.Pending == activeTurn &&
            anchorY != null && Math.Abs(imageSlot!.TranslatePoint(new(), history).Y - anchorY.Value) < 1 && controller.Settings.ChatAutoScrollEnabled);
        var viewerHandle = preview.Handle;
        await SystemCloseAsync(preview);
        Check("system close retires the focused viewer, returns to chat and preserves the active receipt and draft",
            !Native.IsWindow(viewerHandle) && chat.IsVisible && Native.GetForegroundWindow() == chat.Handle &&
            conversation.Pending == activeTurn && !active.IsCompleted && composer.Text == "Next draft" &&
            Field<ImageSelection>(chat, "attachment") == expectedDraft);
        await OpenImage(turn.SentImage!);
        Check("the viewer reopens the same history image after system close",
            preview.ViewingHistory && preview.IsVisible && Field<C.Image>(preview, "image")!.Source == turn.SentImage!.CachedBitmap);
        preview.HandleKey(I.Key.Escape, I.ModifierKeys.None);
        browser.Release.TrySetResult(true); await active;
        Check("viewer Escape does not cancel the in-flight exchange or next draft", conversation.Pending == null && conversation.History.Last().Complete &&
            composer.Text == "Next draft" && Field<ImageSelection>(chat, "attachment") == expectedDraft && browser.Sends == viewerSends + 1);
        await OpenImage(turn.ResponseImages[0]);
        await conversation.Buffer.Images.ForgetAsync(turn); Call("TrackVisibility");
        Check("removed history releases viewer pixels and cannot be resurrected", !preview.ViewingHistory && !preview.IsVisible &&
            Field<C.Image>(preview, "image")!.Source == null && Field<HistoryImageCache.Lease>(preview, "imageLease") == null);

        var imageRead = new TaskCompletionSource<byte[]>();
        var isolatedCache = new HistoryImageCache(_ => Task.FromResult("synthetic-image"), _ => imageRead.Task);
        var evicted = new ChatTurn("evicted", chatId, "") { Complete = true, SentImage = new("sent", "ready", source.Render(false).Bytes) };
        var encoded = evicted.SentImage.Bytes!;
        isolatedCache.Observe(evicted); await isolatedCache.SetLimitAsync(0); await isolatedCache.SetLimitAsync(80 * 1024 * 1024);
        var viewer = new ScreenshotPreview { ShowActivated = false };
        try {
            viewer.SetHistoryImage(evicted.SentImage, isolatedCache);
            var delayedLease = Field<HistoryImageCache.Lease>(viewer, "imageLease")!;
            await Task.Delay(20);
            bool waitingForRead = !delayedLease.Ready.IsCompleted && Field<C.Image>(viewer, "image")!.Source == null;
            viewer.SetDraft(null); imageRead.TrySetResult(encoded); await delayedLease.Ready;
            Check("closing an evicted image rejects a late cache read without retaining pixels", waitingForRead && !viewer.ViewingHistory &&
                Field<C.Image>(viewer, "image")!.Source == null && Field<HistoryImageCache.Lease>(viewer, "imageLease") == null && evicted.SentImage.CachedBitmap == null);
            viewer.SetHistoryImage(evicted.SentImage, isolatedCache); await Field<HistoryImageCache.Lease>(viewer, "imageLease")!.Ready;
            foreach (var size in new[] { (Width: 760, Height: 650), (Width: 560, Height: 420) }) {
                viewer.Width = size.Width; viewer.Height = size.Height; viewer.Show(); viewer.UpdateLayout();
                var picture = Field<C.Image>(viewer, "image")!; var info = Field<C.TextBlock>(viewer, "status")!;
                Check("viewing layout at " + size.Width + " DIP reloads exact pixels with only Close and metadata", picture.Source == evicted.SentImage.CachedBitmap &&
                    evicted.SentImage.Bytes!.SequenceEqual(encoded) && MemorySelfTest.Visuals(viewer).OfType<C.Button>().Count(b => b.IsVisible) == 1 &&
                    info.TranslatePoint(new(), viewer).Y >= picture.TranslatePoint(new(), viewer).Y + picture.ActualHeight &&
                    info.TranslatePoint(new(), viewer).Y + info.ActualHeight < viewer.ActualHeight);
                var rendered = new RenderTargetBitmap(size.Width, size.Height, 96, 96, M.PixelFormats.Pbgra32); rendered.Render(viewer);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(rendered));
                using var file = File.Create(Path.Combine(directory, "viewer-" + size.Width + ".png")); encoder.Save(file);
            }
        } finally { viewer.Close(); await isolatedCache.ResetAsync(dispose: true); }
        CurrentPreview();
        var finalPreview = new System.Windows.Interop.WindowInteropHelper(preview).EnsureHandle();
        owner.Dispose();
        Check("normal overlay shutdown destroys the reusable chat and preview windows",
            !Native.IsWindow(chatHandle) && !Native.IsWindow(finalPreview));
    }
    static async Task RunNativeAsync(string directory, Action<string, bool> check)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        static byte[] Pixels(Color color) {
            using var bitmap = new Bitmap(100, 100); using (var g = Graphics.FromImage(bitmap)) g.Clear(color);
            return ScreenshotEncoding.Encode(bitmap, "native-fixture").Bytes;
        }
        T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, flags)!.GetValue(owner)!;
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "native-preview-fixture") };
        var store = new SettingsStore(Path.Combine(directory, "native-preview-settings.json")); store.Save(new() { ConversationId = chatId });
        using var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "native-preview-user")));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "native-preview-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "native-preview-game.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20), region: new(7, (int)Keys.F23));
        var screen = Screen.PrimaryScreen!.WorkingArea;
        using var game = new Form { Text = "Hoodwin synthetic native preview backdrop", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Bounds = screen, BackColor = Color.MidnightBlue };
        await FixtureForeground.ShowAndActivateAsync(game);
        int intermediateRaises = 0, positionEvents = 0; bool previewAbove = true;
        var orderSamples = new List<object>();
        int chatSwitchOldFrames = 0, chatSwitchFrames = 0;
        bool chatStayedVisible = true, oldWindowsReleased = true, switchedPixelsReady = true, pendingOpenCancelled = false;
        using (var owner = new OverlayController(controller, processes, _ => { })) {
            object? Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, flags)!.Invoke(owner, args);
            var target = new AttachedWindow(game.Handle, processes.Process);
            typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target);
            controller.SetOverlay(true); Call("OnHotkey", 2, game.Handle);
            var chat = Field<ChatOverlay>(owner, "chat"); var preview = owner.ImageField<ScreenshotPreview>("preview");
            var turn = new ChatTurn("native", chatId, "Native order probe") { Complete = true, SentImage = new("sent", "ready", Pixels(Color.Red)) };
            conversation.Buffer.Add(turn); conversation.Buffer.Images.Observe(turn);
            Native.SetForegroundWindow(chat.Handle); Call("OpenHistoryImage", turn, turn.SentImage);
            preview = owner.ImageField<ScreenshotPreview>("preview");
            for (int i = 0; i < 100 && (!preview.IsVisible || Field<bool>(preview, "preparingNativeShow")); i++) await Task.Delay(10);
            if (!preview.IsVisible || Field<bool>(preview, "preparingNativeShow")) throw new IOException("Native order probe did not open its viewer.");
            var overlap = Rectangle.Intersect(Native.ClientBounds(chat.Handle)!.Value, Native.ClientBounds(preview.Handle)!.Value);
            var point = new Point(overlap.Left + overlap.Width / 2, overlap.Top + overlap.Height / 2);
            System.Windows.Interop.HwndSourceHook hook = (IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled) => {
                if (message == 0x47 && preview.IsVisible) {
                    positionEvents++;
                    if (WindowFromPoint(point) == chat.Handle) intermediateRaises++;
                }
                return IntPtr.Zero;
            };
            var nativeChat = System.Windows.Interop.HwndSource.FromHwnd(chat.Handle)!; nativeChat.AddHook(hook);
            try { for (int i = 0; i < 12; i++) {
                Call("TrackVisibility"); await Task.Delay(25);
                var hit = WindowFromPoint(point); var foreground = Native.GetForegroundWindow();
                orderSamples.Add(new { preview = preview.IsVisible, chat = chat.IsVisible,
                    preparing = Field<bool>(preview, "preparingNativeShow"),
                    hit = hit == preview.Handle ? "preview" : hit == chat.Handle ? "chat" : hit == game.Handle ? "game" : "other",
                    foreground = foreground == preview.Handle ? "preview" : foreground == chat.Handle ? "chat" : foreground == game.Handle ? "game" : "other", overlap });
                previewAbove &= preview.IsVisible && chat.IsVisible && hit == preview.Handle;
            } }
            finally { nativeChat.RemoveHook(hook); }
            // Match the reported path: the same chat stays open across repeated image closes/opens.
            turn.ResponseImages = [new("green", "ready", Pixels(Color.Lime)), new("blue", "ready", Pixels(Color.Blue))];
            conversation.Buffer.Images.Observe(turn);
            foreach (var selected in turn.ResponseImages) {
                using var warm = conversation.Buffer.Images.Acquire(selected, () => { }); await warm.Ready;
            }
            controller.SetChatPosition(new(0, .5)); Call("TrackVisibility");
            var displayed = Field<C.Image>(preview, "image");
            var samplePoint = displayed.PointToScreen(new(displayed.ActualWidth / 2, displayed.ActualHeight / 2));
            int SamplePixel() {
                using var crop = new Bitmap(4, 4);
                using (var graphics = Graphics.FromImage(crop)) graphics.CopyFromScreen((int)samplePoint.X, (int)samplePoint.Y, 0, 0, crop.Size);
                return crop.GetPixel(2, 2).ToArgb();
            }
            W.DependencyPropertyChangedEventHandler visibility = (_, _) => { if (!chat.IsVisible) chatStayedVisible = false; };
            chat.IsVisibleChanged += visibility;
            try {
                foreach (var (selected, expected) in new[] { (turn.ResponseImages[0], Color.Lime), (turn.ResponseImages[1], Color.Blue),
                    (turn.SentImage!, Color.Red), (turn.ResponseImages[0], Color.Lime) }) {
                    int previous = SamplePixel(); var oldHandle = preview.Handle;
                    owner.ImageCommand("CloseHistoryImage", true);
                    oldWindowsReleased &= !Native.IsWindow(oldHandle);
                    Native.SetForegroundWindow(chat.Handle); Call("OpenHistoryImage", turn, selected);
                    preview = owner.ImageField<ScreenshotPreview>("preview");
                    for (int i = 0; i < 40; i++) {
                        int pixel = SamplePixel(); chatSwitchFrames++; if (pixel == previous) chatSwitchOldFrames++;
                        await Task.Delay(8);
                    }
                    switchedPixelsReady &= preview.IsVisible && SamplePixel() == expected.ToArgb();
                }
                owner.ImageCommand("CloseHistoryImage", true);
                Native.SetForegroundWindow(chat.Handle); Call("OpenHistoryImage", turn, turn.SentImage!);
                owner.ImageCommand("CloseHistoryImage", true); await Task.Delay(80);
                pendingOpenCancelled = !owner.ImageField<ScreenshotPreview>("preview").IsVisible;
            } finally { chat.IsVisibleChanged -= visibility; }
            owner.CloseChat();
        }
        Native.SetForegroundWindow(game.Handle);
        var colors = new Dictionary<string, byte[]> { ["red"] = Pixels(Color.Red), ["green"] = Pixels(Color.Lime), ["deferred"] = Pixels(Color.Blue) };
        var delayed = new TaskCompletionSource<byte[]>();
        var cache = new HistoryImageCache(image => Task.FromResult(image.Id), file => file == "deferred" ? delayed.Task : Task.FromResult(colors[file]));
        var gallery = new ChatTurn("native-gallery", chatId, "") { Complete = true,
            ResponseImages = colors.Select(pair => new ResponseImage(pair.Key, "ready", pair.Value)).ToArray() };
        cache.Observe(gallery); await cache.SetLimitAsync(0); await cache.SetLimitAsync(80 * 1024 * 1024);
        var viewer = new ScreenshotPreview { Width = 560, Height = 420, Left = screen.Left + (screen.Width - 560) / 2,
            Top = screen.Top + (screen.Height - 420) / 2, ShowActivated = false };
        var samples = new List<object>();
        int oldFrames = 0, shownFrames = 0; bool greenReady = false, waitingHidden = false, blueReady = false, cancelled = false;
        int Pixel() {
            var picture = Field<C.Image>(viewer, "image");
            var point = picture.PointToScreen(new(picture.ActualWidth / 2, picture.ActualHeight / 2));
            using var crop = new Bitmap(4, 4);
            using (var graphics = Graphics.FromImage(crop)) graphics.CopyFromScreen((int)point.X, (int)point.Y, 0, 0, crop.Size);
            return crop.GetPixel(2, 2).ToArgb();
        }
        async Task SampleOpening(string name, int previous) {
            void Sample() { int pixel = Pixel(); samples.Add(new { name, pixel }); shownFrames++; if (pixel == previous) oldFrames++; }
            EventHandler sample = (_, _) => Sample();
            viewer.Show(); viewer.UpdateLayout(); Sample();
            M.CompositionTarget.Rendering += sample;
            try { await Task.Delay(180); }
            finally { M.CompositionTarget.Rendering -= sample; }
        }
        try {
            viewer.SetHistoryImage(gallery.ResponseImages[0], cache); await Field<HistoryImageCache.Lease>(viewer, "imageLease").Ready;
            viewer.Show(); viewer.UpdateLayout(); await Task.Delay(150); ScreenshotCapture.DwmFlush();
            int previous = Pixel();
            if (previous != Color.Red.ToArgb()) throw new IOException("Native fixture did not paint its red baseline.");
            viewer.Hide(); await Task.Delay(60);
            viewer.SetHistoryImage(gallery.ResponseImages[1], cache); await Field<HistoryImageCache.Lease>(viewer, "imageLease").Ready;
            await SampleOpening("ready-green", previous); greenReady = Pixel() == Color.Lime.ToArgb();
            previous = Pixel(); viewer.Hide(); await Task.Delay(60);
            viewer.SetHistoryImage(gallery.ResponseImages[2], cache);
            await SampleOpening("waiting-hidden", previous);
            waitingHidden = !viewer.IsVisible;
            delayed.TrySetResult(colors["deferred"]); await Field<HistoryImageCache.Lease>(viewer, "imageLease").Ready;
            viewer.Show(); await Task.Delay(100); blueReady = Pixel() == Color.Blue.ToArgb();
            viewer.Hide(); viewer.SetHistoryImage(gallery.ResponseImages[0], cache); viewer.Show(); viewer.FocusActions(); viewer.Hide();
            Native.SetForegroundWindow(game.Handle); await Task.Delay(100);
            cancelled = !viewer.IsVisible && Native.GetForegroundWindow() == game.Handle;
        } finally { viewer.Close(); await cache.ResetAsync(dispose: true); }
        File.WriteAllText(Path.Combine(directory, "native-preview.json"), System.Text.Json.JsonSerializer.Serialize(new {
            positionEvents, intermediateRaises, previewAbove, orderSamples, chatSwitchOldFrames, chatSwitchFrames, chatStayedVisible, oldWindowsReleased,
            switchedPixelsReady, pendingOpenCancelled, shownFrames, oldFrames, greenReady, waitingHidden, blueReady, cancelled, samples }));
        var results = new[] {
            ($"native preview: chat never rises above viewer during placement ({intermediateRaises} raises, {positionEvents} native changes)", previewAbove && intermediateRaises == 0),
            ($"native preview: successive images in the same open chat have no stale surface ({chatSwitchOldFrames}/{chatSwitchFrames})",
                chatSwitchFrames > 0 && chatSwitchOldFrames == 0 && chatStayedVisible && oldWindowsReleased && switchedPixelsReady && pendingOpenCancelled),
            ($"native preview: incomplete images stay hidden and the first exposed frame has no previous surface ({oldFrames}/{shownFrames})", shownFrames > 0 && oldFrames == 0 && greenReady && waitingHidden && blueReady),
            ("native preview: hiding before reveal cancels presentation and deferred focus", cancelled)
        };
        foreach (var (name, pass) in results) check(name, pass);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(Point point);
}

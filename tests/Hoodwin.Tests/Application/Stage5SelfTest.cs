using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Drawing.Color;
using Brushes = System.Drawing.Brushes;

internal static class Stage5SelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("stage 5: " + name, pass);
        // A noisy frame exceeds the old pre-selection PNG limit but needs no
        // lower game resolution. No desktop pixels or application files are used.
        using (var noisy = new Bitmap(2048, 1536, System.Drawing.Imaging.PixelFormat.Format24bppRgb)) {
            var locked = noisy.LockBits(new Rectangle(0, 0, noisy.Width, noisy.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, noisy.PixelFormat);
            try {
                byte[] noise = new byte[locked.Stride * noisy.Height]; new Random(1234).NextBytes(noise);
                System.Runtime.InteropServices.Marshal.Copy(noise, 0, locked.Scan0, noise.Length);
            } finally { noisy.UnlockBits(locked); }
            using var oversized = new MemoryStream(); noisy.Save(oversized, System.Drawing.Imaging.ImageFormat.Png);
            var sourceFrame = ScreenshotEncoding.SelectionSource(noisy);
            var regionImage = new ScreenshotSource(sourceFrame).Crop(new(40, 60, 160, 90)).Render(false);
            using var cropStream = new MemoryStream(regionImage.Bytes); using var decodedCrop = new Bitmap(cropStream);
            Check("oversized frame remains selectable and small crop preserves original pixels", oversized.Length > ImageSelection.MaxBytes && sourceFrame.Bytes.Length > ImageSelection.MaxBytes &&
                regionImage.Mime == "image/png" && decodedCrop.Size == new Size(160, 90) && decodedCrop.GetPixel(0, 0) == noisy.GetPixel(40, 60));
            var encoded = ScreenshotEncoding.Encode(noisy, "game");
            using var jpegStream = new MemoryStream(encoded.Bytes); using var decodedJpeg = new Bitmap(jpegStream);
            Check("large PNG falls back to genuine JPEG under limit at original resolution", encoded.Mime == "image/jpeg" && encoded.Name.EndsWith(".jpg") && encoded.Bytes.Length <= ImageSelection.MaxBytes &&
                decodedJpeg.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Jpeg.Guid && decodedJpeg.Size == noisy.Size && !encoded.Resized);
            ImageCompressionChecks.Run(noisy, Check);
        }
        using var bitmap = new Bitmap(640, 360);
        using (var graphics = Graphics.FromImage(bitmap)) { graphics.Clear(Color.MidnightBlue); graphics.FillRectangle(Brushes.CornflowerBlue, 40, 40, 180, 100); graphics.FillEllipse(Brushes.Orange, 340, 120, 180, 180); }
        using var bytes = new MemoryStream(); bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        ImageSelection Image() => new(bytes.ToArray(), "hoodwin-" + Guid.NewGuid().ToString("N") + ".png", "image/png", "fixture");
        var browser = new Stage3SelfTest.FakeBrowser();
        var connection = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "fixture-game") };
        var profile = TestProfile.Create(Path.Combine(directory, "stage5-user"));
        var conversation = new UserConversation(browser, profile);
        var settingsPath = Path.Combine(directory, "stage5-settings.json");
        var store = new SettingsStore(settingsPath);
        var fresh = store.Load();
        Check("fresh profile assigns Alt+H/C/S/T to attach, chat, capture and region",
            fresh.AttachHotkey.ToString() == "Alt+H" && fresh.ChatHotkey.ToString() == "Alt+C" &&
            fresh.ScreenshotHotkey.ToString() == "Alt+S" && fresh.RegionHotkey.ToString() == "Alt+T");
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(new { ConversationId = Chat, AttachHotkey = new HotkeySpec(3, (int)Keys.F10), BlockGameInput = true }));
        var partial = store.Load();
        Check("older profiles enable optional compression by default", partial.CompressImagesBeforeSending);
        Check("older profile retains its F10 binding and receives the missing letter shortcuts",
            partial.AttachHotkey.ToString() == "Ctrl+Alt+F10" && partial.ChatHotkey == fresh.ChatHotkey &&
            partial.ScreenshotHotkey == fresh.ScreenshotHotkey && partial.RegionHotkey == fresh.RegionHotkey);

        File.WriteAllText(settingsPath, JsonSerializer.Serialize(new { RegionHotkey = new HotkeySpec(1, (int)Keys.S), ChatHotkey = new HotkeySpec(3, (int)Keys.F10) }));
        var conflicting = store.Load();
        Check("a missing capture shortcut avoids both saved shortcuts",
            conflicting.RegionHotkey.ToString() == "Alt+S" && conflicting.ChatHotkey.ToString() == "Ctrl+Alt+F10" &&
            conflicting.ScreenshotHotkey.ToString() == "Ctrl+Alt+F11");
        store.Save(conflicting);
        Check("saving a migrated profile preserves its resolved capture binding", store.Load().ScreenshotHotkey == conflicting.ScreenshotHotkey);

        var oldDefaults = fresh with { AttachHotkey = new HotkeySpec(3, (int)Keys.F8), ChatHotkey = new HotkeySpec(3, (int)Keys.F9),
            ScreenshotHotkey = new HotkeySpec(3, (int)Keys.F10), RegionHotkey = new HotkeySpec(3, (int)Keys.F11) };
        store.Save(oldDefaults);
        var existing = store.Load();
        Check("all four explicitly saved pre-upgrade shortcuts survive an update",
            existing.AttachHotkey == oldDefaults.AttachHotkey && existing.ChatHotkey == oldDefaults.ChatHotkey &&
            existing.ScreenshotHotkey == oldDefaults.ScreenshotHotkey && existing.RegionHotkey == oldDefaults.RegionHotkey);
        store.Save(new() { ConversationId = Chat });
        using var controller = ControllerFixture.Create(connection, store, gameplayBrowser: browser,
            services: new ServiceCoordinator(connection, Path.Combine(directory, "stage5-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "stage5-game.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        Check("controller loads the four default overlay shortcuts", controller.Settings.AttachHotkey == fresh.AttachHotkey &&
            controller.Settings.ChatHotkey == fresh.ChatHotkey && controller.Settings.ScreenshotHotkey == fresh.ScreenshotHotkey &&
            controller.Settings.RegionHotkey == fresh.RegionHotkey);
        foreach (var duplicate in new[] { controller.Settings.AttachHotkey, controller.Settings.ChatHotkey }) {
            bool rejected = false;
            try { controller.SetHotkeys(controller.Settings.AttachHotkey, controller.Settings.ChatHotkey, false, screenshot: duplicate); } catch (InvalidDataException) { rejected = true; }
            Check("third-key conflict is rejected: " + duplicate, rejected);
        }
        conversation.Draft = "Keep the main chat draft\nSecond line";
        browser.Pause = true;
        var image = Image();
        var active = controller.SendImageAsync(Chat, "", image);
        Check("image-only submission is distinct from completion", controller.Busy && conversation.History.Single().Submitted && !conversation.History.Single().Complete && browser.LastRequest?.SubmittedText == "[Hoodwin | game=fixture-game]");
        Check("payload reaches transport in memory, never the journal", browser.LastRequest?.ImageBytes?.SequenceEqual(image.Bytes) == true && browser.LastRequest?.ImageMime == image.Mime &&
            !File.ReadAllText(profile.UserJournal).Contains(Convert.ToBase64String(image.Bytes)) && !File.ReadAllText(profile.UserJournal).Contains("ImageBytes"));
        await controller.SendTextAsync("Blocked"); await controller.SendImageAsync(Chat, "Blocked", Image());
        controller.SetOverlay(false);
        Check("image receipt shares operation exclusion and survives Off", browser.Sends == 1 && controller.Settings.ConversationId == Chat && controller.Busy && !controller.CanEditDestination);
        browser.Release.TrySetResult(true); await active; controller.SetOverlay(true); browser.Pause = false;
        Check("completion retains main draft and hides service history", conversation.History.Single().Complete && conversation.Draft.Contains("Second line") && browser.Services == 0 && connection.Services == 1);
        Check("completed history retains the exact submitted image in memory", ReferenceEquals(conversation.History.Single().ImageBytes, image.Bytes));
        await controller.SendImageAsync(Chat, "Same comment\nline", Image()); await controller.SendImageAsync(Chat, "Same comment\nline", Image());
        Check("repeated comments have distinct image and turn identities", conversation.History.Count == 3 && conversation.History.Select(t => t.Id).Distinct().Count() == 3 && conversation.History.Select(t => t.ImageName).Distinct().Count() == 3);
        browser.FailPreparation = true; image = Image(); await controller.SendImageAsync(Chat, "Preserve this comment", image);
        Check("upload failure preserves unsent image and comment", conversation.Pending is { MayHaveSent: false, Text: "Preserve this comment" } && ReferenceEquals(conversation.Pending.ImageBytes, image.Bytes));
        var originalReceipt = conversation.Pending!.Id;
        var preparationCalls = browser.UserCalls;
        await controller.SendImageAsync(Chat, "Different action with the same filename", image with { Bytes = [9, 8, 7] });
        Check("an equal filename cannot take over a previous image request",
            conversation.Pending?.Id == originalReceipt && ReferenceEquals(conversation.Pending.ImageBytes, image.Bytes) &&
            conversation.Pending.Text == "Preserve this comment" && browser.UserCalls == preparationCalls);
        var unsentProfile = TestProfile.Create(Path.Combine(directory, "stage5-unsent-restart")); File.Copy(profile.UserJournal, unsentProfile.UserJournal);
        var restoredUnsent = new UserConversation(browser, unsentProfile);
        var restartStore = new SettingsStore(unsentProfile.Settings);
        using (var restarted = ControllerFixture.Create(connection, restartStore, gameplayBrowser: browser, conversation: restoredUnsent))
        {
            var records = Path.Combine(restartStore.DataDirectory, "recovery-records");
            File.WriteAllText(records, "synthetic directory obstruction");
            await restarted.StartAsync(browseOnly: true);
            Check("failed recovery preserves the original unsent image receipt without uploading",
                restoredUnsent.Pending?.Id == originalReceipt && restoredUnsent.RestartNotice?.Contains("unsent screenshot") == true &&
                restarted.LastRecoveryRecord == null && restarted.CanStopWaiting && browser.UserCalls == preparationCalls);
            File.Delete(records);
            await restarted.StopWaitingAsync();
            using var evidence = JsonDocument.Parse(File.ReadAllText(restarted.LastRecoveryRecord!));
            Check("successful recovery retires the receipt only after preserving its image identity",
                restoredUnsent.Pending == null && evidence.RootElement.GetProperty("UserIdentity").GetProperty("Id").GetString() == originalReceipt &&
                evidence.RootElement.GetProperty("UserRequest").GetProperty("ImageName").GetString() == image.Name && browser.UserCalls == preparationCalls);
        }
        Check("Cancel removes only the unsent turn through the shared controller", await controller.DiscardImageAsync() && browser.Discards == 1 && conversation.History.Count == 3);
        // The failed transport invalidated its verified connection. Re-establish
        // the attachment before creating the next independent unsent receipt.
        await controller.ReconnectAsync();
        if (!await controller.AttachAsync(processes.Process)) throw new InvalidOperationException(controller.Message);
        await controller.SendImageAsync(Chat, "Retire this unsent image", Image());
        Check("the second preparation failure leaves its own unsent receipt",
            conversation.Pending is { MayHaveSent: false, Text: "Retire this unsent image" });
        int sends = browser.Sends, calls = browser.UserCalls, services = connection.Services;
        await controller.ReconnectAsync();
        Check("Reconnect retires the unsent screenshot locally without upload or send", browser.Sends == sends && browser.UserCalls == calls && browser.Services == 0 && connection.Services == services + 1 &&
            conversation.Pending == null && !controller.GameReady && controller.Games?.Current == null && controller.LastRecoveryRecord != null);
        browser.FailPreparation = false; browser.Uncertain = true; image = Image();
        await controller.AttachAsync(processes.Process);
        await controller.SendImageAsync(Chat, "", image);
        Check("uncertain send does not claim submission", conversation.Pending?.MayHaveSent == true && !conversation.History.Last().Submitted);
        sends = browser.Sends;
        Check("uncertain request cannot be discarded", !await controller.DiscardImageAsync());
        var uncertainProfile = TestProfile.Create(Path.Combine(directory, "stage5-uncertain-restart")); File.Copy(profile.UserJournal, uncertainProfile.UserJournal);
        var restored = new UserConversation(browser, uncertainProfile); restored.Load();
        Check("image-only uncertain receipt reloads without bytes", restored.Pending is { ImageBytes: null, ImageName: not null, Text: "" });
        Check("restarted history explicitly has no local image payload", restored.History.Single() is { ImageName: not null, ImageBytes: null });
        Check("interrupted image-only receipt restores both forms of its question",
            restored.History.Single().DisplayText(true) == "" && restored.History.Single().DisplayText(false) == "[Hoodwin | game=fixture-game]");
        browser.Uncertain = false; calls = browser.UserCalls; services = connection.Services;
        bool refusedOldReceipt = false;
        try { await restored.SendAsync(Chat, null, CancellationToken.None, new(Game: "fixture-game")); } catch (IOException) { refusedOldReceipt = true; }
        await controller.ReconnectAsync();
        Check("restart refuses old image receipt and Reconnect retires it without remote observation", refusedOldReceipt && browser.Sends == sends && browser.UserCalls == calls &&
            browser.Services == 0 && connection.Services == services + 1 && conversation.Pending == null && !restored.History.Single().Complete && !controller.GameReady && controller.LastRecoveryRecord != null);
        await controller.AttachAsync(processes.Process);

        Check("physical bounds support negative monitor coordinates", ScreenshotCapture.ValidBounds(new(-1920, 0, 1920, 1080), [new(-1920, 0, 1920, 1080)]));
        Check("zero, offscreen, oversized and monitor-gap clients are rejected", !ScreenshotCapture.ValidBounds(new(0, 0, 0, 100), [new(0, 0, 1920, 1080)]) &&
            !ScreenshotCapture.ValidBounds(new(-1, 0, 800, 600), [new(0, 0, 1920, 1080)]) &&
            !ScreenshotCapture.ValidBounds(new(0, 0, 10000, 10000), [new(0, 0, 10000, 10000)]) &&
            !ScreenshotCapture.ValidBounds(new(0, 0, 2000, 500), [new(0, 0, 900, 1080), new(1000, 0, 1000, 1080)]));
        Check("mixed-monitor bounds use physical pixels without rescaling", ScreenshotCapture.ValidBounds(new(-300, 50, 1000, 700), [new(-1920, 0, 1920, 1080), new(0, 0, 2560, 1440)]));

        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20));
        Check("third hotkey persists", store.Load().ScreenshotHotkey == new HotkeySpec(7, (int)Keys.F20));
        using (var blocker = new OverlayHotkeys()) using (var keys = new OverlayHotkeys()) using (var probe = new OverlayHotkeys()) {
            var a = new HotkeySpec(7, (int)Keys.F15); var b = new HotkeySpec(7, (int)Keys.F16); var c = new HotkeySpec(7, (int)Keys.F17);
            var d = new HotkeySpec(7, (int)Keys.F22);
            var extras = new[] { Keys.F11, Keys.F12, Keys.F13, Keys.F14 }.Select(k => new HotkeySpec(7, (int)k)).ToArray();
            foreach (var occupied in new[] { c, d }) {
                Check("fixture reserves conflicting shortcut " + occupied, blocker.Configure(true, occupied, extras[0], extras[1], extras[2]) == null);
                Check("a late registration failure releases earlier shortcuts", keys.Configure(true, a, b, c, d) != null &&
                    probe.Configure(true, a, b, occupied == c ? d : c, extras[3]) == null);
                probe.Configure(false, a, b, c, d);
                blocker.Configure(false, a, b, c, d);
            }
            Check("all four native keys register", keys.Configure(true, a, b, c, d) == null);
            keys.Configure(false, a, b, c, d);
            Check("Off releases all four native keys", probe.Configure(true, a, b, c, d) == null);
        }

        using var game = new Form { Text = "Hoodwin synthetic screenshot target", FormBorderStyle = FormBorderStyle.None, Size = new Size(800, 600), BackColor = Color.MidnightBlue };
        using var other = new Form { Text = "Hoodwin foreground fixture", Size = new Size(300, 200) };
        int captures = 0;
        var captureLog = Path.Combine(directory, "capture-diagnostics.jsonl");
        using var owner = new OverlayController(controller, processes, _ => { }, (_, _) => { captures++; return new(Image()); }, captureLog);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, flags)!.GetValue(owner)!;
        void Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, flags)!.Invoke(owner, args);
        async Task Open() => await (Task)typeof(OverlayController).GetMethod("OpenCaptureAsync", flags)!.Invoke(owner, [Native.GetForegroundWindow(), false])!;
        var preview = owner.ImageField<ScreenshotPreview>("preview"); var response = Field<ResponseToast>("response"); var chat = Field<ChatOverlay>("chat");
        var shield = Field<GameInputShield>("inputShield");
        void OutsideClick() => shield.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseUpEvent });
        void Escape() => preview.RaiseEvent(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(preview), 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        await FixtureForeground.ShowAndActivateAsync(game);
        var target = new AttachedWindow(game.Handle, processes.Process);
        Check($"synthetic target ready (valid={target.Valid(processes)}, visible={Native.IsWindowVisible(game.Handle)}, iconic={Native.IsIconic(game.Handle)}, foregroundPid={Native.ProcessId(Native.GetForegroundWindow())}, fixturePid={Environment.ProcessId})",
            target.Valid(processes) && Native.IsWindowVisible(game.Handle) && !Native.IsIconic(game.Handle) && Native.GetForegroundWindow() == game.Handle);
        game.Refresh();
        var nativeImage = ScreenshotCapture.CaptureSdrSource(target, processes).Render(false);
        using (var decoded = new Bitmap(new MemoryStream(nativeImage.Bytes))) {
            Native.GetClientRect(game.Handle, out var client);
            Check("native capture reads only synthetic client pixels into PNG memory", decoded.Width == client.Right && decoded.Height == client.Bottom && decoded.GetPixel(10, 10).ToArgb() == Color.MidnightBlue.ToArgb());
        }
        using (var obstruction = new Form { Text = "SECRET_WINDOW_TITLE_NOT_FOR_LOG", FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new(game.Left + 20, game.Top + 20, 80, 80), TopMost = true, BackColor = Color.Orange }) {
            obstruction.Show(); Native.SetForegroundWindow(game.Handle);
            obstruction.Refresh();
            var diagnostic = new CaptureDiagnostics(captureLog, target, () => [new("fixture-overlay", obstruction.Handle, true)]);
            var composited = ScreenshotCapture.CaptureSdrSource(target, processes, diagnostic.Record).Render(false);
            using (var decoded = new Bitmap(new MemoryStream(composited.Bytes)))
                Check("foreground capture includes an opaque overlay inside the game bounds", decoded.GetPixel(40, 40).ToArgb() == Color.Orange.ToArgb() && decoded.GetPixel(10, 10).ToArgb() == Color.MidnightBlue.ToArgb());
            obstruction.Opacity = 0.5; obstruction.Refresh();
            composited = ScreenshotCapture.CaptureSdrSource(target, processes).Render(false);
            using (var decoded = new Bitmap(new MemoryStream(composited.Bytes)))
                Check("foreground capture includes the visible pixels of a translucent layered overlay", decoded.GetPixel(40, 40).R > 35 && decoded.GetPixel(40, 40).R < 245);
            obstruction.Opacity = 0; obstruction.Refresh();
            composited = ScreenshotCapture.CaptureSdrSource(target, processes).Render(false);
            using (var decoded = new Bitmap(new MemoryStream(composited.Bytes)))
                Check("a fully transparent overlay does not block the capture", decoded.GetPixel(40, 40).ToArgb() == Color.MidnightBlue.ToArgb());
            using var entry = JsonDocument.Parse(File.ReadLines(captureLog).Last());
            var block = entry.RootElement.GetProperty("ownWindows")[0].GetProperty("native");
            Check("capture diagnostics retain structural native metadata without overlap rejection", diagnostic.LastWriteSucceeded &&
                entry.RootElement.GetProperty("phase").GetString() == "capture-succeeded" &&
                entry.RootElement.GetProperty("blocker").ValueKind == JsonValueKind.Null &&
                block.GetProperty("pid").GetInt32() == Environment.ProcessId && block.GetProperty("processName").GetString()?.Length > 0 &&
                block.GetProperty("className").GetString()?.Length > 0 && block.GetProperty("topmost").GetBoolean() && block.GetProperty("rect").ValueKind == JsonValueKind.Object);
            Check("diagnostics exclude window titles and image payloads", !File.ReadAllText(captureLog).Contains("SECRET_WINDOW_TITLE_NOT_FOR_LOG") &&
                !File.ReadAllText(captureLog).Contains(Convert.ToBase64String(nativeImage.Bytes)) && !block.TryGetProperty("title", out _));
            var unavailable = new CaptureDiagnostics(directory, target, () => []);
            unavailable.Record("fixture-write-failure");
            Check("diagnostic write errors remain nonfatal", !unavailable.LastWriteSucceeded && Native.GetForegroundWindow() == game.Handle);
            var rotationPath = Path.Combine(directory, "capture-rotation.jsonl");
            File.WriteAllText(rotationPath, new string('x', (int)CaptureDiagnostics.MaxLogBytes));
            var rotation = new CaptureDiagnostics(rotationPath, target, () => []); rotation.Record("fixture-rotation");
            Check("diagnostics rotate within the private size bound", rotation.LastWriteSucceeded && File.Exists(rotationPath + ".previous") && new FileInfo(rotationPath).Length < CaptureDiagnostics.MaxLogBytes);
        }
        Native.SetForegroundWindow(game.Handle);
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target); Call("TrackVisibility");
        sends = browser.Sends;
        Call("Notify", Hoodwin.Tests.TestProgram.OverlayNotice("SYNTHETIC_STATUS_CONTENT_NOT_FOR_LOG"), 7);
        response.Show();
        await Open();
        Check($"capture opens preview without Send (captures={captures}, visible={preview.IsVisible}, state={controller.State}, ready={controller.GameReady}, foregroundGame={Native.GetForegroundWindow() == game.Handle}, foregroundPreview={Native.GetForegroundWindow() == preview.Handle})", captures == 1 && preview.IsVisible && browser.Sends == sends && !chat.IsVisible && !response.IsVisible);
        Check("preview excludes Alt+Tab while its action receives keyboard focus", (Native.GetWindowLong(preview.Handle, -20) & (0x80 | 0x40000 | 0x08000000 | 0x20)) == 0x80 && !preview.ShowInTaskbar && Native.GetForegroundWindow() == preview.Handle && preview.IsKeyboardFocusWithin);
        Check("input shield covers only the physical game client and never activates", shield.IsVisible && Native.ClientBounds(shield.Handle) == Native.ClientBounds(game.Handle) &&
            (Native.GetWindowLong(shield.Handle, -20) & (0x80 | 0x20 | 0x08000000 | 0x40000)) == (0x80 | 0x08000000));
        var gameBounds = Native.ClientBounds(game.Handle)!.Value;
        shield.UpdateLayout(); await Task.Delay(60); ScreenshotCapture.DwmFlush();
        Check("native outside-panel hit testing reaches shield rather than game", new[] {
            new Point(gameBounds.Left + 5, gameBounds.Top + 5), new Point(gameBounds.Right - 5, gameBounds.Top + 5),
            new Point(gameBounds.Left + 5, gameBounds.Bottom - 5), new Point(gameBounds.Right - 5, gameBounds.Bottom - 5)
        }.Any(point => WindowFromPoint(point) == shield.Handle));
        var firstDraft = owner.ImageField<ScreenshotDraft>("screenshot");
        OutsideClick();
        Check("outside click cancels preview and releases its image", !preview.IsVisible && !shield.IsVisible && Native.GetForegroundWindow() == game.Handle && owner.ImageField<ScreenshotDraft?>("screenshot") == null && firstDraft.Source == null && browser.Sends == sends && conversation.Pending == null);
        Call("TrackVisibility"); Check("outside-click dismissal does not automatically reopen", !preview.IsVisible);
        await Open();
        using (var beforeHide = JsonDocument.Parse(File.ReadLines(captureLog).First(line => line.Contains("\"phase\":\"before-hide\""))))
        using (var afterHide = JsonDocument.Parse(File.ReadLines(captureLog).First(line => line.Contains("\"phase\":\"after-hide\"")))) {
            var beforeWindows = beforeHide.RootElement.GetProperty("ownWindows").EnumerateArray().ToArray();
            var afterWindows = afterHide.RootElement.GetProperty("ownWindows").EnumerateArray().ToArray();
            Check("capture diagnostics show own toasts hidden before capture", beforeWindows.Count(w => w.GetProperty("wpfVisible").GetBoolean()) == 2 &&
                afterWindows.All(w => !w.GetProperty("wpfVisible").GetBoolean() && !w.GetProperty("native").GetProperty("visible").GetBoolean()) &&
                !File.ReadAllText(captureLog).Contains("SYNTHETIC_STATUS_CONTENT_NOT_FOR_LOG"));
        }
        preview.SetDraft(owner.ImageField<ScreenshotDraft>("screenshot")); preview.UpdateLayout(); Render(preview, Path.Combine(directory, "stage5-preview.png"));
        firstDraft = owner.ImageField<ScreenshotDraft>("screenshot"); int retainedCaptures = captures;
        await Open(); Check("repeat hotkey preserves the same screenshot", captures == retainedCaptures && ReferenceEquals(firstDraft, owner.ImageField<ScreenshotDraft>("screenshot")));
        other.Show(); Native.SetForegroundWindow(other.Handle); Call("TrackVisibility");
        Check("background preview stays visible without losing its draft or intercepting the peer's input", preview.IsVisible && !shield.IsVisible && Native.GetForegroundWindow() == other.Handle && ReferenceEquals(firstDraft, owner.ImageField<ScreenshotDraft>("screenshot")));
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("return restores preview without taking game focus or recapturing", preview.IsVisible && Native.GetForegroundWindow() == game.Handle && captures == retainedCaptures && ReferenceEquals(firstDraft, owner.ImageField<ScreenshotDraft>("screenshot")));
        OutsideClick();
        Native.SetForegroundWindow(other.Handle); Call("TrackVisibility"); Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("outside click after restoration cancels preview without restoring it later", !preview.IsVisible && owner.ImageField<ScreenshotDraft?>("screenshot") == null);
        await Open(); Native.SetForegroundWindow(other.Handle); game.WindowState = FormWindowState.Minimized; Call("TrackVisibility");
        firstDraft = owner.ImageField<ScreenshotDraft>("screenshot"); retainedCaptures = captures;
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target with { Handle = other.Handle }); Call("TrackVisibility");
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target);
        game.WindowState = FormWindowState.Normal;
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("target change clears suspended preview restoration without losing its draft", !preview.IsVisible && ReferenceEquals(firstDraft, owner.ImageField<ScreenshotDraft>("screenshot")));
        await Open(); controller.SetOverlay(false);
        Check("Off hides preview and preserves its image", !preview.IsVisible && owner.ImageField<ScreenshotDraft>("screenshot").Image.Bytes.Length > 0);
        Check("Off always hides the input shield", !shield.IsVisible);
        controller.SetOverlay(true);
        Check("Overlay On does not restore a panel explicitly hidden by Off", !preview.IsVisible);
        await Open();
        Check("On and capture key reopen retained preview without recapture", preview.IsVisible && captures == retainedCaptures);
        Check("preview keeps task-switcher exclusion and input after reopening", (Native.GetWindowLong(preview.Handle, -20) & (0x80 | 0x40000)) == 0x80 && preview.IsKeyboardFocusWithin);
        owner.ImageCommand("CancelDraft");
        Check("Cancel before Send releases preview without transport activity", !preview.IsVisible && browser.Sends == sends && owner.ImageField<ScreenshotDraft?>("screenshot") == null);
        await Open(); Escape();
        Check("Escape before Send releases capture without transport activity", !preview.IsVisible && owner.ImageField<ScreenshotDraft?>("screenshot") == null && browser.Sends == sends && conversation.Pending == null && Native.GetForegroundWindow() == game.Handle);
        int afterEscape = captures; await Open();
        Check("capture after Escape creates a fresh draft", captures == afterEscape + 1 && !ReferenceEquals(firstDraft, owner.ImageField<ScreenshotDraft>("screenshot")));
        Check("modified Enter cannot send or attach from preview", preview.HandleKey(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control) &&
            preview.HandleKey(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift) && browser.Sends == sends && preview.IsVisible);
        preview.HandleKey(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None);
        Check("Enter transfers the screenshot to chat without a request", !preview.IsVisible && chat.IsVisible && owner.ImageField<ScreenshotDraft?>("screenshot") == null && browser.Sends == sends && conversation.Pending == null);
        browser.UploadReady = new();
        var sending = chat.SendComposerAsync();
        var uploading = conversation.Pending;
        owner.CloseChat();
        Check("ordinary composer owns screenshot upload after preview release", controller.Busy && uploading is { MayHaveSent: false } && !preview.IsVisible);
        browser.UploadReady.TrySetResult(true); await sending; browser.UploadReady = null;
        Check("shared upload completes exactly one send", !controller.Busy && browser.Sends == sends + 1 && conversation.Pending == null && conversation.History.Last().Complete);
        sends = browser.Sends;
        await Open(); owner.ImageCommand("AttachScreenshot", false); browser.Uncertain = true;
        await chat.SendComposerAsync(); owner.CloseChat();
        Check("uncertain screenshot remains locally owned until explicit Reconnect", !preview.IsVisible && owner.ImageField<ScreenshotDraft?>("screenshot") == null && conversation.Pending?.MayHaveSent == true);
        browser.Uncertain = false; sends = browser.Sends; calls = browser.UserCalls; services = connection.Services;
        await chat.RetryComposerAsync();
        Check("shared Reconnect retires the image receipt without observing or resending", !controller.Busy && conversation.Pending == null && !controller.GameReady &&
            controller.Games?.Current == null && browser.UserCalls == calls && browser.Sends == sends && browser.Services == 0 && connection.Services == services + 1 && !response.IsVisible);
        await controller.AttachAsync(processes.Process);
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target);
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        await Open(); owner.ImageCommand("AttachScreenshot", false); browser.Pause = true; browser.Release = new();
        var streaming = chat.SendComposerAsync(); owner.CloseChat();
        for (int i = 0; i < 100 && !streaming.IsCompleted && conversation.History.LastOrDefault()?.Response != "First increment"; i++) await Task.Delay(10);
        Check("a newly captured image starts exactly one active stream after reattachment", controller.Busy && browser.Sends == sends + 1 && browser.UserCalls == calls + 1);
        sends = browser.Sends;
        Check("fresh image response streams into notification", response.IsVisible && conversation.History.Last().Response == "First increment");
        Call("OnHotkey", 2, game.Handle); chat.UpdateLayout();
        var history = (ChatHistoryView)typeof(ChatOverlay).GetField("history", flags)!.GetValue(chat)!;
        // History images now load asynchronously; do not mistake their fox placeholders
        // or not-yet-loaded Image controls for the submitted screenshot pixels.
        for (int i = 0; i < 40 && !MemorySelfTest.Visuals(history).OfType<HistoryImageSlot>().Any(slot => slot.ShowingImage); i++) {
            await Task.Delay(20); chat.UpdateLayout();
        }
        var thumbnails = MemorySelfTest.Visuals(history).OfType<HistoryImageSlot>().Where(slot => slot.ShowingImage)
            .SelectMany(MemorySelfTest.Visuals).OfType<System.Windows.Controls.Image>().Where(image => image.IsVisible && image.Source != null).ToArray();
        Check("chat displays resident screenshot thumbnails fitted within its viewport", thumbnails.Length <= conversation.History.Count(t => t.ImageBytes != null) &&
            thumbnails.Length > 0 && thumbnails.All(thumbnail => thumbnail.Source != null && thumbnail.ActualWidth <= history.ActualWidth && thumbnail.ActualHeight <= 300));
        Render(chat, Path.Combine(directory, "stage5-image-history.png"));
        conversation.Draft = "Next draft\nSecond line";
        owner.CloseChat();
        Check("image response keeps chat-notification transitions and main draft", response.IsVisible && conversation.Draft.Contains("Second line") && browser.Sends == sends);
        browser.Release.TrySetResult(true); await streaming;
        Check("image response completes after preview disposal", conversation.History.Last().Complete && conversation.Pending == null);
        browser.Pause = false;
        await Open(); sends = browser.Sends;
        var held = owner.ImageField<ScreenshotDraft>("screenshot");
        Check("screenshot identity rejects another chat or target", !held.Matches("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", target) && !held.Matches(Chat, target with { Handle = other.Handle }));
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target with { Handle = other.Handle });
        owner.ImageCommand("AttachScreenshot", false); Check("target change blocks a retained screenshot attachment", browser.Sends == sends && ReferenceEquals(held, owner.ImageField<ScreenshotDraft>("screenshot")));
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, target); Call("TrackVisibility");
        // Render an independent small-display preview so the owner's timer cannot reposition it.
        var small = new ScreenshotPreview { Width = 560, Height = 420, ShowActivated = false };
        small.SetDraft(held); small.Present(true, ""); small.Show(); small.UpdateLayout();
        Render(small, Path.Combine(directory, "stage5-preview-small.png"));
        Check("small preview retains a bounded image and visible actions", small.ActualHeight == 420 && small.ActualWidth == 560);
        small.Close(); owner.ImageCommand("CancelDraft");
        other.Show(); Native.SetForegroundWindow(other.Handle); int oldCaptures = captures;
        await Open(); Check("foreign foreground cannot capture", captures == oldCaptures);
        bool foregroundRejected = false;
        try { ScreenshotCapture.CaptureSdrSource(target, processes); } catch (InvalidOperationException) { foregroundRejected = true; }
        Check("native capture also rejects a foreign foreground", foregroundRejected);
        game.Hide();
        bool hiddenRejected = false;
        try { ScreenshotCapture.CaptureSdrSource(target, processes); } catch (InvalidOperationException) { hiddenRejected = true; }
        Check("hidden native target cannot capture", hiddenRejected);
    }
    static void Render(System.Windows.Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(Point point);
}

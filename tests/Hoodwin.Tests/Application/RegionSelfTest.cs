using System.Reflection;
using System.Windows.Media.Imaging;
using W = System.Windows;
using I = System.Windows.Input;

internal static class RegionSelfTest
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("region: " + name, pass);
        var drag = new RegionDrag(640, 360);
        drag.Begin(new(600, 300));
        Check("reverse drag clamps to physical source edges", drag.End(new(-20, -10)) == new Rectangle(0, 0, 600, 300));
        drag = new(640, 360); drag.Begin(new(10, 10)); drag.Move(new(400, 200)); drag.Cancel();
        Check("cancelled drag cannot finish or restart on stale input", drag.End(new(400, 200)) == null && drag.Finished);
        drag = new(640, 360); drag.Begin(new(10, 10));
        Check("tiny selection is cancellation", drag.End(new(12, 12)) == null);

        using var pixels = new Bitmap(640, 360);
        using (var g = Graphics.FromImage(pixels)) { g.Clear(System.Drawing.Color.MidnightBlue); g.FillRectangle(System.Drawing.Brushes.Orange, 80, 60, 200, 100); }
        using var bytes = new MemoryStream(); pixels.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        var image = new ImageSelection(bytes.ToArray(), "region-fixture.png", "image/png", "fixture");
        foreach (var size in new[] { new Size(3, 4), new Size(4, 3), new Size(4, 4) }) {
            var bounds = new Rectangle(Point.Empty, size);
            drag = new(640, 360);
            drag.Begin(bounds.Location);
            var selected = drag.End(new Point(size.Width, size.Height));
            bool cropped;
            try { new ScreenshotSource(image).Crop(bounds); cropped = true; }
            catch (ArgumentException) { cropped = false; }
            Rectangle? expected = size == new Size(4, 4) ? bounds : null;
            Check($"selection and crop enforce the four-pixel minimum for {size.Width}x{size.Height}", selected == expected && cropped == expected.HasValue);
        }
        var crop = new ScreenshotSource(image).Crop(new(80, 60, 200, 100)).Render(false);
        using (var input = new MemoryStream(crop.Bytes)) using (var decoded = new Bitmap(input))
            Check("crop contains only selected pixels at original resolution", decoded.Size == new Size(200, 100) && decoded.GetPixel(0, 0).ToArgb() == System.Drawing.Color.Orange.ToArgb() && decoded.GetPixel(199, 99).ToArgb() == System.Drawing.Color.Orange.ToArgb());

        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "region-fixture") };
        var store = new SettingsStore(Path.Combine(directory, "region-settings.json"));
        store.Save(new() { ConversationId = chatId });
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "region-user")));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "region-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "region-game.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20), region: new(7, (int)Keys.F23));
        using var game = new Form { Text = "Hoodwin synthetic region target", FormBorderStyle = FormBorderStyle.None, ClientSize = new(640, 360), BackgroundImage = pixels };
        using var other = new Form { Text = "Hoodwin local focus fixture", Size = new(200, 100) };
        using var owner = new OverlayController(controller, processes, _ => { }, (_, _) => new(image), Path.Combine(directory, "region-capture.jsonl"));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T? Field<T>(string name) => (T?)typeof(OverlayController).GetField(name, flags)!.GetValue(owner);
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, new AttachedWindow(game.Handle, processes.Process));
        if (Environment.GetCommandLineArgs().Contains("--wait-for-test-focus")) {
            game.Show(); Native.SetForegroundWindow(game.Handle);
            // Optional explicit activation for desktops that deny background test
            // launches foreground access. This does not change product focus policy.
            await Task.Delay(500);
            var deadline = Environment.TickCount64 + 60000;
            while (Native.GetForegroundWindow() != game.Handle) {
                if (Environment.TickCount64 >= deadline) throw new IOException("Activate the synthetic region target to run the focus-dependent checks.");
                await Task.Delay(50);
            }
            await Task.Delay(200);
        } else await FixtureForeground.ShowAndActivateAsync(game);
        async Task<(Task task, RegionSelection selector)> Open()
        {
            Native.SetForegroundWindow(game.Handle);
            var task = (Task)typeof(OverlayController).GetMethod("OpenCaptureAsync", flags)!.Invoke(owner, [game.Handle, true])!;
            for (int i = 0; i < 40 && owner.ImageField<CaptureOperation>("activeCapture")?.Selector == null && !task.IsCompleted; i++) await Task.Delay(25);
            return (task, owner.ImageField<CaptureOperation>("activeCapture")?.Selector ?? throw new IOException("Selection did not open."));
        }
        RegionDrag Drag(RegionSelection selector) => (RegionDrag)typeof(RegionSelection).GetField("drag", flags)!.GetValue(selector)!;
        var first = await Open();
        // Inspect the first presented frame without input or a test-triggered refresh.
        await Task.Delay(40);
        var initial = new RenderTargetBitmap((int)first.selector.ActualWidth, (int)first.selector.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        initial.Render(first.selector);
        var initialPixel = new byte[4]; initial.CopyPixels(new W.Int32Rect(100, 100, 1, 1), initialPixel, 4, 0);
        var initialPng = new PngBitmapEncoder(); initialPng.Frames.Add(BitmapFrame.Create(initial));
        using (var file = File.Create(Path.Combine(directory, "region-before-input.png"))) initialPng.Save(file);
        Check("first frame shows source at default 50 percent dimming before any mouse input", Math.Abs(initialPixel[2] - 127) <= 1 && initialPixel[1] > 50);
        Drag(first.selector).Begin(new(80, 60)); Drag(first.selector).Move(new(280, 160)); first.selector.CaptureMouse();
        first.selector.Refresh(); first.selector.UpdateLayout(); await Task.Delay(40);
        // Drain native capture movement, then set deterministic fixture geometry.
        Drag(first.selector).Move(new(280, 160)); first.selector.Refresh(); first.selector.UpdateLayout();
        var render = new RenderTargetBitmap((int)first.selector.ActualWidth, (int)first.selector.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        render.Render(first.selector); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(render));
        byte[] selectedPixel = new byte[4], dimmedPixel = new byte[4];
        render.CopyPixels(new W.Int32Rect(100, 100, 1, 1), selectedPixel, 4, 0);
        render.CopyPixels(new W.Int32Rect(400, 200, 1, 1), dimmedPixel, 4, 0);
        using (var file = File.Create(Path.Combine(directory, "region-selection.png"))) png.Save(file);
        Check("render keeps selected pixels bright and dims the surrounding source", selectedPixel[2] == 255 && selectedPixel[1] == 165 && dimmedPixel[0] > 0 && dimmedPixel[0] < 112);
        first.selector.RaiseEvent(new I.KeyEventArgs(I.Keyboard.PrimaryDevice, W.PresentationSource.FromVisual(first.selector), 0, I.Key.Escape) { RoutedEvent = I.Keyboard.PreviewKeyDownEvent });
        first.selector.RaiseEvent(new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, 0, I.MouseButton.Left) { RoutedEvent = I.Mouse.PreviewMouseUpEvent });
        await first.task;
        Check("Esc during capture releases mouse and ignores later release without preview", await first.selector.Result == null && !first.selector.IsMouseCaptured && !owner.ImageField<ScreenshotPreview>("preview")!.IsVisible && browser.Sends == 0);

        var second = await Open(); Drag(second.selector).Begin(new(80, 60)); second.selector.EndDrag(new(280, 160)); await second.task;
        var draft = owner.ImageField<ScreenshotDraft>("screenshot");
        Check("selection hands cropped memory to existing preview without Send", draft?.Image.Source == "region" && owner.ImageField<ScreenshotPreview>("preview")!.IsVisible && browser.Sends == 0);
        owner.ImageCommand("CancelDraft");
        var moved = await Open();
        var gameBounds = game.Bounds;
        var timer = Field<System.Windows.Forms.Timer>("timer")!;
        timer.Stop();
        game.Left += 30;
        try {
            await moved.task.WaitAsync(TimeSpan.FromSeconds(2));
            Check("moving the game cancels the frozen selection without polling or opening preview",
                await moved.selector.Result == null && !moved.selector.IsVisible && !owner.ImageField<ScreenshotPreview>("preview")!.IsVisible && browser.Sends == 0);
        } finally { game.Bounds = gameBounds; timer.Start(); }
        var off = await Open(); controller.SetOverlay(false); await off.task;
        Check("Overlay Off cancels selection and releases temporary image", await off.selector.Result == null && owner.ImageField<CaptureOperation>("activeCapture") == null && owner.ImageField<ScreenshotDraft>("screenshot") == null && !off.selector.IsVisible);
        controller.SetOverlay(true);
        var switched = await Open(); other.Show(); Native.SetForegroundWindow(other.Handle); await switched.task;
        Check("Alt+Tab cancellation never opens preview or sends", await switched.selector.Result == null && !owner.ImageField<ScreenshotPreview>("preview")!.IsVisible && browser.Sends == 0);
    }
}

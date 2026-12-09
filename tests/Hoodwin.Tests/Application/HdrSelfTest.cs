using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using C = System.Windows.Controls;

internal static class HdrSelfTest
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    internal static HdrFrame Fixture(Func<int, Vector3> value, int width = 100, int height = 100)
    {
        var values = new Half[width * height * 4];
        for (int i = 0; i < width * height; i++) {
            var v = value(i); values[i * 4] = (Half)v.X; values[i * 4 + 1] = (Half)v.Y; values[i * 4 + 2] = (Half)v.Z; values[i * 4 + 3] = (Half)1;
        }
        return new(MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), width, height, new() { Format = 10, ColorSpace = 12, SdrWhiteNits = 240 });
    }
    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool ok) => check("HDR: " + name, ok);
        var scene = Fixture(i => i < 8000 ? new(.05f, .1f, .2f) : new Vector3(6));
        var hash = SHA256.HashData(scene.Bytes);
        var white = Fixture(i => i < 2000 ? new(.05f, .1f, .2f) : new Vector3(6));
        Check("accepted highlight meter keeps -2 EV across bright-area coverage", Math.Abs(scene.AutoExposure.Ev + 2) < .002 && Math.Abs(white.AutoExposure.Ev + 2) < .002);
        Check("black stays black and correction is bounded", Fixture(_ => Vector3.Zero).AutoExposure.Ev == 0 && Fixture(_ => new Vector3(30000)).AutoExposure.Ev == -6);
        var outliers = Fixture(i => i < 9900 ? new Vector3(6) : new Vector3(10000));
        Check("brightest one percent does not drive exposure", Math.Abs(outliers.AutoExposure.Ev + 2) < .002);
        using var full = scene.Render(true);
        using var cropped = scene.Crop(new(20, 20, 50, 70)).Render(true);
        Check("raw crop keeps full-scene metering and corrected pixels", Enumerable.Range(0, 70).All(y => Enumerable.Range(0, 50).All(x => cropped.GetPixel(x, y) == full.GetPixel(x + 20, y + 20))));
        using var off = scene.Render(false);
        using var restored = scene.Render(true);
        Check("off/on restores exact corrected pixels without mutating FP16", hash.SequenceEqual(SHA256.HashData(scene.Bytes)) && full.GetPixel(0, 90) != off.GetPixel(0, 90) && Enumerable.Range(0, 100).All(y => restored.GetPixel(30, y) == full.GetPixel(30, y)));
        using var sdrPixels = new Bitmap(16, 16);
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) sdrPixels.SetPixel(x, y, Color.FromArgb(x * 17, y * 17, (x + y) * 8));
        var sdr = new ScreenshotSource(ScreenshotEncoding.SelectionSource(sdrPixels));
        using var onStream = new MemoryStream(sdr.Render(true).Bytes);
        using var offStream = new MemoryStream(sdr.Render(false).Bytes);
        using var sdrOn = new Bitmap(onStream); using var sdrOff = new Bitmap(offStream);
        Check("SDR correction bypass preserves every original channel", Enumerable.Range(0, 16).All(y => Enumerable.Range(0, 16).All(x => sdrPixels.GetPixel(x, y) == sdrOn.GetPixel(x, y) && sdrOn.GetPixel(x, y) == sdrOff.GetPixel(x, y))));
        var store = new SettingsStore(Path.Combine(directory, "hdr-settings.json"));
        Check("old or missing settings default to correction off", !store.Load().HdrCorrectionEnabled);
        using var controller = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store);
        await controller.StartAsync();
        using var settings = new PreferencesForm(controller);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var setting = LauncherChecks.PreferencesContent(settings).Hdr;
        setting.IsChecked = true;
        Check("Preferences HDR checkbox persists immediately", controller.Settings.HdrCorrectionEnabled && store.Load().HdrCorrectionEnabled);
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "hdr-fixture") };
        using var owner = new OverlayController(controller, processes, _ => { });
        var source = new ScreenshotSource(scene);
        var draft = new ScreenshotDraft(source.Render(true), "fixture", new(IntPtr.Zero, processes.Process), source, correction: true);
        typeof(OverlayController).GetField("screenshot", flags)!.SetValue(owner, draft);
        var preview = (ScreenshotPreview)typeof(OverlayController).GetField("preview", flags)!.GetValue(owner)!;
        preview.SetDraft(draft);
        var toggle = (C.CheckBox)typeof(ScreenshotPreview).GetField("correction", flags)!.GetValue(preview)!;
        preview.SetCorrection(true, false);
        byte[] encoded = draft.Image.Bytes;
        toggle.IsChecked = false;
        toggle.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        async Task Settle() {
            for (int i = 0; i < 200 && (bool)typeof(OverlayController).GetField("correcting", flags)!.GetValue(owner)!; i++) await Task.Delay(10);
        }
        await Settle();
        Check("preview checkbox updates retained frame and shared persisted setting", !draft.HdrCorrection && !store.Load().HdrCorrectionEnabled && setting.IsChecked == false && !draft.Image.Bytes.SequenceEqual(encoded) && ReferenceEquals(draft.Source, source));
        setting.IsChecked = true; await Settle();
        Check("settings checkbox refreshes the same retained preview", draft.HdrCorrection && toggle.IsChecked == true && draft.Image.Bytes.SequenceEqual(encoded) && ReferenceEquals(draft.Source, source));
        var transferred = draft.Image;
        typeof(OverlayController).GetMethod("ReleaseScreenshot", flags)!.Invoke(owner, null);
        setting.IsChecked = false; await Settle();
        Check("transferred payload is frozen and no longer retains raw source", draft.HdrCorrection && transferred.Bytes.SequenceEqual(encoded) && draft.Source == null && !toggle.IsEnabled);
        preview.SetDraft(null);
    }
    internal static async Task RunCaptureAsync(string directory, Action<string, bool> check)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const string chat = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "hdr-native-fixture") };
        var store = new SettingsStore(Path.Combine(directory, "hdr-native-settings.json"));
        store.Save(new() { ConversationId = chat });
        using var controller = ControllerFixture.Create(browser, store,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "hdr-native-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "hdr-native-game.json")),
            conversation: new UserConversation(browser, Path.Combine(directory, "hdr-native-user.json")));
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20), region: new(7, (int)Keys.F23));
        using var game = new Form { Text = "Hoodwin local HDR capture fixture", FormBorderStyle = FormBorderStyle.None, ClientSize = new(640, 360), BackColor = Color.CornflowerBlue };
        using var owner = new OverlayController(controller, processes, _ => { }, diagnosticsPath: Path.Combine(directory, "hdr-native-capture.jsonl"));
        T? Field<T>(string name) => (T?)typeof(OverlayController).GetField(name, flags)!.GetValue(owner);
        Task Open(bool region) => (Task)typeof(OverlayController).GetMethod("OpenCaptureAsync", flags)!.Invoke(owner, [game.Handle, region])!;
        void Cancel() => typeof(OverlayController).GetMethod("CancelScreenshot", flags)!.Invoke(owner, null);
        await FixtureForeground.ShowAndActivateAsync(game);
        // Model recording controls inside the captured client using a fixture-owned protected window.
        var overlayArea = new Rectangle(90, 80, 60, 40);
        using var recordingControls = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Bounds = game.RectangleToScreen(overlayArea), BackColor = Color.Magenta };
        const uint displayOnMonitorOnly = 1;
        if (!SetWindowDisplayAffinity(recordingControls.Handle, displayOnMonitorOnly))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        recordingControls.Show(game);
        await FixtureForeground.ShowAndActivateAsync(game);
        game.Refresh(); recordingControls.Refresh(); ScreenshotCapture.DwmFlush();
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, new AttachedWindow(game.Handle, processes.Process));
        bool hdr = HdrNative.RequiresHdr(Native.ClientBounds(game.Handle)!.Value);
        await Open(false);
        var draft = Field<ScreenshotDraft>("screenshot");
        check("HDR native: full capture retains source with correction off and opens preview", draft?.Source != null && draft.Source.IsHdr == hdr && !draft.HdrCorrection && Field<ScreenshotPreview>("preview")!.IsVisible);
        controller.SetHdrCorrection(true);
        for (int i = 0; i < 300 && Field<bool>("correcting"); i++) await Task.Delay(10);
        check("HDR native: captured draft corrects without recapture", draft!.HdrCorrection && draft.Source != null && browser.Sends == 0);
        using (var imageStream = new MemoryStream(draft.Image.Bytes)) using (var captured = new Bitmap(imageStream)) {
            var center = captured.GetPixel(captured.Width / 2, captured.Height / 2);
            check("HDR native: corrected payload contains the blue fixture, not a blank frame", center.B > center.R && center.G > center.R && center.B > 100);
            var masked = captured.GetPixel(overlayArea.Left + overlayArea.Width / 2, overlayArea.Top + overlayArea.Height / 2);
            check("A full capture with monitor-only recording controls preserves the OS mask", masked.R == 0 && masked.G == 0 && masked.B == 0);
        }
        var preview = Field<ScreenshotPreview>("preview")!;
        await Task.Delay(80); // Allow WPF to present the newly decoded image before layout evidence.
        preview.UpdateLayout();
        var render = new System.Windows.Media.Imaging.RenderTargetBitmap((int)preview.ActualWidth, (int)preview.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        render.Render(preview);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(render));
        using (var file = File.Create(Path.Combine(directory, "hdr-preview-layout.png"))) png.Save(file);
        Cancel(); game.Activate(); Native.SetForegroundWindow(game.Handle);
        var selecting = Open(true);
        for (int i = 0; i < 300 && Field<CaptureOperation>("activeCapture")?.Selector == null && !selecting.IsCompleted; i++) await Task.Delay(20);
        var selector = Field<CaptureOperation>("activeCapture")?.Selector ?? throw new IOException("Native region selection did not open.");
        var drag = (RegionDrag)typeof(RegionSelection).GetField("drag", flags)!.GetValue(selector)!;
        drag.Begin(new(50, 60)); selector.EndDrag(new(250, 160)); await selecting;
        var selected = Field<ScreenshotDraft>("screenshot");
        using var stream = new MemoryStream(selected!.Image.Bytes); using var pixels = new Bitmap(stream);
        check("HDR native: region retains cropped raw source and applies saved correction", selected.Source != null && selected.Source.IsHdr == hdr && selected.HdrCorrection && pixels.Size == new Size(200, 100) && selected.Image.Source == "region" && browser.Sends == 0);
        var regionMask = pixels.GetPixel(overlayArea.Left + overlayArea.Width / 2 - 50, overlayArea.Top + overlayArea.Height / 2 - 60);
        check("A region capture with monitor-only recording controls preserves the OS mask", regionMask.R == 0 && regionMask.G == 0 && regionMask.B == 0);
        Cancel();
        check("HDR native: Cancel releases the retained draft", Field<ScreenshotDraft>("screenshot") == null);
    }
}

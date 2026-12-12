using W = System.Windows;
using C = System.Windows.Controls;
using B = System.Windows.Media.Imaging;

internal static class ScrollSelfTest
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        await RestoredHistoryAsync(directory, check);
        if (Environment.GetCommandLineArgs().Contains("--native-session")) return;
        await StreamScrollFrames.RunAsync(directory, check);
        await OpenClawStreamPresentationChecks.RunAsync(directory, check);
        await ShortHistoryPagesAsync(directory, check);
        void Check(string name, bool pass) => check("auto-scroll: " + name, pass);
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var setup = new Stage3SelfTest.FakeBrowser(); var transport = new StreamingBrowser();
        var store = new SettingsStore(Path.Combine(directory, "scroll-settings.json")); store.Save(new() { ConversationId = chatId });
        var user = new UserConversation(transport, TestProfile.Create(Path.Combine(directory, "scroll-user")));
        var processes = new Stage3SelfTest.FakeProcesses();
        using var controller = ControllerFixture.Create(setup, store, conversation: user,
            services: new ServiceCoordinator(setup, Path.Combine(directory, "scroll-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "scroll-games.json")));
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        for (int i = 0; i < 60; i++) user.Buffer.Add(new("seed-" + i, chatId, "Earlier question " + i) { Complete = true, Response = string.Join("\n", Enumerable.Repeat("Earlier response line", 12)) });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        Task? sending = null;
        try {
            window.Show(); window.UpdateLayout();
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            var checkbox = MemorySelfTest.Visuals(window).OfType<C.CheckBox>().Single(c => Equals(c.Content, "Auto-scroll"));
            var send = MemorySelfTest.Visuals(window).OfType<C.Button>().Single(b => b.Content?.ToString()?.StartsWith("Send ") == true);
            async Task Tail() {
                for (int i = 0; i < 40; i++) { await Task.Delay(20); window.UpdateLayout(); if (scroll.ScrollableHeight - scroll.VerticalOffset < 2) return; }
            }
            async Task ReadOlder() { list.ReadTurn(user.History[0]); window.UpdateLayout(); await Task.Delay(80); window.UpdateLayout(); }
            await Tail();
            Check("checkbox defaults on and sits left of the send button", checkbox.IsChecked == true && checkbox.TransformToAncestor(window).Transform(new W.Point()).X < send.TransformToAncestor(window).Transform(new W.Point()).X);
            await ReadOlder();
            sending = controller.SendTextAsync("New message from an older reading position"); await Tail();
            Check("sending returns to the final line while enabled", transport.Sends == 1 && controller.Busy && scroll.ScrollableHeight - scroll.VerticalOffset < 2);
            await ReadOlder();
            transport.Progress!(string.Join("\n", Enumerable.Range(0, 100).Select(i => "Streamed line " + i))); await Tail();
            Check("a streamed increment resumes following after manual scrolling", checkbox.IsChecked == true && scroll.ScrollableHeight - scroll.VerticalOffset < 2);
            transport.Finish.TrySetResult(true); await sending;
            checkbox.IsChecked = false; await ReadOlder(); var offset = scroll.VerticalOffset;
            sending = controller.SendTextAsync("Send with auto-scroll disabled"); await Task.Delay(80); window.UpdateLayout();
            Check("disabled auto-scroll preserves position on send", Math.Abs(scroll.VerticalOffset - offset) < 2);
            transport.Progress!(string.Join("\n", Enumerable.Repeat("More streamed text while reading earlier content", 100)));
            await Task.Delay(80); window.UpdateLayout();
            Check("disabled auto-scroll preserves position during streaming", Math.Abs(scroll.VerticalOffset - offset) < 2);
            transport.Finish.TrySetResult(true); await sending;
            window.Hide(); window.Show(); window.UpdateLayout(); await Task.Delay(80);
            Check("off preference persists and survives hiding the chat", !store.Load().ChatAutoScrollEnabled && checkbox.IsChecked == false && Math.Abs(scroll.VerticalOffset - offset) < 2);
            checkbox.IsChecked = true; await Tail();
            Check("reenabling goes to the last line and saves the preference", store.Load().ChatAutoScrollEnabled && scroll.ScrollableHeight - scroll.VerticalOffset < 2);
            checkbox.IsChecked = false; await ReadOlder();
            sending = controller.SendTextAsync("Reenable while receiving a formatted answer");
            await Task.Delay(40);
            transport.Progress!(new ResponseContent(MarkdownSelfTest.Sample, [], Markdown: true));
            checkbox.IsChecked = true; await Task.Delay(180); await Tail();
            var finalText = MarkdownSelfTest.Sample + "\n\n" + string.Join("\n\n", Enumerable.Range(0, 30).Select(i => $"**Final paragraph {i}** with *formatted* text."));
            transport.Progress!(new ResponseContent(finalText, [], GenerationComplete: true, Markdown: true));
            transport.Finish.TrySetResult(true); await sending;
            await Task.Delay(250); await Tail();
            var last = user.History.Last();
            int blankFrames = 0, visibleFrames = 0;
            double maximumDrift = 0;
            var frames = new List<object>();
            for (int step = 0; step < 28; step++) {
                var body = MemorySelfTest.Visuals(list).OfType<RichResponseText>().LastOrDefault();
                body?.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent });
                window.UpdateLayout();
                var anchor = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(view => view.DataContext == last);
                double? y = anchor?.TranslatePoint(new(), list).Y;
                for (int frame = 0; frame < 8; frame++) {
                    await Task.Delay(20); window.UpdateLayout();
                    var view = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(view => view.DataContext == last);
                    if (view == null) continue;
                    double top = view.TranslatePoint(new(), list).Y;
                    if (top >= list.ActualHeight || top + view.ActualHeight <= 0) continue;
                    var text = MemorySelfTest.Visuals(view).OfType<RichResponseText>().FirstOrDefault();
                    visibleFrames++;
                    if (text == null || text.Text.Length == 0) blankFrames++;
                    if (y != null) maximumDrift = Math.Max(maximumDrift, Math.Abs(top - y.Value));
                    frames.Add(new { step, frame, top, height = view.ActualHeight, textLength = text?.Text.Length, offset = scroll.VerticalOffset,
                        viewId = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(view), realized = list.RealizedCount });
                }
            }
            File.WriteAllText(Path.Combine(directory, "stream-toggle-scroll.json"), System.Text.Json.JsonSerializer.Serialize(new { blankFrames, visibleFrames, maximumDrift, frames }));
            Check("reenabling during streaming keeps completed rich text visible while scrolling to earlier messages", visibleFrames > 0 && blankFrames == 0 && maximumDrift < 3);
            var bitmap = new B.RenderTargetBitmap(620, 660, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(window);
            var encoder = new B.PngBitmapEncoder(); encoder.Frames.Add(B.BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, "chat-auto-scroll.png")); encoder.Save(file);
        } finally { transport.Finish.TrySetResult(true); if (sending != null) await sending; window.Close(); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowRgnBox(IntPtr window, out Rectangle bounds);

    internal static bool IsPresentationClipped(ChatOverlay window)
    {
        const int emptyRegion = 1;
        return GetWindowRgnBox(window.Handle, out _) == emptyRegion;
    }

    static async Task RestoredHistoryAsync(string directory, Action<string, bool> check)
    {
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        foreach (bool enabled in new[] { false, true }) {
            var root = Path.Combine(directory, "restored-" + enabled); Directory.CreateDirectory(root);
            var browser = new Stage3SelfTest.FakeBrowser();
            var store = new SettingsStore(Path.Combine(root, "settings.json"));
            store.Save(new() { ConversationId = chatId, SaveHistoryEnabled = true, ChatAutoScrollEnabled = enabled });
            var user = new UserConversation(browser, TestProfile.Create(root));
            var processes = new Stage3SelfTest.FakeProcesses();
            using var controller = ControllerFixture.Create(browser, store, conversation: user,
                services: new ServiceCoordinator(browser, Path.Combine(root, "service.json")),
                games: new GameSessions(processes, Path.Combine(root, "games.json")));
            await controller.StartAsync();
            var bitmap = B.BitmapSource.Create(64, 48, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[64 * 48 * 4], 64 * 4);
            var encoder = new B.PngBitmapEncoder(); encoder.Frames.Add(B.BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream(); encoder.Save(bytes);
            for (int i = 0; i < 24; i++) user.Buffer.Add(new("restored-" + i, chatId, "Saved question " + i) {
                Complete = true, ResponseMarkdown = true, Response = MarkdownSelfTest.Sample + "\n\nLast paragraph " + i,
                ResponseImages = i == 23 ? [new("saved-image", "ready", bytes.ToArray())] : []
            });
            await user.EndSessionAsync();
            // Keep pixels waiting while the restored text and reserved image slot settle.
            await user.Buffer.Images.SetLimitAsync(1);
            bool nativeSession = Environment.GetCommandLineArgs().Contains("--native-session");
            using var background = nativeSession ? new Form { StartPosition = FormStartPosition.Manual,
                Location = new(90, 90), Size = new(1000, 1000), BackColor = Color.DarkSlateBlue,
                FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false } : null;
            background?.Show();
            var window = new ChatOverlay(controller) { ShowActivated = false, Left = nativeSession ? 100 : -2000, Top = 100 };
            try {
                // Exercise both a hidden first opening and restoration completing after Show.
                if (enabled) window.Show();
                await controller.AttachAsync(processes.Process);
                int initialResident = user.History.Count(t => t.TextResident);
                window.Show(); window.UpdateLayout();
                var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
                var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
                var checkbox = MemorySelfTest.Visuals(window).OfType<C.CheckBox>().Single(c => Equals(c.Content, "Auto-scroll"));
                async Task Settle() {
                    double extent = -1; int stable = 0;
                    for (int i = 0; i < 100; i++) {
                        await Task.Delay(20); window.UpdateLayout();
                        stable = extent == scroll.ExtentHeight && !MemorySelfTest.Visuals(list).OfType<TurnView>().Any(v => v.HasPendingContent) ? stable + 1 : 0;
                        extent = scroll.ExtentHeight;
                        if (i >= 10 && stable >= 5 && !list.NeedsInitialPresentation && !IsPresentationClipped(window)) return;
                    }
                    throw new InvalidOperationException($"Restored history layout did not settle (initial={list.NeedsInitialPresentation}, " +
                        $"clipped={IsPresentationClipped(window)}, offset={scroll.VerticalOffset:F1}/{scroll.ScrollableHeight:F1}).");
                }
                await Settle();
                bool placedBeforePixels = scroll.ScrollableHeight - scroll.VerticalOffset < 2 && MemorySelfTest.Visuals(list).OfType<HistoryImageSlot>().Any(slot => slot.ShowingPlaceholder);
                await user.Buffer.Images.SetLimitAsync(80L * 1024 * 1024); await Settle();
                check($"restored history: first opening reaches rich/image tail with auto-scroll {enabled} " +
                    $"(beforePixels={placedBeforePixels}, resident={user.History.Count(t => t.TextResident)}, offset={scroll.VerticalOffset:F1}/{scroll.ScrollableHeight:F1})",
                    placedBeforePixels && (enabled || initialResident == 0) && list.Items.Count == 10 && user.History.Count(t => t.TextResident) == 10 && user.History.Count == 24 && scroll.ScrollableHeight > 0 && scroll.ScrollableHeight - scroll.VerticalOffset < 2 &&
                    checkbox.IsChecked == enabled && store.Load().ChatAutoScrollEnabled == enabled &&
                    MemorySelfTest.Visuals(list).OfType<HistoryImageSlot>().Any(slot => slot.ShowingImage) && list.RealizedCount < 12);
                // A new game session reuses the same window and virtualizing panel.
                list.ReadTurn(user.History[17]); await Settle();
                string CaptureNative(string? name) {
                    if (!nativeSession) return "";
                    var origin = list.PointToScreen(new(0, 0));
                    var end = list.PointToScreen(new(list.ActualWidth, list.ActualHeight));
                    using var image = new Bitmap((int)Math.Round(end.X - origin.X), (int)Math.Round(end.Y - origin.Y));
                    using (var graphics = Graphics.FromImage(image)) graphics.CopyFromScreen((int)origin.X, (int)origin.Y, 0, 0, image.Size);
                    using var encoded = new MemoryStream(); image.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
                    if (name != null) File.WriteAllBytes(Path.Combine(root, name + ".png"), encoded.ToArray());
                    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encoded.ToArray()));
                }
                var oldPixels = CaptureNative("older-native");
                var nativeFrames = new List<string>();
                window.Hide(); await Task.Delay(100);
                await user.EndSessionAsync();
                processes.Process = new(101, 2, "fixture-game");
                await controller.AttachAsync(processes.Process);
                var sessionFrames = new List<object>();
                int missingTail = 0; double maxTailGap = 0;
                EventHandler sampleSession = (_, _) => {
                    // A restored page starts reading on Show. While its HWND has an
                    // empty native region, its WPF preparation frames are not displayed.
                    if (!list.IsVisible || IsPresentationClipped(window)) return;
                    var row = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, user.History.Last()));
                    bool ready = row != null && !row.NeedsPresentation && !row.HasPendingContent;
                    if (!ready) missingTail++;
                    double gap = ready ? row!.TranslatePoint(new(), list).Y + row.ActualHeight - list.ActualHeight : 0;
                    maxTailGap = Math.Max(maxTailGap, Math.Abs(gap));
                    sessionFrames.Add(new { ready, gap, offset = scroll.VerticalOffset, extent = scroll.ExtentHeight });
                    if (nativeSession) nativeFrames.Add(CaptureNative(null));
                };
                try {
                    window.Show();
                    sampleSession(null, EventArgs.Empty);
                    CaptureNative("show-native");
                    System.Windows.Media.CompositionTarget.Rendering += sampleSession;
                    await Settle();
                    CaptureNative("tail-native");
                } finally { System.Windows.Media.CompositionTarget.Rendering -= sampleSession; }
                File.WriteAllText(Path.Combine(root, "new-session-frames.json"), System.Text.Json.JsonSerializer.Serialize(sessionFrames));
                check($"restored history: reused window starts the next F8 session at the tail in every frame with auto-scroll {enabled} (missing={missingTail}, gap={maxTailGap:F2})",
                    sessionFrames.Count > 0 && missingTail == 0 && maxTailGap < 2 && checkbox.IsChecked == enabled);
                if (nativeSession) {
                    var finalPixels = CaptureNative(null);
                    File.WriteAllText(Path.Combine(root, "native-session.json"), System.Text.Json.JsonSerializer.Serialize(new { oldPixels, finalPixels, nativeFrames }));
                    check($"restored history: native pixels never expose the previous session with auto-scroll {enabled}",
                        nativeFrames.Count > 0 && nativeFrames.All(frame => frame != oldPixels) && nativeFrames.Contains(finalPixels));
                    // A close before the prepared frame must cancel both reveal and focus.
                    list.ReadTurn(user.History[17]); await Settle(); window.Hide();
                    await user.EndSessionAsync();
                    processes.Process = new(102, 3, "fixture-game");
                    bool attachedAgain = await controller.AttachAsync(processes.Process);
                    window.Show();
                    window.FocusComposer(); window.Hide(); await Task.Delay(100);
                    check($"restored history: closing during native preparation prevents a late reveal with auto-scroll {enabled}",
                        attachedAgain && !window.IsVisible && !Native.IsWindowVisible(window.Handle));
                    window.Show(); await Settle();
                    check($"restored history: canceled preparation can reopen at the tail with auto-scroll {enabled}",
                        window.IsVisible && Native.IsWindowVisible(window.Handle) && scroll.ScrollableHeight - scroll.VerticalOffset < 2);
                    continue;
                }
                if (enabled) continue;
                var lastRestored = user.History.Last();
                double? TailY() => MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, lastRestored))?.TranslatePoint(new(), list).Y;
                var tailY = TailY();
                var placementTrace = $"initial={list.NeedsInitialPresentation}, before={tailY:F2}";
                user.Buffer.Add(new("later", chatId, "Later synthetic content") { Complete = true, Response = MarkdownSelfTest.Sample });
                user.RefreshPresentation(); await Settle();
                placementTrace += $", after={TailY():F2}, gap={scroll.ScrollableHeight - scroll.VerticalOffset:F2}, initial={list.NeedsInitialPresentation}";
                // Virtualization can revise the estimated absolute offset while retaining
                // the same visible row. Compare its visual anchor, not that estimate.
                // The new unrealized row has an estimated height. Require a stable
                // visible anchor and separation from the tail, not a specific estimate.
                bool initialPlacementEnded = tailY != null && TailY() is { } afterY && Math.Abs(afterY - tailY.Value) < 2 && scroll.ScrollableHeight - scroll.VerticalOffset > 2;
                var boundary = user.History[14]; list.ReadTurn(boundary); await Settle();
                double? BoundaryY() => MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, boundary))?.TranslatePoint(new(), list).Y;
                scroll.ScrollToTop();
                window.UpdateLayout(); await Settle();
                var beforePageY = BoundaryY();
                int beforeCount = list.Items.Count;
                list.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120) {
                    RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent
                });
                await Settle();
                check($"restored history: older page keeps the visible text anchor (before={beforePageY:F2}, after={BoundaryY():F2})",
                    beforeCount < user.History.Count && list.Items.Count == Math.Min(beforeCount + DurableHistory.PageSize, user.History.Count) &&
                    beforePageY != null && BoundaryY() is { } pageY && Math.Abs(pageY - beforePageY.Value) < 2 && user.History.Count(t => t.TextResident) >= 11);
                list.ReadTurn(user.History[12]); await Settle(); var offset = scroll.VerticalOffset;
                window.Hide(); window.Show(); window.UpdateLayout(); await Settle();
                user.RefreshPresentation(); await Settle();
                check($"restored history: initial placement ends and later reopen retains the older reading position ({placementTrace}, ended={initialPlacementEnded}, offset={offset:F2}, reopened={scroll.VerticalOffset:F2}, bottom={scroll.ScrollableHeight:F2}, resident={user.History.Count(t => t.TextResident)})", initialPlacementEnded && Math.Abs(scroll.VerticalOffset - offset) < 2 && scroll.ScrollableHeight - offset > 100);
                using var settingsShortcuts = new OverlayHotkeys();
                using var settings = new PreferencesForm(controller, settingsShortcuts);
                var option = LauncherChecks.PreferencesContent(settings).AutoScroll;
                option.IsChecked = true; await Settle();
                check("auto-scroll: global control synchronizes chat and saves the existing preference", checkbox.IsChecked == true && store.Load().ChatAutoScrollEnabled && scroll.ScrollableHeight - scroll.VerticalOffset < 2);
                window.Hide(); checkbox.IsChecked = false;
                using var reopenedSettings = new PreferencesForm(controller, settingsShortcuts);
                window.Show(); await Settle();
                check("auto-scroll: chat synchronizes existing and newly opened settings and persists off", option.IsChecked == false && LauncherChecks.PreferencesContent(reopenedSettings).AutoScroll.IsChecked == false && !new SettingsStore(Path.Combine(root, "settings.json")).Load().ChatAutoScrollEnabled && checkbox.IsChecked == false);
            } finally { window.Close(); }
        }
    }
    internal static async Task ShortHistoryPagesAsync(string directory, Action<string, bool> check)
    {
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var root = Path.Combine(directory, "short-pages"); Directory.CreateDirectory(root);
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = chatId, SaveHistoryEnabled = true, ChatAutoScrollEnabled = false });
        var user = new UserConversation(browser, TestProfile.Create(root));
        using var controller = ControllerFixture.Create(browser, store, conversation: user);
        await controller.StartAsync();
        for (int i = 0; i < 40; i++) user.Buffer.Add(new("short-" + i, chatId, "Q " + i) { Complete = true, Response = "A " + i });
        await user.EndSessionAsync(); await user.BeginSessionAsync();
        int initialResident = user.History.Count(t => t.TextResident);
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000, Height = 1600 };
        try {
            window.Show(); window.UpdateLayout();
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            for (int i = 0; i < 60; i++) { await Task.Delay(20); window.UpdateLayout(); }
            int resident = user.History.Count(t => t.TextResident);
            check($"restored history: a tall viewport opens with just the configured ten turns (resident={resident})",
                initialResident == 0 && resident == 10 && list.Items.Count == 10 && scroll.ScrollableHeight - scroll.VerticalOffset < 2 &&
                !MemorySelfTest.Visuals(list).OfType<TurnView>().Any(v => v.NeedsPresentation && v.TranslatePoint(new(), list).Y >= 0 && v.TranslatePoint(new(), list).Y < list.ActualHeight));
            scroll.ScrollToTop(); window.UpdateLayout();
            var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120) {
                RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent
            };
            list.RaiseEvent(wheel);
            for (int i = 0; i < 40; i++) { await Task.Delay(10); window.UpdateLayout(); }
            check("scrolling up admits one older page while the archive retains all forty",
                list.Items.Count == 17 && user.History.Count == 40 && ((ChatTurn)list.Items[0]).Id == "short-23");
            bool OlderQuestionVisible() => MemorySelfTest.Visuals(list).OfType<SelectableHistoryText>()
                .Any(t => t.Text == "Q 25" && t.TranslatePoint(new(), list).Y >= 0 &&
                    t.TranslatePoint(new(), list).Y + t.ActualHeight <= list.ActualHeight);
            for (int i = 0; i < 40 && !OlderQuestionVisible(); i++) {
                var nextWheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120) {
                    RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent
                };
                scroll.RaiseEvent(nextWheel);
                nextWheel.RoutedEvent = System.Windows.Input.Mouse.MouseWheelEvent;
                scroll.RaiseEvent(nextWheel);
                await Task.Delay(30); window.UpdateLayout();
            }
            check($"scrolling into the older page renders its saved text without hydrating the rest of the feed " +
                $"(shown={list.Items.Count}, loaded={user.History.Count(t => t.TextResident)}, offset={scroll.VerticalOffset:F1}/{scroll.ScrollableHeight:F1})",
                OlderQuestionVisible() &&
                user.History.Count(t => t.TextResident) == 17 && !user.History[0].TextResident);
            window.Hide();
            var oldest = user.History[0]; var source = oldest.ArchiveSource!;
            var file = Path.Combine(user.Archive.Root, source.Entry.Folder, "turn.json");
            var original = await File.ReadAllTextAsync(file); await File.WriteAllTextAsync(file, "{broken");
            bool failed = false;
            try { await user.Buffer.LoadTextAsync(oldest, CancellationToken.None); } catch (InvalidDataException) { failed = true; }
            await File.WriteAllTextAsync(file, original); await user.Buffer.LoadTextAsync(oldest, CancellationToken.None);
            check("restored history: a damaged deferred page can be retried without losing the active history", failed && oldest.Text == "Q 0" && user.History.Count == 40);
            var stalePage = user.Buffer.LoadTextAsync(user.History.First(t => !t.TextResident), CancellationToken.None);
            await user.ClearSavedHistoryAsync();
            try { await stalePage; } catch (Exception ex) when (ex is IOException or InvalidDataException) { /* Deletion may win the file-read race. */ }
            await user.Buffer.LoadTextAsync(oldest, CancellationToken.None); await user.SessionHistory.SaveHistoryAsync(); await user.BeginSessionAsync();
            check("restored history: clearing discards resident and deferred history without restoring or saving it again",
                await user.SessionHistory.SavedHistorySizeAsync() == 0 && oldest.Text == "" && oldest.ArchiveSource == null && oldest.TextFile == null && user.History.Count == 0 && user.Buffer.Images.Count == 0);
        } finally { window.Close(); }
    }
    internal sealed class StreamingBrowser : IUserBrowser
    {
        public Action<ResponseContent>? Progress;
        public TaskCompletionSource<bool> Finish = new();
        public int Sends;
        public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
        {
            Sends++; Finish = new(); Progress = progress;
            checkpoint(request with { MayHaveSent = true, MessageId = "scroll-" + Sends });
            progress("First streamed line"); await Finish.Task.WaitAsync(token);
            return new(request.ConversationId!, "scroll-" + Sends);
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
    }
}

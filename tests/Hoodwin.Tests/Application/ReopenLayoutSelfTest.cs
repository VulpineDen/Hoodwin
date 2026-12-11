using System.Text.Json;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using D = System.Windows.Documents;

internal static class ReopenLayoutSelfTest
{
    sealed record Frame(double Offset, double RowY, double TextY, double TextOffset, double Height, double Width, double Extent, double Viewport, double RowHeight);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        if (Environment.GetCommandLineArgs().Contains("--paging-saved")) { await SavedPagingAsync(directory, check); return; }
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(directory, "reopen-settings.json")); store.Save(new() { ConversationId = chatId });
        using var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "reopen-user")));
        using var controller = ControllerFixture.Create(browser, store, conversation: conversation);
        await controller.StartAsync();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "reopen-fixture") };
        using var game = new Form { Text = "Hoodwin reopen layout fixture", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Location = new(10, 10), Size = new(1400, 900) };
        using var owner = new OverlayController(controller, processes, _ => { });
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var chat = (ChatOverlay)typeof(OverlayController).GetField("chat", flags)!.GetValue(owner)!;
        ((System.Windows.Forms.Timer)typeof(OverlayController).GetField("timer", flags)!.GetValue(owner)!).Stop();
        void Open() {
            // Exercise the F9 layout sequence without desktop foreground restrictions
            // making the owner's visibility guard hide the local fixture.
            typeof(OverlayController).GetMethod("PositionChat", flags)!.Invoke(owner, null);
            chat.Show(); chat.FocusComposer();
        }
        game.Show(); Native.SetForegroundWindow(game.Handle);
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, new AttachedWindow(game.Handle, processes.Process));
        var evidence = new List<object>();
        var outcomes = new List<(string, bool)>();
        bool savedMode = Environment.GetCommandLineArgs().Contains("--reopen-saved-selftest");
        var savedTurns = new List<ChatTurn>();
        if (savedMode) {
            var privateRoot = Path.Combine(Hoodwin.Tests.ManualProbes.ArtifactsRoot, "private");
            var selected = new SettingsStore(Path.Combine(privateRoot, "settings.json")).Load();
            savedTurns = await Hoodwin.Tests.ManualProbes.ReadSavedTurnsAsync(privateRoot, selected, loadText: true, maximumBytes: 12L * 1024 * 1024);
            if (savedTurns.Count < 2) throw new InvalidOperationException("Two saved turns are required for this read-only reproduction.");
        }
        var bitmap = M.Imaging.BitmapSource.Create(1200, 600, 96, 96, M.PixelFormats.Bgra32, null, new byte[1200 * 600 * 4], 1200 * 4);
        var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
        using var encoded = new MemoryStream(); encoder.Save(encoded); var imageBytes = encoded.ToArray();
        foreach (int scenario in savedMode ? new[] { 0, 1 } : [8, 0, 1, 2, 3, 4, 5, 6, 7]) {
            owner.CloseChat(); await conversation.Buffer.ResetAsync();
            bool markdown = savedMode || scenario == 8 || scenario % 2 == 1;
            bool tail = savedMode || scenario % 4 < 2;
            controller.SetChatAutoScroll(tail);
            if (savedMode) {
                foreach (var saved in savedTurns.TakeLast(scenario == 0 ? 2 : savedTurns.Count)) conversation.Buffer.Add(new(saved.Id, chatId, saved.Text) {
                    Complete = true, Response = saved.Response, ResponseMarkdown = saved.ResponseMarkdown, AgentName = saved.AgentName,
                    SentImage = saved.SentImage, ResponseImages = saved.ResponseImages });
            } else for (int i = 0; i < (scenario == 8 ? 2 : 5); i++) conversation.Buffer.Add(new("reopen-" + i, chatId,
                scenario == 8 && i == 0 ? "Could you explain the next objective and suggest a useful route?" : "Question " + i) {
                Complete = true, ResponseMarkdown = markdown,
                SentImage = scenario is >= 4 and < 8 ? new("sent", "ready", imageBytes) : null,
                ResponseImages = scenario is >= 4 and < 8 ? [new("received", "ready", imageBytes)] : [],
                Response = scenario == 8 ? string.Join("\n\n\n\n", Enumerable.Range(0, i == 0 ? 9 : 4).Select(n => n % 2 == 0
                    ? $"**Step {n}: follow the marked path and check the next checkpoint!** 🦊🔥"
                    : "*Take the shorter route, inspect the map, and keep enough room for the next item.*"))
                    : markdown ? MarkdownSelfTest.Sample + "\n\n" + string.Join("\n\n", Enumerable.Range(0, 25).Select(n => $"Paragraph {n} with **bold** and *italic* text."))
                    : string.Join("\n", Enumerable.Range(0, 60).Select(n => $"Plain response line {n} to question {i}")) });
            Open(); await Task.Delay(350); chat.UpdateLayout();
            var list = MemorySelfTest.Visuals(chat).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            var anchorTurn = tail ? conversation.History.Last() : conversation.History[2];
            if (!tail) { list.ReadTurn(anchorTurn); await Task.Delay(250); scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 180); await Task.Delay(250); }
            int? anchorOffset = null;
            double? anchorLocalY = null;
            Frame? Capture() {
                var row = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => v.DataContext == anchorTurn);
                var text = row == null ? null : MemorySelfTest.Visuals(row).OfType<RichResponseText>().FirstOrDefault();
                if (row == null || text == null || text.Document.Blocks.Count == 0) return null;
                if (anchorOffset == null) {
                    var top = text.TranslatePoint(new(), list).Y;
                    var pointer = text.GetPositionFromPoint(new W.Point(25, Math.Clamp(list.ActualHeight / 2 - top, 1, Math.Max(1, text.ActualHeight - 1))), true);
                    if (pointer == null) return null;
                    anchorOffset = text.Document.ContentStart.GetOffsetToPosition(pointer);
                }
                if (anchorLocalY == null) {
                    var anchor = text.Document.ContentStart.GetPositionAtOffset(anchorOffset.Value);
                    if (anchor == null) return null;
                    var rect = anchor.GetCharacterRect(D.LogicalDirection.Forward);
                    if (rect.IsEmpty) return null;
                    anchorLocalY = rect.Y;
                }
                return new(scroll.VerticalOffset, row.TranslatePoint(new(), list).Y,
                    text.TranslatePoint(new W.Point(0, anchorLocalY.Value), list).Y, text.VerticalOffset, text.ActualHeight, text.ActualWidth,
                    scroll.ExtentHeight, scroll.ViewportHeight, row.ActualHeight);
            }
            var baseline = Capture() ?? throw new InvalidOperationException("Reopen baseline did not render.");
            owner.CloseChat(); await Task.Delay(100);
            var frames = new List<Frame>();
            int blankFrames = 0;
            EventHandler sampling = (_, _) => {
                if (!chat.IsVisible) return;
                if (Capture() is { } frame) frames.Add(frame); else blankFrames++;
            };
            // Subscribe after Show, before yielding: observe the first composition
            // after the view's own pre-paint handlers, not an intermediate callback.
            try { Open(); M.CompositionTarget.Rendering += sampling; await Task.Delay(350); }
            finally { M.CompositionTarget.Rendering -= sampling; }
            var final = Capture();
            double drift = frames.Count == 0 ? -1 : frames.Max(f => Math.Abs(f.TextY - baseline.TextY));
            evidence.Add(new { scenario, baseline, final, drift, blankFrames, frames });
            outcomes.Add(($"reopen layout: {(savedMode ? scenario == 0 ? "saved last two" : "saved full" : scenario == 8 ? "two short rich turns" : (markdown ? "rich" : "plain"))} {(tail ? "tail" : "older")}{(!savedMode && scenario is >= 4 and < 8 ? " with images" : "")} text stays anchored in every visible frame", frames.Count > 0 && blankFrames == 0 && drift < 2));
        }
        File.WriteAllText(Path.Combine(directory, "reopen-layout.json"), JsonSerializer.Serialize(evidence));
        foreach (var result in outcomes) check(result.Item1, result.Item2);
    }
    static async Task SavedPagingAsync(string directory, Action<string, bool> check)
    {
        // Opt-in, read-only replay. Only numeric layout measurements are exported.
        var privateRoot = Path.Combine(Hoodwin.Tests.ManualProbes.ArtifactsRoot, "private");
        var selected = new SettingsStore(Path.Combine(privateRoot, "settings.json")).Load();
        var turns = await Hoodwin.Tests.ManualProbes.ReadSavedTurnsAsync(privateRoot, selected, loadText: false);
        if (turns.Count < 8) throw new InvalidOperationException("Eight saved turns are required for the paging replay.");
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(directory, "paging-settings.json"));
        bool autoScroll = Environment.GetCommandLineArgs().Contains("--follow-enabled");
        store.Save(new() { ConversationId = selected.ConversationId, ChatAutoScrollEnabled = autoScroll });
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "paging-user")));
        using var controller = ControllerFixture.Create(browser, store, conversation: conversation);
        await controller.StartAsync();
        foreach (var turn in turns) conversation.Buffer.Add(turn);
        conversation.Buffer.ShowRecent(selected.HistoryPreload);
        typeof(SessionHistory).GetProperty(nameof(SessionHistory.RestoredHistoryTail))!.SetValue(conversation.SessionHistory, turns.Last());
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var samples = new List<object>();
        var initial = new List<double?>();
        ChatHistoryView? list = null; C.ScrollViewer? scroll = null;
        ChatTurn? anchor = null; double? baseline = null;
        ChatTurn? priorAnchor = null; double? priorY = null; double inputDistance = 0, inputDrift = 0;
        double maxDrift = 0; int missing = 0, frames = 0, step = -1;
        var restarted = new List<double?>();
        double? Y(ChatTurn turn) {
            var row = list == null ? null : MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, turn));
            var body = row == null ? null : MemorySelfTest.Visuals(row).OfType<RichResponseText>().FirstOrDefault();
            return body?.Document.Blocks.Count > 0 ? body.TranslatePoint(new(), list!).Y : null;
        }
        EventHandler sample = (_, _) => {
            if (list == null || scroll == null || list.Opacity == 0 || ScrollSelfTest.IsPresentationClipped(window)) return;
            if (step < 0) {
                var view = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, turns.Last()));
                var body = view == null ? null : MemorySelfTest.Visuals(view).OfType<RichResponseText>().FirstOrDefault();
                double? y = body?.Document.Blocks.Count > 0 ? Y(turns.Last()) : null;
                initial.Add(y);
                samples.Add(new { step, y, offset = scroll.VerticalOffset, extent = scroll.ExtentHeight });
            } else if (anchor != null) {
                // Compare actual composed frames, not a transient inside UpdateLayout.
                if (baseline == null && priorAnchor != null && priorY != null && Y(priorAnchor) is { } movedY)
                    inputDrift = Math.Max(inputDrift, Math.Abs(movedY - priorY.Value - inputDistance));
                baseline ??= Y(anchor);
                if (baseline == null) return;
                frames++; var y = Y(anchor);
                if (y == null) missing++; else maxDrift = Math.Max(maxDrift, Math.Abs(y.Value - baseline.Value));
                samples.Add(new { step, y, baseline, offset = scroll.VerticalOffset, extent = scroll.ExtentHeight });
            }
        };
        try {
            window.Show(); window.UpdateLayout();
            list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            M.CompositionTarget.Rendering += sample;
            await Task.Delay(1000);
            for (step = 0; step < 90 && scroll.VerticalOffset > 0; step++) {
                priorAnchor = anchor; priorY = anchor == null ? null : Y(anchor);
                inputDistance = Math.Min(220, scroll.VerticalOffset);
                anchor = null; baseline = null;
                list.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, 120) {
                    RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent });
                scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - 220)); window.UpdateLayout();
                var row = MemorySelfTest.Visuals(list).OfType<TurnView>().Where(v => v.ActualHeight > 0 &&
                    v.DataContext is ChatTurn t && t.TextResident && !v.NeedsPresentation &&
                    v.TranslatePoint(new(), list).Y < list.ActualHeight && v.TranslatePoint(new(), list).Y + v.ActualHeight > 0)
                    .OrderBy(v => v.TranslatePoint(new(), list).Y).FirstOrDefault();
                if (row?.DataContext is ChatTurn turn) anchor = turn;
                await Task.Delay(step % 4 == 0 ? 320 : 70);
            }
            await Task.Delay(600);
            M.CompositionTarget.Rendering -= sample;
            window.Hide(); await Task.Delay(100);
            await conversation.EndSessionAsync();
            turns = await Hoodwin.Tests.ManualProbes.ReadSavedTurnsAsync(privateRoot, selected, loadText: false);
            foreach (var turn in turns) conversation.Buffer.Add(turn);
            conversation.Buffer.ShowRecent(selected.HistoryPreload);
            typeof(SessionHistory).GetProperty(nameof(SessionHistory.RestoredHistoryTail))!.SetValue(conversation.SessionHistory, turns.Last());
            conversation.RefreshPresentation();
            EventHandler sampleRestart = (_, _) => {
                if (ScrollSelfTest.IsPresentationClipped(window)) return;
                var row = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, turns.Last()));
                restarted.Add(row != null && !row.NeedsPresentation && !row.HasPendingContent
                    ? row.TranslatePoint(new(), list).Y + row.ActualHeight - list.ActualHeight : null);
            };
            try {
                window.Show();
                sampleRestart(null, EventArgs.Empty);
                M.CompositionTarget.Rendering += sampleRestart;
                await Task.Delay(600);
            } finally { M.CompositionTarget.Rendering -= sampleRestart; }
        } finally { M.CompositionTarget.Rendering -= sample; window.Close(); }
        double initialDrift = initial.Any(v => v == null) || initial.Count == 0 ? double.PositiveInfinity : initial.Max(v => v!.Value) - initial.Min(v => v!.Value);
        File.WriteAllText(Path.Combine(directory, "saved-paging-frames.json"), JsonSerializer.Serialize(new {
            turns = turns.Count, resident = turns.Count(t => t.TextResident), initialDrift = double.IsInfinity(initialDrift) ? -1 : initialDrift,
            missing, frames, maxDrift, samples, restarted }));
        bool restartStable = restarted.Count > 0 && restarted.All(y => y != null && Math.Abs(y.Value) < 2);
        // Record both outcomes before propagating a failure through the harness.
        File.WriteAllText(Path.Combine(directory, "saved-paging-summary.json"), JsonSerializer.Serialize(new {
            autoScroll, initialStable = initialDrift < 2, readingStable = frames > 0 && missing == 0 && maxDrift < 2, restartStable, inputDrift, maxDrift, missing, frames }));
        check("saved paging: first visible history frame already contains the final tail layout", initialDrift < 2);
        check("saved paging: text stays anchored throughout page hydration and pauses", frames > 0 && missing == 0 && maxDrift < 2);
        check("saved paging: reused window starts a new history session at the tail in every frame", restartStable);
    }
}

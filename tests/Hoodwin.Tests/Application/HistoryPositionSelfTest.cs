using System.Text.Json;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;

internal static class HistoryPositionSelfTest
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        if (Environment.GetCommandLineArgs().Contains("--history-position-mouse-selftest")) { await MouseSelection(check); return; }
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(directory, "position-settings.json")); store.Save(new() { ConversationId = chatId });
        using var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "position-user")));
        using var controller = ControllerFixture.Create(browser, store, conversation: user);
        await controller.StartAsync();
        for (int i = 0; i < 40; i++) user.Buffer.Add(new("position-" + i, chatId, "Question " + i) {
            ResponseMarkdown = true, Complete = true, Response = "## Response " + i + "\n\n" + MarkdownSelfTest.Sample + "\n\n| A | B | C | D | E |\n|---|---|---|---|---|\n" +
                string.Join("\n", Enumerable.Range(0, 10 + i % 7).Select(n => $"| Row {n} | **Value** | Long wrapped cell content | More | End |")) + "\n\nThe last line of response " + i });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var samples = new List<object>();
        try {
            window.Show(); window.UpdateLayout();
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            list.AddHandler(C.ScrollViewer.ScrollChangedEvent, new C.ScrollChangedEventHandler((_, e) => {
                samples.Add(new { kind = "scroll", outer = ReferenceEquals(e.OriginalSource, scroll), offset = scroll.VerticalOffset, extent = scroll.ExtentHeight, dy = e.VerticalChange, dh = e.ExtentHeightChange });
            }), true);
            list.AddHandler(W.FrameworkElement.RequestBringIntoViewEvent, new W.RequestBringIntoViewEventHandler((_, e) => {
                samples.Add(new { kind = "bring", target = e.TargetObject.GetType().Name, rect = e.TargetRect.ToString(), offset = scroll.VerticalOffset });
            }), true);
            async Task Settle(int count = 20) { for (int i = 0; i < count; i++) { await Task.Delay(20); window.UpdateLayout(); } }
            await Settle();
            var initial = scroll.VerticalOffset;
            Dictionary<object, string> VisibleAnswers() => MemorySelfTest.Visuals(list).OfType<TurnView>()
                .Where(view => view.TranslatePoint(new(), list).Y < list.ActualHeight && view.TranslatePoint(new(), list).Y + view.ActualHeight > 0)
                .ToDictionary(view => view.DataContext, view => MemorySelfTest.Visuals(view).OfType<RichResponseText>().Single().Text);
            var answersBeforeHide = VisibleAnswers();
            window.Hide(); await Task.Delay(50); window.Show(); window.UpdateLayout();
            bool answersStable = answersBeforeHide.All(pair => VisibleAnswers().TryGetValue(pair.Key, out var text) && text == pair.Value);
            var reopen = new List<double>();
            for (int i = 0; i < 35; i++) {
                await Task.Delay(20); window.UpdateLayout(); reopen.Add(scroll.VerticalOffset);
                answersStable &= answersBeforeHide.All(pair => VisibleAnswers().TryGetValue(pair.Key, out var text) && text == pair.Value);
            }
            samples.Add(new { kind = "reopen", initial, final = scroll.VerticalOffset, minimum = reopen.Min(), maximum = reopen.Max() });
            // Continue collecting evidence even on the initial failing revision.
            bool reopenStable = reopen.All(value => Math.Abs(value - initial) < 3);
            controller.SetChatAutoScroll(false);
            list.ReadTurn(user.History[20]); await Settle();
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 350); await Settle();
            var middle = scroll.VerticalOffset;
            window.Hide(); await Task.Delay(50); window.Show(); window.UpdateLayout(); await Settle();
            bool middleStable = Math.Abs(scroll.VerticalOffset - middle) < 3;
            controller.SetChatAutoScroll(true); await Settle();
            list.ReadTurn(user.History[20]); await Settle();
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 250); await Settle();
            double enabledMiddle = scroll.VerticalOffset;
            window.Hide(); await Task.Delay(50); window.Show(); window.UpdateLayout(); await Settle();
            bool enabledMiddleStable = Math.Abs(scroll.VerticalOffset - enabledMiddle) < 3;
            var drift = new List<double>();
            var visualDrift = new List<double>();
            for (int step = 0; step < 10; step++) {
                var body = MemorySelfTest.Visuals(list).OfType<RichResponseText>().FirstOrDefault();
                body?.RaiseEvent(new I.MouseWheelEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = I.Mouse.PreviewMouseWheelEvent });
                window.UpdateLayout(); double afterInput = scroll.VerticalOffset;
                var anchor = MemorySelfTest.Visuals(list).OfType<TurnView>().Where(view => view.TranslatePoint(new(), list).Y < list.ActualHeight && view.TranslatePoint(new(), list).Y + view.ActualHeight > 0).OrderBy(view => view.TranslatePoint(new(), list).Y).First();
                var anchorTurn = anchor.DataContext; var anchorY = anchor.TranslatePoint(new(), list).Y;
                for (int frame = 0; frame < 18; frame++) {
                    await Task.Delay(20); window.UpdateLayout(); drift.Add(Math.Abs(scroll.VerticalOffset - afterInput));
                    var current = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(view => ReferenceEquals(view.DataContext, anchorTurn));
                    visualDrift.Add(current == null ? 10000 : Math.Abs(current.TranslatePoint(new(), list).Y - anchorY));
                }
            }
            samples.Add(new { kind = "upward-drift", maximum = drift.Max(), visualMaximum = visualDrift.Max(), realized = list.RealizedCount });
            File.WriteAllText(Path.Combine(directory, "history-position.json"), JsonSerializer.Serialize(samples));
            check("history position: reopening at tail preserves position throughout rich hydration", reopenStable);
            check("history position: reopening in an older answer preserves reading offset", middleStable);
            check("history position: enabled auto-scroll does not move an unchanged reopened history", enabledMiddleStable);
            check("history position: upward scrolling does not oscillate during table hydration", visualDrift.Max() < 3);
            check("history position: table history remains virtualized", list.RealizedCount < 12);
            check("history position: assistant text is present from the first reopened frame without a blank interval", answersBeforeHide.Count > 0 && answersStable);
            var placement = new ChatPlacementController(window, controller, () => (new Rectangle(-2000, 0, 900, 1300), 1d), () => { });
            placement.Place();
            var streaming = new ChatTurn("resizing-stream", chatId, "Stream while resizing") { Submitted = true };
            user.Buffer.Add(streaming);
            controller.SetChatAutoScroll(false);
            var reading = user.History[20];
            list.ReadTurn(reading); await Settle();
            double ReadingY() => ((W.FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(reading)).TranslatePoint(new(), list).Y;
            var readingY = ReadingY();
            placement.Begin(new(100, 100), resizing: true);
            placement.Move(new(100, 232));
            streaming.ApplyResponse("First fragment", []);
            user.RefreshPresentation(); await Settle();
            placement.End(false); await Settle();
            check("history position: resizing during a stream keeps the visible reading turn at its previous screen position with Auto-scroll off",
                Math.Abs(ReadingY() - readingY) < 3 && controller.Settings.ChatHeightDip == 792);
            controller.SetChatAutoScroll(true); await Settle();
            placement.Begin(new(100, 100), resizing: true);
            placement.Move(new(100, 28));
            streaming.ApplyResponse("First fragment\nSecond fragment", []);
            user.RefreshPresentation(); await Settle();
            placement.End(false); await Settle();
            check("history position: resizing during a stream keeps the newest text in view with Auto-scroll on",
                scroll.ScrollableHeight - scroll.VerticalOffset < 2 && controller.Settings.ChatHeightDip == 720);
        } finally { window.Close(); }
    }
    static async Task MouseSelection(Action<string, bool> check)
    {
        var text = new RichResponseText();
        var window = new W.Window { Title = "Hoodwin horizontal selection fixture", Left = 80, Top = 80, Width = 380, Height = 250,
            ShowInTaskbar = true, Topmost = true, Content = text };
        GetCursorPos(out var cursor); bool down = false;
        try {
            window.Show(); window.UpdateLayout();
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (!Native.IsWindowVisible(handle)) { window.Hide(); window.Show(); }
            window.Activate(); Native.SetForegroundWindow(handle);
            for (int i = 0; i < 400 && Native.GetForegroundWindow() != handle; i++) await Task.Delay(100);
            if (Native.GetForegroundWindow() != handle) throw new InvalidOperationException("The horizontal selection fixture needs foreground; no input was sent elsewhere.");
            text.UpdateText("| First | Second | Third | Fourth | Fifth |\n|---|---|---|---|---|\n| Alpha | Beta | Gamma | Delta | Omega |", true);
            await MarkdownSelfTest.Ready(text); window.UpdateLayout();
            var start = text.PointToScreen(new W.Point(20, 25)); var edge = text.PointToScreen(new W.Point(text.ActualWidth + 8, 25));
            void OwnInput() { if (Native.GetForegroundWindow() != handle) throw new InvalidOperationException("Selection fixture lost foreground; input stopped."); }
            OwnInput(); SetCursorPos((int)start.X, (int)start.Y); await Task.Delay(60);
            OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); down = true; await Task.Delay(60);
            OwnInput(); SetCursorPos((int)start.X + 150, (int)start.Y); await Task.Delay(60);
            for (int i = 0; i < 15; i++) { OwnInput(); SetCursorPos((int)edge.X, (int)edge.Y); await Task.Delay(60); }
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); down = false; await Task.Delay(100);
            check($"history position: native text selection scrolls horizontally with no visible bar (offset={text.HorizontalOffset}, extent={text.ExtentWidth}, viewport={text.ViewportWidth}, selection={text.Selection.Text.Length})", text.HorizontalScrollBarVisibility == C.ScrollBarVisibility.Hidden && text.HorizontalOffset > 20 && !text.Selection.IsEmpty);
            // Begin a new selection, rather than invoking Windows drag/drop on selected text.
            text.Selection.Select(text.Document.ContentStart, text.Document.ContentStart);
            await Task.Delay(600);
            OwnInput(); SetCursorPos((int)start.X + 180, (int)start.Y); await Task.Delay(60);
            OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); down = true; await Task.Delay(60);
            for (int i = 0; i < 15; i++) { OwnInput(); SetCursorPos((int)start.X - 28, (int)start.Y); await Task.Delay(60); }
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); down = false; await Task.Delay(100);
            check("history position: reversing native selection returns to the left edge", text.HorizontalOffset < 1 && !text.Selection.IsEmpty);
        } finally {
            if (down) mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            text.ReleaseText(); window.Close(); SetCursorPos(cursor.X, cursor.Y);
        }
    }
}

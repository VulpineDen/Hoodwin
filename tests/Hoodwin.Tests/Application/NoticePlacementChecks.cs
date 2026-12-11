using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;

internal static class NoticePlacementChecks
{
    const uint MoveWithoutActivation = Native.NoActivate | Native.NoZOrder;
    const int EmptyRegion = 1;
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr window, out Rectangle bounds);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var client = new Rectangle(-100, 160, 760, 420);
        var usable = PassiveOverlayPlacement.Inset(client, 1.5);
        check("notice placement: scales margins at 150% and anchors to the full client across the screen edge",
            PassiveOverlayPlacement.Frame(usable, new Size(600, 100), NoticeAnchor.TopCenter) == new Rectangle(-20, 196, 600, 100) &&
            PassiveOverlayPlacement.Frame(usable, new Size(400, 200), NoticeAnchor.BottomRight) == new Rectangle(224, 344, 400, 200));
        var tiny = new Rectangle(120, 130, 9, 5);
        check("notice placement: margins and contents fit a tiny visible intersection",
            tiny.Contains(PassiveOverlayPlacement.Frame(PassiveOverlayPlacement.Inset(tiny, 2), new Size(720, 360), NoticeAnchor.BottomRight)));

        using var target = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"), "attachment-window") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        using var popupBuffer = new HistoryBuffer(Path.Combine(directory, "popup-buffer"));
        var response = new ResponseToast();
        var status = new StatusToast();
        try {
            var handle = new IntPtr(long.Parse((await target.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!));
            var desktop = Screen.FromHandle(handle).WorkingArea;
            var initial = new Rectangle(desktop.Left + 70, desktop.Top + 85, 790, 560);
            Move(initial);
            status.SetText("Hoodwin attached · synthetic game");
            var turn = new ChatTurn("notice", "synthetic", "Question") { Response = "Follow the river.", ResponseMarkdown = true };
            popupBuffer.Add(turn);
            var position = ResponsePopupPosition.BottomRight;
            System.Windows.Size previousFit = default;
            int updates = 0;
            var latencies = new List<double>();
            double? moveStarted = null;
            var clock = Stopwatch.StartNew();
            var foreground = Native.GetForegroundWindow();
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var watcher = new GameWindowEvents(dispatcher, () => {
                updates++;
                PlaceNotices();
                if (moveStarted is { } start && Aligned()) {
                    latencies.Add(clock.Elapsed.TotalMilliseconds - start);
                    moveStarted = null;
                }
            });
            watcher.Watch(new AttachedWindow(handle, new(target.Id, 1, "fixture-game")));
            PlaceNotices();
            check("notice placement: first native bounds are centered/top and anchored bottom/right inside the client", Aligned());
            await WaitFor(() => Revealed(response) && Revealed(status));
            check("notice placement: both notices reveal without activating", Revealed(response) && Revealed(status) && Native.GetForegroundWindow() == foreground);

            moveStarted = clock.Elapsed.TotalMilliseconds;
            var eventOnly = initial;
            eventOnly.Offset(35, 40);
            Move(eventOnly);
            await WaitFor(() => moveStarted == null);
            check("notice placement: a cross-process location event moves both notices with polling and frame checks disabled",
                moveStarted == null && Aligned());
            double eventLatency = latencies.Single();

            var samples = new List<(int Frame, bool Outside)>();
            void Sample(object? sender, EventArgs e)
            {
                var area = Area();
                var shown = new PassiveOverlay[] { status, response }.Where(Revealed).ToArray();
                if (shown.Length > 0) samples.Add((samples.Count + 1,
                    shown.Any(notice => area == null || Native.WindowBounds(notice.Handle) is not { } frame || !area.Value.Contains(frame))));
            }
            CompositionTarget.Rendering += Sample;
            try {
                Rectangle next = eventOnly;
                for (int step = 0; step < 12; step++) {
                    next.Offset(step % 2 == 0 ? 14 : -27, step % 2 == 0 ? -19 : 9);
                    next.Size = new(next.Width - 15, next.Height - 12);
                    moveStarted = clock.Elapsed.TotalMilliseconds;
                    Move(next);
                    await WaitFor(() => moveStarted == null);
                    check($"notice placement: follows move and resize {step + 1} with polling disabled",
                        moveStarted == null && Aligned());
                    await Task.Delay(18);
                }

                var partial = new Rectangle(desktop.Left - 145, desktop.Top + 100, 450, 335);
                Move(partial);
                await WaitFor(Aligned);
                check("notice placement: both notices fit after crossing the screen edge", Aligned());
                turn.Response += "\n\n" + string.Join("\n\n", Enumerable.Repeat("Long streaming reply 🦊.", 50));
                previousFit = default;
                PlaceNotices();
                var rich = MemorySelfTest.Visuals(response).OfType<RichResponseText>().Single();
                await MarkdownSelfTest.Ready(rich);
                await Task.Delay(80);
                check("notice placement: rich content growth keeps the bottom and right edges fixed", Aligned() && response.ShowingTail);
                check("notice placement: passive windows preserve click-through and no-activate native styles",
                    new PassiveOverlay[] { status, response }.All(notice =>
                        (Native.GetWindowLong(notice.Handle, Native.ExtendedStyleIndex) & (Native.TransparentStyle | Native.NoActivateStyle)) ==
                        (Native.TransparentStyle | Native.NoActivateStyle)));

                var virtualScreen = SystemInformation.VirtualScreen;
                Move(new(virtualScreen.Right + 30, partial.Top, partial.Width, partial.Height));
                await WaitFor(Aligned);
                check("notice placement: a completely off-screen client takes both notices off screen", Aligned() &&
                    !virtualScreen.IntersectsWith(Native.WindowBounds(status.Handle)!.Value) &&
                    !virtualScreen.IntersectsWith(Native.WindowBounds(response.Handle)!.Value));
                Move(partial);
                await WaitFor(Aligned);
                check("notice placement: returning to the monitor reapplies both anchors", Aligned());

                const int minimize = 6, restore = 9;
                ShowWindow(handle, minimize);
                await WaitFor(() => !status.IsVisible && !response.IsVisible);
                check("notice placement: minimize hides both via the event subscription", Native.IsIconic(handle) && !status.IsVisible && !response.IsVisible);
                ShowWindow(handle, restore);
                await WaitFor(Aligned);
                check("notice placement: restore recomputes both frames before native reveal", Aligned());
            } finally { CompositionTarget.Rendering -= Sample; }

            File.WriteAllText(Path.Combine(directory, "movement.json"), JsonSerializer.Serialize(new {
                PlacementUpdates = updates, WindowChanges = latencies.Count, LatencyMilliseconds = latencies,
                EventOnlyMilliseconds = eventLatency,
                SampledFrames = samples.Count, OutsideFrames = samples.Count(s => s.Outside)
            }));
            check("notice placement: settled frames remain anchored after asynchronous movement", samples.Count > 0 && Aligned());

            // Leave room above the minimum popup height for the streaming-growth assertions.
            var streamingTarget = new Rectangle(desktop.Left - 145, desktop.Top + 85, 680, 560);
            Move(streamingTarget);
            await WaitFor(() => Native.WindowBounds(handle) == streamingTarget && Aligned());
            using var image = new Bitmap(400, 140);
            var bytes = ScreenshotEncoding.Encode(image, "fixture").Bytes;
            var foregroundAfterRestore = Native.GetForegroundWindow();
            foreach (var choice in Enum.GetValues<ResponsePopupPosition>()) {
                response.Hide();
                position = choice;
                turn.Response = "Short plain reply";
                turn.ResponseMarkdown = false;
                turn.ResponseImages = [];
                PlaceNotices();
                await WaitFor(() => Revealed(response));
                check($"notice placement: {choice} holds from first reveal",
                    Revealed(response) && Aligned() && Native.GetForegroundWindow() == foregroundAfterRestore);
                var start = Native.WindowBounds(response.Handle)!.Value;
                turn.Response += "\n" + string.Join("\n", Enumerable.Repeat("More streaming text.", 4));
                previousFit = default;
                PlaceNotices();
                var rich = MemorySelfTest.Visuals(response).OfType<RichResponseText>().Single();
                await MarkdownSelfTest.Ready(rich);
                await WaitFor(() => Native.WindowBounds(response.Handle)?.Top < start.Top);
                check($"notice placement: {choice} grows up as text streams",
                    Aligned() && Native.WindowBounds(response.Handle)?.Top < start.Top);
                turn.Response = "Image reply";
                turn.ResponseImages = [new("delayed", "loading")];
                popupBuffer.Images.Observe(turn);
                previousFit = default;
                PlaceNotices();
                await Task.Delay(40);
                var loaded = new ResponseImage("delayed", "ready", bytes);
                turn.ResponseImages = [loaded];
                popupBuffer.Images.Observe(turn);
                previousFit = default;
                PlaceNotices();
                await WaitFor(() => loaded.CachedBitmap != null);
                check($"notice placement: {choice} holds through delayed image loading without activation",
                    Aligned() && loaded.CachedBitmap != null && Native.GetForegroundWindow() == foregroundAfterRestore);
                var previous = Native.WindowBounds(handle)!.Value;
                var moved = new Rectangle(previous.Left + 22, previous.Top + 16, previous.Width - 9, previous.Height - 8);
                Move(moved);
                await WaitFor(() => Native.WindowBounds(handle) == moved && Aligned());
                check($"notice placement: {choice} follows a game move and resize",
                    Native.WindowBounds(handle) == moved && Aligned());
            }

            watcher.Watch(null);
            int stopped = updates;
            Move(initial);
            await Task.Delay(100);
            check("notice placement: detaching removes the cross-process subscriptions", updates == stopped);

            Rectangle? Area() => !Native.IsIconic(handle) && Native.IsWindowVisible(handle) && Native.ClientBounds(handle) is { } bounds
                ? bounds : null;
            void Move(Rectangle frame) => Native.SetWindowPos(handle, IntPtr.Zero, frame.X, frame.Y, frame.Width, frame.Height, MoveWithoutActivation);
            void PlaceNotices()
            {
                if (Area() is not { } area) { response.Hide(); status.Hide(); return; }
                var fit = response.FitIn(area, position);
                if (fit != previousFit || !response.IsVisible) {
                    previousFit = fit;
                    response.Present(turn, true, "F9", fit.Width, fit.Height, AgentIdentity.Fallback, popupBuffer);
                }
                status.FitContent(status.FitIn(area));
                response.ApplyPlacement(); status.ApplyPlacement();
                response.ShowPlaced(PlaceNotices); status.ShowPlaced(PlaceNotices);
            }
            bool Aligned()
            {
                if (Area() is not { } area || !response.IsVisible || !status.IsVisible ||
                    Native.WindowBounds(response.Handle) is not { } reply || Native.WindowBounds(status.Handle) is not { } notice)
                    return false;
                var responseArea = PassiveOverlayPlacement.Inset(area, Native.GetDpiForWindow(response.Handle) / 96d);
                var statusArea = PassiveOverlayPlacement.Inset(area, Native.GetDpiForWindow(status.Handle) / 96d);
                bool horizontal = position switch
                {
                    ResponsePopupPosition.BottomLeft => reply.Left == responseArea.Left,
                    ResponsePopupPosition.BottomCenter => Math.Abs(reply.Left + reply.Right - responseArea.Left - responseArea.Right) <= 1,
                    _ => reply.Right == responseArea.Right
                };
                return area.Contains(reply) && area.Contains(notice) && horizontal && reply.Bottom == responseArea.Bottom &&
                    notice.Top == statusArea.Top && Math.Abs(notice.Left + notice.Right - statusArea.Left - statusArea.Right) <= 1;
            }
        } finally {
            response.Close(); status.Close();
            if (!target.HasExited) { target.CloseMainWindow(); if (!target.WaitForExit(2000)) target.Kill(); }
        }
    }

    static bool Revealed(PassiveOverlay notice) => notice.IsVisible && GetWindowRgnBox(notice.Handle, out _) != EmptyRegion;

    static async Task WaitFor(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 120 && !ready(); attempt++) await Task.Delay(10);
    }
}

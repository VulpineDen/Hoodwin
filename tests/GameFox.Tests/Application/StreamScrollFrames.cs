using System.Text.Json;
using W = System.Windows;
using C = System.Windows.Controls;
using D = System.Windows.Documents;
using M = System.Windows.Media;
using B = System.Windows.Media.Imaging;

internal static class StreamScrollFrames
{
    enum Position { Following, OffAtBottom, OffAbove }
    sealed record Marker(ChatTurn Turn, int Paragraph, string Text, double Y);
    sealed record Frame(long Ms, string Phase, bool Complete, double Offset, double Viewport, double? RowHeight,
        double? TailGap, double? MarkerY, double? LastLineY, double? ImageHeight, bool Pixels, bool FinalText);

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var outcomes = new List<(string Description, bool Passed)>();
        foreach (var position in Enum.GetValues<Position>())
            foreach (var kind in new[] { "long", "late-image", "short" })
                outcomes.Add(await MeasureAsync(directory, position, kind));
        foreach (var result in outcomes) check(result.Description, result.Passed);
    }

    static async Task<(string, bool)> MeasureAsync(string directory, Position position, string kind)
    {
        string name = $"stream-{kind}-{position}";
        string root = Directory.CreateDirectory(Path.Combine(directory, name)).FullName;
        const string chat = "12345678-1234-1234-1234-123456789abc";
        const int seedCount = 10;
        var setup = new Stage3SelfTest.FakeBrowser();
        var transport = new ScrollSelfTest.StreamingBrowser();
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = chat, HistoryDepth = seedCount, ExperimentalTextRender = kind == "short" });
        using var user = new UserConversation(transport, Path.Combine(root, "user.json"));
        var processes = new Stage3SelfTest.FakeProcesses();
        using var controller = ControllerFixture.Create(setup, store, conversation: user,
            services: new ServiceCoordinator(setup, Path.Combine(root, "service.json")),
            games: new GameSessions(processes, Path.Combine(root, "games.json")));
        await controller.StartAsync();
        await controller.AttachAsync(processes.Process);
        for (int i = 0; i < seedCount; i++)
            user.Buffer.Add(new("seed-" + i, chat, "Earlier question " + i) {
                Complete = true, ResponseMarkdown = true, Response = string.Join("\n\n",
                    Enumerable.Range(0, 5).Select(n => $"Earlier answer {i}, paragraph {n}."))
            });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        bool shortAnswer = kind == "short", image = kind == "late-image";
        string prefix = shortAnswer ? "The gate is open" : string.Join("\n\n", Enumerable.Range(1, 15).Select(n =>
            $"Section {n}. Follow the marked route and keep going until you can read the entire sign at the checkpoint."));
        string suffix = shortAnswer ? "." : " The last instruction wraps across the next line. Return to the entrance when the light turns green.";
        string finalText = prefix + suffix;
        ReceivedImage[] images = image ? [new("late", "loading")] : [];
        Task? sending = null;
        try {
            window.Show();
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            sending = controller.SendTextAsync("Check the route.");
            var turn = user.History.Last();
            void Publish(string value, bool finished = false) =>
                transport.Progress!(new(value, images, GenerationComplete: finished, Markdown: true));
            Publish(prefix);
            // Choose the starting position only after the prefix and its actual tail
            // have reached the screen. A slow Markdown parse can outlast a fixed delay.
            var setupWatch = System.Diagnostics.Stopwatch.StartNew();
            while (true) {
                var row = MemorySelfTest.Visuals(list).OfType<TurnView>().FirstOrDefault(v => v.DataContext == turn);
                var body = row?.Children.OfType<RichResponseText>().SingleOrDefault();
                if (body?.Document.Blocks.LastBlock is D.Paragraph p && p.Inlines.LastInline is D.Run r &&
                    prefix.EndsWith(r.Text, StringComparison.Ordinal) && r.Text.Length > 0 && !row!.HasPendingContent &&
                    Math.Abs(row.TranslatePoint(new(), list).Y + row.ActualHeight - list.ActualHeight) < 2) break;
                if (setupWatch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException($"Initial reply tail did not settle for {name}.");
                await Task.Delay(20);
            }
            if (position != Position.Following) controller.SetChatAutoScroll(false);
            if (position == Position.OffAbove) {
                list.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount, 120) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent });
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight - 108);
            }
            await Task.Delay(160);
            var marker = MemorySelfTest.Visuals(list).OfType<TurnView>().SelectMany(row => {
                var body = row.Children.OfType<RichResponseText>().SingleOrDefault();
                return body == null ? [] : body.Document.Blocks.OfType<D.Paragraph>().Select((p, index) =>
                    new Marker((ChatTurn)row.DataContext, index, p.Inlines.OfType<D.Run>().First().Text,
                        LineY(body, p.ContentStart, list))).ToArray();
            }).Where(m => m.Y >= 0 && m.Y + ReadOnlyMessageText.LineHeightDip < list.ActualHeight)
              .OrderBy(m => Math.Abs(m.Y - list.ActualHeight / 2)).First();

            var frames = new List<Frame>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string phase = "before";
            void Sample(object? sender, EventArgs args) {
                var rows = MemorySelfTest.Visuals(list).OfType<TurnView>().ToArray();
                var row = rows.FirstOrDefault(v => v.DataContext == turn);
                var body = row?.Children.OfType<RichResponseText>().SingleOrDefault();
                var reader = rows.FirstOrDefault(v => v.DataContext == marker.Turn)?.Children.OfType<RichResponseText>().SingleOrDefault();
                var paragraph = reader?.Document.Blocks.OfType<D.Paragraph>().ElementAtOrDefault(marker.Paragraph);
                var run = paragraph?.Inlines.OfType<D.Run>().FirstOrDefault();
                double? markerY = run?.Text.StartsWith(marker.Text, StringComparison.Ordinal) == true
                    ? LineY(reader!, run.ContentStart, list) : null;
                var last = body?.Document.Blocks.LastBlock as D.Paragraph;
                var slot = row == null ? null : MemorySelfTest.Visuals(row).OfType<HistoryImageSlot>().SingleOrDefault();
                frames.Add(new(watch.ElapsedMilliseconds, phase, turn.Complete, scroll.VerticalOffset, scroll.ViewportHeight, row?.ActualHeight,
                    row?.TranslatePoint(new(), list).Y + row?.ActualHeight - list.ActualHeight, markerY,
                    last == null ? null : LineY(body!, last.ContentEnd, list), slot?.ActualHeight,
                    slot?.ShowingImage == true, last?.Inlines.OfType<D.Run>().LastOrDefault()?.Text.EndsWith(suffix, StringComparison.Ordinal) == true));
            }
            M.CompositionTarget.Rendering += Sample;
            try {
                await Task.Delay(80);
                phase = "stream";
                for (int take = 1; take < suffix.Length; take += 8) {
                    Publish(prefix + suffix[..take]);
                    await Task.Delay(8);
                }
                Publish(finalText);
                await Task.Delay(shortAnswer ? 150 : 32);
                phase = "complete";
                if (image) images = [new("late", "ready", TallPng())];
                Publish(finalText, finished: true);
                transport.Finish.TrySetResult(true);
                await sending;
                var until = watch.Elapsed + TimeSpan.FromSeconds(4);
                while (watch.Elapsed < until && !(frames.LastOrDefault() is { Complete: true, FinalText: true } f && (!image || f.Pixels)))
                    await Task.Delay(20);
                phase = "settled";
                await Task.Delay(100);
            } finally { M.CompositionTarget.Rendering -= Sample; }

            File.WriteAllText(Path.Combine(root, "frames.json"), JsonSerializer.Serialize(new { marker = marker.Text, frames }));
            const double tolerance = 2;
            bool follow = position == Position.Following;
            var before = frames.First(f => f.Phase == "before");
            double drift = frames.Max(f => follow
                ? Math.Max(Math.Abs((f.TailGap ?? 10000) - before.TailGap!.Value),
                    Math.Abs((f.LastLineY ?? 10000) - before.LastLineY!.Value - (f.Viewport - before.Viewport)
                        + (f.ImageHeight ?? 0) - (before.ImageHeight ?? 0)))
                : Math.Abs((f.MarkerY ?? 10000) - marker.Y));
            bool started = position == Position.OffAbove ? before.TailGap > 50 : Math.Abs(before.TailGap ?? 10000) < tolerance;
            bool rendered = frames.All(f => f.LastLineY != null) && frames.Any(f => f.Phase == "stream" && !f.Complete) &&
                frames.Any(f => f.Phase == "complete" && f.Complete) && frames.Any(f => f.Phase == "settled" && f.FinalText);
            bool geometry = shortAnswer || before.RowHeight > before.Viewport;
            bool resized = !image || frames.Any(f => f.Pixels && f.ImageHeight > before.ImageHeight + 20);
            return ($"F9 {name}: visible frames={frames.Count}, drift={drift:F2} DIP, start={started}, rendered={rendered}, height={geometry}, image={resized}",
                started && rendered && geometry && resized && drift < tolerance);
        } finally {
            transport.Finish.TrySetResult(true);
            if (sending != null) await sending;
            window.Close();
        }
    }

    static double LineY(RichResponseText body, D.TextPointer point, ChatHistoryView list) =>
        body.TranslatePoint(point.GetCharacterRect(D.LogicalDirection.Forward).TopLeft, list).Y;

    static byte[] TallPng()
    {
        var bitmap = B.BitmapSource.Create(80, 450, 96, 96, M.PixelFormats.Bgra32, null, new byte[80 * 450 * 4], 80 * 4);
        var encoder = new B.PngBitmapEncoder();
        encoder.Frames.Add(B.BitmapFrame.Create(bitmap));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        return bytes.ToArray();
    }
}

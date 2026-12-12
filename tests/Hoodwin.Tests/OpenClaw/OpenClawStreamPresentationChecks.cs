using System.Text.Json;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;

internal static class OpenClawStreamPresentationChecks
{
    sealed record Frame(string Phase, double Offset, double? RowHeight, bool FullText);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        foreach (bool autoScroll in new[] { true, false })
            await CheckResetAsync(Path.Combine(directory, autoScroll ? "openclaw-follow" : "openclaw-reading"), autoScroll, check);
    }

    static async Task CheckResetAsync(string directory, bool autoScroll, Action<string, bool> check)
    {
        const string chat = "global", question = "Describe the forest trail.", tail = "End of the reply.";
        const double toleranceDip = 2;
        Directory.CreateDirectory(directory);
        using var gateway = new OpenClawFixture {
            Mode = "stream-reset",
            StreamReply = string.Join("\n\n", Enumerable.Range(1, 8).Select(i =>
                $"{i}. The fox follows the narrow trail through the quiet forest. Ferns brush against its paws as it crosses the bank. " +
                "It pauses in the shade and listens before continuing its journey.")) + "\n\n" + tail
        };
        var reset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var final = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenReset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.HoldStreamReset = reset.Task;
        gateway.HoldStreamFinal = final.Task;
        var scope = new ProviderScope(OpenClawProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var provider = new OpenClawProvider(new OpenClawAccess(directory));
        var providers = new ProviderCatalog(provider);
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { Scope = scope, ConversationId = chat, OpenClawSessionId = "physical-b", SaveHistoryEnabled = false });
        using var feed = new UserConversation(providers, TestProfile.Create(directory));
        var processes = new Stage3SelfTest.FakeProcesses();
        using var controller = new SetupController(providers, store, new(providers, Path.Combine(directory, "service.json")),
            new(processes, Path.Combine(directory, "games.json")), feed);
        await controller.StartAsync();
        if (!await controller.AttachAsync(processes.Process)) throw new IOException("OpenClaw fixture could not attach: " + controller.Message);
        for (int i = 0; i < 6; i++)
            feed.Buffer.Add(new("seed-" + i, chat, "Earlier question") { Complete = true, Response = "An earlier reply remains visible." });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var rpc = provider.Channel.Rpc;
        rpc.Event += Observe;
        void Observe(string route, JsonElement frame)
        {
            if (route == "chat" && frame.Field("state") == "delta" && frame.Flag("replace") && frame.Field("deltaText") == "")
                seenReset.TrySetResult();
        }
        Task? sending = null;
        try
        {
            window.Show();
            var history = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(history).OfType<C.ScrollViewer>().First();
            var frames = new List<Frame>();
            string phase = "stream";
            sending = controller.SendTextAsync(question);
            Frame Measure()
            {
                var active = feed.History.LastOrDefault();
                var row = active?.Text == question ? MemorySelfTest.Visuals(history).OfType<TurnView>()
                    .FirstOrDefault(view => ReferenceEquals(view.DataContext, active)) : null;
                var answer = row?.Children.OfType<RichResponseText>().SingleOrDefault();
                return new(phase, scroll.VerticalOffset, row?.ActualHeight, answer?.Text.EndsWith(tail, StringComparison.Ordinal) == true);
            }
            void Sample(object? sender, EventArgs args) => frames.Add(Measure());
            await OpenClawChecks.Until(() => Measure() is { FullText: true, RowHeight: > 0 } &&
                scroll.ScrollableHeight - scroll.VerticalOffset < toleranceDip);
            if (!autoScroll)
            {
                controller.SetChatAutoScroll(false);
                history.RaiseEvent(new I.MouseWheelEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, 120) {
                    RoutedEvent = I.Mouse.PreviewMouseWheelEvent
                });
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight - 80);
                await OpenClawChecks.Until(() => scroll.ScrollableHeight - scroll.VerticalOffset > 50);
            }
            await Task.Delay(100);
            var before = Measure();
            M.CompositionTarget.Rendering += Sample;
            try
            {
                phase = "reset";
                reset.TrySetResult();
                await seenReset.Task.WaitAsync(TimeSpan.FromSeconds(6));
                await Task.Delay(180);
                phase = "final";
                final.TrySetResult();
                await sending;
                await Task.Delay(140);
            }
            finally { M.CompositionTarget.Rendering -= Sample; }
            File.WriteAllText(Path.Combine(directory, "frames.json"), JsonSerializer.Serialize(new { before, frames }));
            check($"OpenClaw assistant text, row height and scroll stay stable across an empty replacement with Auto-scroll {(autoScroll ? "on" : "off")}",
                before is { FullText: true, RowHeight: > 0 } && frames.Any(frame => frame.Phase == "reset") && frames.Any(frame => frame.Phase == "final") &&
                frames.All(frame => frame.FullText && frame.RowHeight is { } height && Math.Abs(height - before.RowHeight.Value) < toleranceDip &&
                    Math.Abs(frame.Offset - before.Offset) < toleranceDip) &&
                feed.History.Last() is { Complete: true, Failure: null } turn && turn.Response == gateway.StreamReply);
        }
        finally
        {
            reset.TrySetResult();
            final.TrySetResult();
            if (sending != null) await sending;
            rpc.Event -= Observe;
            window.Close();
            await controller.PrepareExitAsync();
        }
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using C = System.Windows.Controls;
using D = System.Windows.Documents;
using M = System.Windows.Media;

namespace GameFox.Tests;

// Explicit live probe. Only the selected connection and its presentation preferences
// come from GameFox. Visible history, settings writes and journals are local fixtures.
internal static class HermesShortScrollLiveCheck
{
    sealed record Frame(long Ms, bool Complete, int Received, int Displayed, double Offset,
        double Viewport, double? Gap, double? LineY, double? PreviousLineY, double ScreenY, bool Visible);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var saved = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (saved.Scope.ProviderId != HermesProvider.Id || saved.ConversationId is not { } chat)
            throw new InvalidOperationException("The selected conversation must be on Hermes.");
        using var access = new HermesAccess(profile);
        var providers = new ProviderCatalog(new HermesProvider(access));
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { Scope = saved.Scope, ConversationId = chat, ExperimentalTextRender = saved.ExperimentalTextRender,
            SaveHistoryEnabled = saved.SaveHistoryEnabled, HandshakeTimeoutSeconds = saved.HandshakeTimeoutSeconds });
        var feed = new UserConversation(providers, Path.Combine(directory, "user.json"));
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "scroll-fixture") };
        using var controller = new SetupController(providers, store, new ServiceCoordinator(providers, Path.Combine(directory, "service.json")),
            new GameSessions(processes, Path.Combine(directory, "games.json")), feed, manageLifecycle: true);
        Console.WriteLine("Hermes short reply: " + directory);
        await controller.StartAsync();
        if (!await controller.AttachAsync(processes.Process)) throw new IOException("Fixture attachment failed: " + controller.Message);
        var watch = Stopwatch.StartNew();
        while (controller.Busy && watch.Elapsed < TimeSpan.FromMinutes(2)) await Task.Delay(50);
        if (!controller.CanSend) throw new IOException("Hermes is not ready to send: " + controller.Message);
        for (int i = 0; i < 10; i++) feed.Buffer.Add(new("seed-" + i, chat, "Earlier question " + i) {
            Complete = true, ResponseMarkdown = true, Response = string.Join("\n\n", Enumerable.Range(1, 4).Select(n => $"Earlier answer {i}, line {n}."))
        });
        var previous = feed.History.Last();
        using var target = new Form { Text = "GameFox scroll fixture", ClientSize = new(1100, 800) };
        using var overlay = new OverlayController(controller, processes, _ => { });
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = (ChatOverlay)typeof(OverlayController).GetField("chat", fields)!.GetValue(overlay)!;
        target.Show();
        target.Activate();
        Native.SetForegroundWindow(target.Handle);
        typeof(OverlayController).GetField("target", fields)!.SetValue(overlay, new AttachedWindow(target.Handle, processes.Process));
        try {
            typeof(OverlayController).GetMethod("OpenChat", fields)!.Invoke(overlay, null);
            await Task.Delay(350);
            if (!window.IsVisible) throw new InvalidOperationException("The fixture lost foreground before the F9 check.");
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            var frames = new List<Frame>();
            double? Line(RichResponseText? text) => text?.Document.Blocks.LastBlock is D.Paragraph p
                ? text.TranslatePoint(p.ContentEnd.GetCharacterRect(D.LogicalDirection.Backward).TopLeft, list).Y : null;
            void Sample(object? sender, EventArgs e) {
                var active = feed.History.Last();
                if (active == previous) return;
                var rows = MemorySelfTest.Visuals(list).OfType<TurnView>().ToArray();
                var row = rows.FirstOrDefault(v => v.DataContext == active);
                var body = row?.Children.OfType<RichResponseText>().SingleOrDefault();
                var prior = rows.FirstOrDefault(v => v.DataContext == previous)?.Children.OfType<RichResponseText>().SingleOrDefault();
                frames.Add(new(watch.ElapsedMilliseconds, active.Complete, active.Response.Length, body?.Text.Length ?? 0,
                    scroll.VerticalOffset, scroll.ViewportHeight, row?.TranslatePoint(new(), list).Y + row?.ActualHeight - list.ActualHeight,
                    Line(body), Line(prior), list.PointToScreen(new()).Y, window.IsVisible));
            }
            watch.Restart();
            M.CompositionTarget.Rendering += Sample;
            try {
                await controller.SendTextAsync("GameFox scroll check. Reply with exactly this short sentence: The gate is open.");
                await Task.Delay(500);
            } finally { M.CompositionTarget.Rendering -= Sample; }
            File.WriteAllText(Path.Combine(directory, "frames.json"), JsonSerializer.Serialize(frames));
            var turn = feed.History.Last();
            check("Hermes delivered a short reply into the F9 window", turn != previous && turn.Complete && turn.Failure == null &&
                turn.Response.Length > 0 && frames.Any(f => !f.Complete) && frames.Any(f => f.Complete && f.Displayed > 0));
            // Include the last streamed text before the receipt marks the row complete.
            var end = frames.SkipWhile(f => f.Received != turn.Response.Length || f.Displayed != turn.Response.Length).ToArray();
            check("The last streamed text and its completed layout were both sampled",
                end.Any(f => !f.Complete) && end.Any(f => f.Complete));
            double drift = end.Max(f => Math.Abs((f.PreviousLineY ?? 10000) - (end[^1].PreviousLineY ?? 0)));
            check($"Hermes short completion: {end.Length} frames, previous line drift {drift:F2} DIP",
                drift < 2 && end.All(f => f.Visible && f.LineY != null && Math.Abs(f.Gap ?? 10000) < 2 && f.ScreenY == end[^1].ScreenY));
        } finally { overlay.CloseChat(); }
    }
}

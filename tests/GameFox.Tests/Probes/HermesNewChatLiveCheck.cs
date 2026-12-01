using System.Diagnostics;
using System.Text.Json;

namespace GameFox.Tests;

// Explicit live check. Reuse GameFox sign-in, but keep selection and journals in the probe directory.
internal static class HermesNewChatLiveCheck
{
    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var saved = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (saved.Scope.ProviderId != HermesProvider.Id || string.IsNullOrEmpty(saved.Scope.AgentId))
            throw new InvalidOperationException("Choose a Hermes profile before running the new-chat check.");
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { Scope = saved.Scope, SaveHistoryEnabled = false, HandshakeTimeoutSeconds = saved.HandshakeTimeoutSeconds });
        var hermes = new HermesProvider(new HermesAccess(profile));
        var providers = new ProviderCatalog(hermes);
        var services = new ServiceCoordinator(providers, Path.Combine(directory, "service.json"));
        using var controller = new SetupController(providers, store, services, manageLifecycle: true);
        var watch = Stopwatch.StartNew();
        var output = Path.Combine(directory, "progress.txt");
        void Note(string message) => File.AppendAllText(output, $"{watch.Elapsed.TotalSeconds:F1}s {message}\n");
        HermesRpc? observed = null;
        string? previous = null;
        var completed = new List<string>();
        void Observe(JsonElement frame, int size)
        {
            if (frame.Field("session_id") != hermes.Channel.SessionId) return;
            var kind = frame.Field("type");
            if (kind is not ("message.start" or "message.complete" or "agent.step" or "session.replay_gap")) return;
            var payload = frame.Member("payload");
            Note($"event={kind} seq={frame.Number("seq")} request={services.Pending?.Kind}");
            if (kind == "message.complete" && payload.Field("outcome") == "completed" && services.Pending is { } pending &&
                (frame.Field("admission_id") is { } admission && admission == pending.MessageId ||
                 payload.Member("persisted_turn").Field("submission_id") == pending.Id))
                completed.Add(pending.Kind);
        }
        controller.Changed += () =>
        {
            if (hermes.Channel.Authenticated && hermes.Channel.Rpc != observed)
            {
                observed = hermes.Channel.Rpc;
                observed.Event += Observe;
            }
            var status = controller.SettingsStatus;
            if (status != previous) { previous = status; Note(status); }
        };
        await controller.StartAsync();
        await controller.OpenChatPickerAsync();
        if (!controller.PickerReady || controller.PickerScope != saved.Scope)
            throw new IOException("Cannot open the saved Hermes profile: " + controller.PickerMessage);
        await controller.NewChatAsync(reasoningEffort: controller.NewHermesEffortAvailable ? "medium" : null);
        Note(controller.HandshakeStatus);
        check("New Hermes chat has its own durable ID", controller.Settings.ConversationId is { } id && id != saved.ConversationId);
        check("The same chat completed the introduction before the connection handshake", completed.SequenceEqual(["introduction", "connection"]));
        check("New-chat introduction and handshake reached verified readiness", controller.VerifiedAgentName != null);
        await controller.PrepareExitAsync();
    }
}

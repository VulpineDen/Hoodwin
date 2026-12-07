using System.Diagnostics;
using System.Text.Json;

namespace Hoodwin.Tests;

// Opt-in metadata-only probe for an already signed-in Hoodwin endpoint.
internal static class HermesPickerLiveCheck
{
    internal static async Task RunAsync(string directory, string address, string profile, Action<string, bool> check)
    {
        var endpoint = HermesAccess.Endpoint(address) ?? throw new ArgumentException("Invalid Hermes URL.");
        using var access = new HermesAccess(Path.Combine(ManualProbes.ArtifactsRoot, "app", "private"));
        using var picker = new HermesChannel(access, picker: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        var scope = new ProviderScope(HermesProvider.Id, endpoint.AbsoluteUri, profile);
        var agents = await picker.AgentsAsync(scope, token);
        check("Saved sign-in can browse the requested profile", agents.Any(agent => agent.Id == profile));
        var watch = Stopwatch.StartNew();
        var view = await picker.OpenAsync(scope, null, token);
        check("The profile picker is ready", view?.State == "signedIn");
        var log = Path.Combine(directory, "metadata.txt");
        void Note(string line) => File.AppendAllText(log, line + Environment.NewLine);
        Note($"Picker elapsed={watch.ElapsedMilliseconds}ms reasoning={picker.CanChooseEffort}");
        var description = await picker.Rpc.CallAsync("runtime.describe", new { }, token);
        var parameters = description.Member("session_create").Member("parameters");
        var create = parameters.ValueKind == JsonValueKind.Array && parameters.EnumerateArray().Any(p => p.GetString() == "reasoning");
        Note($"Gateway advertises reasoning on create={create}");
        watch.Restart();
        var model = await access.ProfileModelAsync(endpoint, profile, token);
        var support = model.Member("capabilities").Member("supports_reasoning").ValueKind;
        Note($"Model info elapsed={watch.ElapsedMilliseconds}ms supports_reasoning={support}");
        if (support is JsonValueKind.True or JsonValueKind.False)
            check("Picker reasoning agrees with Gateway and model capabilities", picker.CanChooseEffort == (create && support == JsonValueKind.True));
    }
}

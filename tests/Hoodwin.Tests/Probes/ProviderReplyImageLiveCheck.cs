using System.Security.Cryptography;

namespace Hoodwin.Tests;

// Explicit live sends. Only the new provider chat and isolated probe evidence are used.
internal static class ProviderReplyImageLiveCheck
{
    static readonly string[] Gallery = Enumerable.Range(0x1f600, 10)
        .Select(code => $"https://raw.githubusercontent.com/twitter/twemoji/master/assets/72x72/{code:x}.png").ToArray();

    internal static async Task RunAsync(string directory, string id, string kind, Action<string, bool> check)
    {
        if (kind is not ("web" or "native" or "both")) throw new ArgumentException("Choose web, native or both.");
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var saved = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        using var hermes = id == HermesProvider.Id ? new HermesAccess(profile) : null;
        ITransportProvider provider = id switch {
            CodexProvider.Id => new CodexProvider(new CodexCli { ManualPath = saved.CodexExecutable }, directory) {
                NewChatChoice = account => saved.CodexModelDefaults.GetValueOrDefault(account) },
            HermesProvider.Id when saved.LastHermesUrl != null => new HermesProvider(hermes!),
            OpenClawProvider.Id when saved.LastOpenClawUrl != null => new OpenClawProvider(new(profile)),
            _ => throw new InvalidOperationException("The requested provider has no saved connection.")
        };
        Console.WriteLine($"{provider.DisplayName} probe: {directory}");
        File.WriteAllText(Path.Combine(directory, "scenario.txt"), $"{id} {kind}");
        using var channel = provider.Connection;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(14));
        var token = timeout.Token;
        try
        {
            await channel.InitializeAsync(token);
            ProviderScope scope;
            string? folder = null;
            if (provider is CodexProvider local)
            {
                scope = local.Channel.Scope ?? throw new IOException("The saved Codex CLI is signed out.");
                folder = local.EnsureDefaultWorkingDirectory();
            }
            else
            {
                scope = saved.PickerStartScope(provider.DefaultScope);
                var agents = await provider.ListAgentsAsync(channel, scope, token);
                var agent = scope.AgentId == null ? agents.FirstOrDefault() : agents.FirstOrDefault(a => a.Id == scope.AgentId);
                if (agent == null) throw new IOException("No accessible agent on the saved Gateway connection.");
                scope = scope with { AgentId = agent.Id };
            }
            if ((await channel.OpenAsync(scope, null, token))?.State != "signedIn") throw new IOException("Provider sign-in is required.");
            var services = new ServiceCoordinator(provider, Path.Combine(directory, "service.json"));
            var created = await provider.CreateConversationAsync(services, scope, folder, TimeSpan.FromMinutes(1), token, _ => { });
            var chat = created.ConversationId;
            check($"{id} opened a new chat on its saved connection",
                (await channel.OpenAsync(scope, chat, token))?.Matches(chat) == true);
            var failures = new List<string>();
            foreach (var scenario in kind == "both" ? new[] { "web", "native" } : new[] { kind })
            {
                var path = Directory.CreateDirectory(Path.Combine(directory, scenario)).FullName;
                using var feed = new UserConversation(provider, TestProfile.Create(path)) { Scope = scope, SessionHistory = { SaveHistoryEnabled = false } };
                string prompt = scenario == "web"
                    ? "Hoodwin gallery check. Return these ten Markdown image embeds in this exact order in your final answer, one per line. " +
                      "Use ordinary Markdown, outside a code block. Please use these URLs directly without tools.\n" +
                      string.Join("\n", Gallery.Select((url, i) => $"![Face {i + 1}]({url})"))
                    : provider is CodexProvider
                        ? "Use the built-in image generation tool to generate and return one small blue fox illustration. No shell commands or file inspection."
                        : "Make one new 64 by 48 pixel blue PNG in your own permitted outgoing media directory for this test, with a unique name. " +
                          "Send it as a native attachment using a MEDIA: directive with its absolute path on a line of its own. Include a short caption.";
                await feed.SendAsync(chat, prompt, token, new HistoryOrigin(provider.HistoryName, Game: "Image check") { Scope = scope });
                var turn = feed.History.Single();
                File.WriteAllText(Path.Combine(path, "reply.txt"), turn.Response);
                File.WriteAllLines(Path.Combine(path, "images.txt"), turn.ResponseImages.Select(i =>
                    $"{i.Id} {i.State} {i.PixelWidth}x{i.PixelHeight} {i.UnavailableReason}"));
                check($"{id} completed the {scenario} turn", turn.Submitted && turn.Complete && turn.GenerationComplete && turn.Failure == null);
                try
                {
                    int last = turn.ResponseImages.Length - 1;
                    if (scenario == "web")
                    {
                        check($"{id} returned the ten requested public sources in order",
                            MarkdownPresentation.ImageReferences(turn.Response).Select(link => link.Url).SequenceEqual(Gallery));
                        var digests = new HashSet<string>();
                        foreach (var image in turn.ResponseImages)
                            if (image is { State: "ready", PixelWidth: 72, PixelHeight: 72 } && await feed.Buffer.Images.ExportAsync(image) is { } bytes)
                                digests.Add(Convert.ToHexString(SHA256.HashData(bytes)));
                        check($"{id} delivered ten distinct decoded public images", last + 1 == Gallery.Length && digests.Count == Gallery.Length);
                    }
                    else
                    {
                        check($"{id} delivered the generated or attached image via its native transport",
                            turn.ResponseImages is [{ State: "ready", PixelWidth: > 0, PixelHeight: > 0 } image] &&
                            !image.Id.StartsWith("web-markdown-", StringComparison.Ordinal) &&
                            (provider is CodexProvider || image is { PixelWidth: 64, PixelHeight: 48 }));
                    }
                    await ChatGptReplyImageChecks.CheckChatAndViewer(feed, path, last, check, backingSessionId: created.BackingSessionId);
                }
                catch (InvalidOperationException ex) { failures.Add($"{scenario}: {ex.Message}"); }
            }
            if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        }
        finally { await channel.ReleaseAsync(CancellationToken.None); }
    }
}

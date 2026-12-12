namespace Hoodwin.Tests;

// These manual checks use only the currently saved Hoodwin device and chat.
internal static class OpenClawReceivedImageLiveCheck
{
    // Explicit invocation sends one request to the agent. Capture only this turn's outcome.
    internal static async Task CheckFolderPolicyAsync(string directory, Action<string, bool> check)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var settings = SelectedChat(profile);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var provider = new OpenClawProvider(new(profile));
        using var channel = provider.Channel;
        channel.ExpectedSessionId = settings.OpenClawSessionId;
        var view = await channel.OpenAsync(settings.Scope, settings.ConversationId, timeout.Token);
        if (view?.ConversationId != settings.ConversationId) throw new IOException("The saved OpenClaw session was not confirmed.");

        var id = OpenClawRpc.NewId();
        var prompt = "We are testing how Hoodwin displays image delivery errors. Please pick one existing small public PNG system icon " +
            "under /usr/share/icons or /usr/share/pixmaps, outside your workspace. Return a short caption and a native MEDIA: directive " +
            "with the icon's absolute path. Also include a second MEDIA: directive for the deliberately absent PNG " +
            $"hoodwin-missing-{id}.png in your workspace, using its absolute path. Use the original paths. Keep all files and settings as they are.";
        var request = new ServiceRequest(id, "user", "connection", prompt, settings.ConversationId) {
            Scope = settings.Scope, OpenClawSessionId = settings.OpenClawSessionId, GeneratedPrefix = GameMessagePrefix.ForProcess("Hoodwin-test")
        };
        ResponseContent? final = null;
        await provider.SendUserAsync(request, _ => { }, content => final = content, timeout.Token);
        if (final == null) throw new IOException("The agent did not return a reply.");
        File.WriteAllLines(Path.Combine(directory, "media-result.txt"), final.Images.Select(image =>
            $"{image.State} {image.Width}x{image.Height} {image.UnavailableReason}"));
        File.WriteAllText(Path.Combine(directory, "test-reply.txt"), final.Text);
        check("The saved agent completed the test request", final.GenerationComplete);
        check("An unavailable attachment has a visible explanation", final.Images.Any(image =>
            image.State == "unavailable" && !string.IsNullOrWhiteSpace(image.UnavailableReason)));
    }

    static HoodwinSettings SelectedChat(string profile)
    {
        var settings = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (settings.Scope.ProviderId != OpenClawProvider.Id || settings.ConversationId == null || settings.OpenClawSessionId == null)
            throw new InvalidOperationException("Choose an OpenClaw chat in Hoodwin first.");
        return settings;
    }

    internal static async Task RunAsync(string directory, string path, Action<string, bool> check, string? expectedCaption = null)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var settings = SelectedChat(profile);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var channel = new OpenClawChannel(new(profile), picker: false) { ExpectedSessionId = settings.OpenClawSessionId };
        var view = await channel.OpenAsync(settings.Scope, settings.ConversationId, timeout.Token);
        if (view?.ConversationId != settings.ConversationId) throw new IOException("The saved OpenClaw session was not confirmed.");
        ResponseContent? final = null;
        var answer = "MEDIA:" + path;
        string? messageId = null;
        OpenClawResponseImages.Reference[] blocks = [];
        if (expectedCaption != null)
        {
            var page = await channel.Rpc.CallAsync("chat.history", new { sessionKey = settings.ConversationId, agentId = settings.Scope.AgentId,
                limit = 1 }, timeout.Token);
            await channel.DescribeAsync(settings.ConversationId!, timeout.Token);
            var last = OpenClawChannel.Items(page.Member("messages")).LastOrDefault();
            answer = OpenClawTurn.Text(last) ?? "";
            if (!answer.Contains(expectedCaption, StringComparison.Ordinal))
                throw new IOException("The latest assistant message did not match the requested caption.");
            blocks = OpenClawResponseImages.References(last, answer);
            messageId = last.Member("__openclaw").Field("id");
            if (messageId != null)
            {
                ResponseContent? raw = null;
                await OpenClawResponseImages.PublishAsync("MEDIA:" + path, [], channel, messageId, value => raw = value, timeout.Token);
                check("The Gateway resolves the supplied directive in the context of this exact message",
                    raw?.Images is [{ State: "ready" }]);
            }
            File.WriteAllText(Path.Combine(directory, "projection.txt"),
                $"Structured images: {blocks.Length}, managed artifacts: {blocks.Count(b => b.Artifact != null)}, message ID present: {messageId != null}");
        }
        await OpenClawResponseImages.PublishAsync(answer, blocks, channel, messageId, value => final = value, timeout.Token);
        await GatewayImageLiveView.CheckDisplayAsync(directory, "OpenClaw", final, check, expectedCaption: expectedCaption);
    }
}

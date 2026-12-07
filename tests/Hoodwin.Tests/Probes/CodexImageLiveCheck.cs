using System.Text.Json;

namespace Hoodwin.Tests;

// Explicit live probe: one text-only request in the already selected local account and chat.
internal static class CodexImageLiveCheck
{
    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var settings = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (settings.Scope.ProviderId != CodexProvider.Id || settings.ConversationId is not { } chat)
            throw new InvalidOperationException("Select a saved Codex chat before this live check.");
        var local = new CodexProvider(new CodexCli { ManualPath = settings.CodexExecutable }, directory)
        {
            SavedChoice = (account, id) => settings.CodexChatModels.GetValueOrDefault(account + "/" + id)
        };
        using var channel = local.Channel;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var token = timeout.Token;
        try
        {
            await channel.InitializeAsync(token);
            var view = await channel.OpenAsync(settings.Scope, chat, token);
            if (view?.Matches(chat) != true || channel.Scope != settings.Scope)
                throw new InvalidOperationException("The saved Codex destination is unavailable.");
            var request = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "image-check",
                "Generate one simple image of a blue circle on white using the built-in image generation tool. Return the image in this reply. Do not use shell commands or inspect project files.", chat)
                { Scope = settings.Scope, GeneratedPrefix = "[Hoodwin | game=Image check]" };
            ResponseContent? final = null;
            bool submitted = false, placeholder = false;
            string? ownedTurn = null;
            void Observe(string method, JsonElement data)
            {
                if (data.Field("threadId") != chat || method is not ("item/started" or "item/completed") ||
                    !data.TryGetProperty("item", out var item)) return;
                if (item.Field("type") == "userMessage" && item.Field("clientId") == request.Id) ownedTurn = data.Field("turnId");
                if (ownedTurn == null || data.Field("turnId") != ownedTurn) return;
                var type = item.Field("type");
                if (type is "imageGeneration" or "mcpToolCall" or "dynamicToolCall" or "agentMessage")
                    Console.WriteLine($"{method} {type} status={item.Field("status")} phase={item.Field("phase")} inline={item.Field("result")?.Length > 0} fileId={item.Field("fileId") != null} savedPath={item.Field("savedPath") != null}");
            }
            channel.Rpc.Notification += Observe;
            await local.SendUserAsync(request, receipt => submitted |= receipt.MessageId != null, response => {
                placeholder |= response.Images.Any(image => image.State == "loading");
                if (response.GenerationComplete) final = response;
            }, token);
            check("The provider admitted the live request to the saved thread", submitted);
            Console.WriteLine("Loading placeholder observed: " + placeholder);
            var received = final?.Images.FirstOrDefault(image => image.State == "ready");
            var visible = received != null && new ResponseImage(received.Id, received.State, received.Bytes).Bitmap is { PixelWidth: > 0, PixelHeight: > 0 };
            check("The owned completed reply contains an image decodable by the Hoodwin chat viewer", visible);
            if (received != null) Console.WriteLine($"Received {received.Width} x {received.Height}, {received.Bytes?.Length} bytes");
        }
        finally { await channel.ReleaseAsync(CancellationToken.None); }
    }
}

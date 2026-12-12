namespace Hoodwin.Tests;

internal static class ChatGptReplyImageLiveCheck
{
    internal static async Task RunAsync(string directory, string kind, Action<string, bool> check)
    {
        var profile = Path.Combine(ManualProbes.ArtifactsRoot, "app", "private");
        var settings = new SettingsStore(Path.Combine(profile, "settings.json")).Load();
        if (settings.Scope != ChatGptProvider.SignedInAccount || settings.ConversationId is not { } chat)
            throw new InvalidOperationException("Select a saved ChatGPT conversation first.");
        var pending = Path.Combine(profile, "user-journal.json");
        if (File.Exists(pending) && File.ReadAllText(pending).Trim() is not ("" or "null"))
            throw new InvalidOperationException("An ordinary Hoodwin request is pending.");
        var prompt = kind switch {
            "web" => "Show me two different photographs of red pandas from public internet sources. Use image search and display the photos directly in this reply, with a short caption. I want to see the images here.",
            "generated" => "Generate one small, simple illustration of a blue fox on white with the image generation tool. Return the generated image here.",
            _ => throw new ArgumentException("Choose web or generated.")
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var token = timeout.Token;
        using var host = new SetupBrowser(Path.Combine(profile, "browser-profile"));
        await host.InitializeAsync(token);
        await host.NavigateAsync("https://chatgpt.com/c/" + chat, token);
        var page = await host.ReadAsync(token);
        for (int i = 0; i < 80 && page.State == "loading"; i++)
        {
            await Task.Delay(250, token);
            page = await host.ReadAsync(token);
        }
        check("The saved Hoodwin WebView opened the selected ChatGPT chat with an empty composer",
            page.State == "signedIn" && !page.Draft && page.Path.TrimEnd('/') == "/c/" + chat);
        using var feed = new UserConversation(host, TestProfile.Create(Path.Combine(directory, "live-journal"))) { SessionHistory = { SaveHistoryEnabled = false } };
        await feed.SendAsync(chat, prompt, token, new HistoryOrigin("ChatGPT Web", Game: "Image check"));
        var turn = feed.History.Single();
        Console.WriteLine($"Owned turn: submitted={turn.Submitted} complete={turn.Complete} failure={turn.Failure} textChars={turn.Response.Length}");
        Console.WriteLine("Reply images: " + string.Join(", ", turn.ResponseImages.Select(i => $"{i.State} {i.PixelWidth}x{i.PixelHeight}")));
        check("The ordinary ChatGPT turn completed", turn.Submitted && turn.Complete && turn.GenerationComplete && turn.Failure == null);
        var index = Array.FindIndex(turn.ResponseImages, i => i.State == "ready" && i.PixelWidth > 0 && i.PixelHeight > 0);
        check("The live " + kind + " reply contains decoded pixels", index >= 0);
        await ChatGptReplyImageChecks.CheckChatAndViewer(feed, directory, index, check);
    }
}

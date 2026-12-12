using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;

internal static class ChatGptReplyImageChecks
{
    const string MediaHost = "reply-images.test";
    const string Link = "https://example.test/ordinary.png";
    const string Prompt = "Show the fixture images";

    sealed class MediaServer(string folder) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri.AbsoluteUri);
            if (uri.Host != MediaHost || request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                throw new InvalidOperationException("Unexpected public image request.");
            if (!request.Headers.UserAgent.Any(value => value.Product?.Name == "Hoodwin") ||
                !request.Headers.UserAgent.Any(value => value.Comment == "(https://github.com/VulpineDen/Hoodwin)"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            if (uri.AbsolutePath == "/redirect.png")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) {
                    Headers = { Location = new("/direct.png", UriKind.Relative) } });
            if (uri.AbsolutePath != "/direct.png") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(folder, "direct.png"))) });
        }
    }

    internal static async Task RunAsync(string directory, string site, SetupBrowser host, string chat, Action<string, bool> check,
        CancellationToken token)
    {
        string media = Directory.CreateDirectory(Path.Combine(directory, "mapped-image-site")).FullName;
        static void Png(string folder, string file, Color color)
        {
            using var bitmap = new Bitmap(18, 14);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(color);
            bitmap.Save(Path.Combine(folder, file), System.Drawing.Imaging.ImageFormat.Png);
        }
        Png(site, "native.png", Color.Blue);
        Png(media, "direct.png", Color.Red);
        Png(media, "cached.png", Color.Green);
        var core = host.BrowserControl.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(MediaHost, media, CoreWebView2HostResourceAccessKind.DenyCors);
        await host.NavigateAsync("https://chatgpt.com/index.html?image-fixture", token);
        await core.ExecuteScriptAsync("history.replaceState({}, '', '/c/" + chat + "')");
        var html = $"""
            <main><article><div data-message-author-role="user" data-message-id="old"></div>
            <div data-message-author-role="assistant"><img src="https://{MediaHost}/old.png"></div></article></main>
            <nav><img src="https://{MediaHost}/navigation.png"></nav>
            <form><div id="prompt-textarea" contenteditable="true"></div><button type="button" data-testid="send-button">Send</button></form>
            """;
        var extra = new System.Text.StringBuilder();
        for (int n = 0; n < 8; n++)
        {
            var file = $"native-{n}.png";
            Png(site, file, Color.FromArgb(50, n, 80));
            extra.Append($"<img src='/{file}'>");
        }
        var reply = $"""
            <article data-turn-key="current"><div data-message-author-role="user" data-message-id="mine">[Hoodwin | game=Image check] {Prompt}</div>
            <div data-message-id="generated"><div data-testid="generated-image-gallery"><button><img src="/native.png"></button></div></div>
            <div class="turn-action-controls"><button aria-label="Copy image">Copy</button></div>
            <div data-message-author-role="assistant" data-message-id="mixed"><div class="MarkdownRoot-fixture">
            <p>Mixed reply with <a href="{Link}">an ordinary link</a>.</p>
            <picture><source srcset="https://{MediaHost}/direct.png"><img width="24" src="/wrong.png"></picture>
            <img width="24" src="https://{MediaHost}/missing.png"><img width="24" src="https://{MediaHost}/cached%2Epng#photo">
            {extra}<img width="24" src="https://["></div></div><button data-testid="copy-turn-action-button">Copy</button></article>
            <article><div data-message-author-role="user" data-message-id="later"></div>
            <div data-message-author-role="assistant"><img src="https://{MediaHost}/later.png"></div></article>
            """;
        // Mount the later turn only after the outgoing anchor is known.
        var later = reply.IndexOf("<article><div", StringComparison.Ordinal);
        await core.ExecuteScriptAsync("document.body.innerHTML=" + JsonSerializer.Serialize(html) +
            ";document.querySelector('button').onclick=()=>{document.querySelector('#prompt-textarea').replaceChildren();" +
            "document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(reply[..later]) +
            ");setTimeout(()=>document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(reply[later..]) + "),900)}");
        var server = new MediaServer(media);
        using var client = new HttpClient(server);
        var fixtureDirectory = Path.Combine(directory, "reply-image-history");
        var profile = TestProfile.Create(fixtureDirectory);
        using (var feed = new UserConversation(host, profile, imageClient: client))
        {
            await feed.SendAsync(chat, Prompt, token, new HistoryOrigin("ChatGPT Web", Game: "Image check"));
            var turn = feed.History.Single();
            check("The second origin rendered both valid images in the WebView without CORS",
                await core.ExecuteScriptAsync("Array.from(document.querySelectorAll('.MarkdownRoot-fixture img')).slice(0,3).map(i=>i.naturalWidth).join(',')") == "\"18,0,18\"");
            check("Mixed reply keeps gallery and small cross-origin images in DOM order around a broken image",
                turn.Complete && turn.Failure == null && turn.ResponseImages.Select(i => i.State)
                    .SequenceEqual(new[] { "ready", "ready", "unavailable", "ready" }.Concat(Enumerable.Repeat("ready", 8)).Append("unavailable")) && turn.Response.Contains("Mixed reply"));
            check("Only embedded URLs of the owned reply are downloaded once", server.Requests.Order()
                .SequenceEqual(new[] { "cached.png#photo", "direct.png", "missing.png" }.Select(name => $"https://{MediaHost}/{name}")));
            for (int n = 0; n < turn.ResponseImages.Length; n++)
            {
                if (turn.ResponseImages[n].State == "unavailable") continue;
                using var stream = new MemoryStream((await feed.Buffer.Images.ExportAsync(turn.ResponseImages[n]))!);
                using var bitmap = new Bitmap(stream);
                check("Decoded pixels match mixed reply slot " + n, bitmap.GetPixel(0, 0).ToArgb() ==
                    (n < 4 ? new[] { Color.Blue, Color.Red, Color.Empty, Color.Green }[n] : Color.FromArgb(50, n - 4, 80)).ToArgb());
            }
            await CheckChatAndViewer(feed, directory, 1, check, Link);
        }
        var reads = server.Requests.Count;
        var restoreReport = Path.Combine(fixtureDirectory, "restart");
        var launch = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
        if (Path.GetFileNameWithoutExtension(launch.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            launch.ArgumentList.Add(typeof(ChatGptReplyImageChecks).Assembly.Location);
        launch.ArgumentList.Add("chatgpt-image-restart");
        launch.ArgumentList.Add(restoreReport);
        using var child = System.Diagnostics.Process.Start(launch)!;
        await child.WaitForExitAsync(token);
        check("A separate process opens the saved gallery and its viewer with no WebView or image origin",
            child.ExitCode == 0 && reads == server.Requests.Count);

        // Use the ChatGPT scope to exercise the shared Markdown path independently of DOM projection.
        const string caption = "![fox][photo] then [a normal URL](https://example.test/ordinary.png) and `![sample](https://example.test/code.png)`";
        var markdown = caption + $"\n\n[photo]: https://{MediaHost}/direct.png";
        var native = new ReceivedImage("generated", "ready") { TextOffset = caption.Length };
        ResponseContent? resolved = null;
        await PublicReplyImages.ResolveAsync(new(markdown, [native], true, true), ChatGptProvider.SignedInAccount,
            response => resolved = response, token, client);
        check("Shared Markdown resolution preserves a native output, ignores code and ordinary links, and respects source order",
            resolved?.Text == markdown && resolved.Images is [{ State: "ready", Width: 18, Height: 14 }, var second] &&
            second == native && server.Requests.Skip(reads).SequenceEqual([$"https://{MediaHost}/direct.png"]));

        reads = server.Requests.Count;
        await PublicReplyImages.ResolveAsync(new($"![Fox](https://{MediaHost}/redirect.png)", [], true, true),
            CodexProvider.Local, response => resolved = response, token, client);
        check("A Codex web image satisfies the Hoodwin User-Agent requirement at both redirect hops",
            resolved?.Images is [{ State: "ready", Width: 18, Height: 14 }] && server.Requests.Skip(reads)
                .SequenceEqual([$"https://{MediaHost}/redirect.png", $"https://{MediaHost}/direct.png"]));

        var gatewayMessage = JsonSerializer.SerializeToElement(new { role = "assistant", content = new object[] {
            new { type = "text", text = "Gallery\nMEDIA:/workspace/generated-picture.png" },
            new { type = "image", artifactId = "generated" },
            new { type = "text", text = $"![Public picture](https://{MediaHost}/direct.png)" }
        } });
        var sourceText = OpenClawTurn.Text(gatewayMessage)!;
        var attachment = OpenClawResponseImages.References(gatewayMessage, sourceText).Single();
        var cleanCaption = GatewayImageDirectives.Extract(sourceText, []);
        await PublicReplyImages.ResolveAsync(new(cleanCaption, [native with { TextOffset = attachment.TextOffset }], true, true),
            OpenClawProvider.Local, response => resolved = response, token, client);
        check("An OpenClaw attachment keeps its position before a web image after its MEDIA directive is removed",
            resolved?.Images is [{ Id: "generated" }, { State: "ready", Width: 18, Height: 14 }]);
        var rejected = new ResponseMedia().Read(JsonSerializer.SerializeToElement(new {
            images = new[] { new { id = "refused", state = "external", publicUrl = "https://localhost/photo.png" } }
        }), true);
        check("An ineligible WebView address settles as an unavailable slot", rejected.Images is [{ State: "unavailable", PublicSource: null }]);
    }

    internal static async Task RestoreAsync(string directory, Action<string, bool> check)
    {
        var profile = TestProfile.Create(Path.GetDirectoryName(directory)!);
        var fake = new Stage3SelfTest.FakeBrowser();
        using var feed = new UserConversation(fake, profile);
        await feed.BeginSessionAsync();
        var turn = feed.History.Single();
        await feed.Buffer.LoadTextAsync(turn, CancellationToken.None);
        check("All thirteen positions, including the missing file and malformed source, survived process restart", turn.ResponseImages.Length == 13 &&
            turn.ResponseImages[2].State == "unavailable" && turn.ResponseImages[^1].State == "unavailable" && turn.Response.Contains("Mixed reply"));
        using var stream = new MemoryStream((await feed.Buffer.Images.ExportAsync(turn.ResponseImages[3]))!);
        using var bitmap = new Bitmap(stream);
        check("The archived browser fallback retained the expected pixels", bitmap.GetPixel(0, 0).ToArgb() == Color.Green.ToArgb());
        await CheckChatAndViewer(feed, directory, 3, check, Link);
    }

    internal static async Task CheckChatAndViewer(UserConversation feed, string directory, int index, Action<string, bool> check,
        string? expectedLink = null, string? backingSessionId = null)
    {
        var turn = feed.History.Last();
        var fake = new Stage3SelfTest.FakeBrowser();
        var settings = new SettingsStore(Path.Combine(directory, "reply-view.json"));
        settings.Save(new() { Scope = feed.Scope, ConversationId = turn.Chat, OpenClawSessionId = backingSessionId, SaveHistoryEnabled = true });
        using var controller = ControllerFixture.Create(fake, settings, conversation: feed);
        var chat = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var viewer = new ScreenshotPreview { ShowActivated = false, Left = -2000 };
        try
        {
            ResponseImage? opened = null;
            chat.ImageOpenRequested += (_, image) => { opened = image; viewer.SetHistoryImage(image, feed.Buffer.Images); };
            chat.Show();
            chat.UpdateLayout();
            var history = MemorySelfTest.Visuals(chat).OfType<ChatHistoryView>().Single();
            history.Refresh(); history.ReadTurn(turn); chat.UpdateLayout();
            var slot = MemorySelfTest.Visuals(history).OfType<HistoryImageSlot>().ElementAt(index);
            slot.BringIntoView();
            for (int i = 0; i < 100 && !slot.ShowingImage; i++) { chat.UpdateLayout(); await Task.Delay(20); }
            check("F9 chat renders the selected reply image", slot.ShowingImage);
            var click = new I.MouseButtonEventArgs(I.Mouse.PrimaryDevice, Environment.TickCount, I.MouseButton.Left)
                { RoutedEvent = W.UIElement.MouseLeftButtonDownEvent };
            typeof(I.MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(click, 2);
            slot.RaiseEvent(click);
            bool ready = await viewer.WaitForHistoryImageAsync();
            if (ready) { viewer.Show(); viewer.UpdateLayout(); }
            check("Double-click selects this image and opens its pixels in the Hoodwin viewer", opened == turn.ResponseImages[index] &&
                ready && viewer.IsVisible && MemorySelfTest.Visuals(viewer).OfType<C.Image>().Any(i => i.Source == opened.CachedBitmap));
            if (expectedLink != null)
            {
                var text = MemorySelfTest.Visuals(history).OfType<RichResponseText>().Single();
                await MarkdownSelfTest.Ready(text);
                text.SelectAll();
                check("The F9 reply selection includes the ordinary URL", text.Selection.Text.Contains(expectedLink));
            }
        }
        finally { viewer.Close(); chat.Close(); }
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

internal static class IdentitySelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    internal static bool AsksForAssistantName(string? prompt)
    {
        if (prompt == null) return false;
        // The WebView composer may display a paragraph's line breaks as spaces.
        prompt = Regex.Replace(prompt, @"\s+", " ");
        var header = Regex.Match(prompt, @"\[Hoodwin service ([a-f0-9]{32})\]");
        return header.Success && prompt.Contains("Hoodwin is the client sending this check.") &&
            prompt.Contains("your own name as the AI assistant replying in this chat") &&
            prompt.Contains("On the first line write HOODWIN_OK " + header.Groups[1].Value +
                " On the second line write HOODWIN_NAME followed by a space and your own name as a JSON string");
    }

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("identity: " + name, pass);
        const string ack = "HOODWIN_OK AbC\r\nHOODWIN_NAME \"  Fixture  Agent  \"";
        Check("Codex, Hermes and OpenClaw accept the same trimmed two-line acknowledgement",
            AgentIdentity.ParseAcknowledgement("  " + ack + "\r\n", "AbC") == "Fixture Agent");
        Check("Gateway acknowledgement rejects a mismatched request ID, a third line and an invalid name",
            AgentIdentity.ParseAcknowledgement(ack, "abc") == null &&
            AgentIdentity.ParseAcknowledgement(ack + "\nextra", "AbC") == null &&
            AgentIdentity.ParseAcknowledgement("HOODWIN_OK AbC\nHOODWIN_NAME \"bad\\u0001name\"", "AbC") == null &&
            AgentIdentity.ParseAcknowledgement("HOODWIN_OK AbC\nHOODWIN_NAME 7", "AbC") == null);
        Check("Unicode names are normalized and bounded", AgentIdentity.Parse("HOODWIN_OK id\nHOODWIN_NAME \"  Астра  Лис  \"") == "Астра Лис" &&
            AgentIdentity.Validate(new string('A', 64)) != null && AgentIdentity.Validate(new string('A', 65)) == null);
        Check("legacy, malformed, multiline, control and duplicate metadata fall back", new[] {
            "HOODWIN_OK id", "HOODWIN_NAME {broken}", "HOODWIN_NAME \"\"", "HOODWIN_NAME \"A\\nB\"",
            "HOODWIN_NAME \"A\\u202eB\"", "HOODWIN_NAME \"A\"\nHOODWIN_NAME \"B\""
        }.All(value => AgentIdentity.Parse(value) == null));

        var browser = new Stage3SelfTest.FakeBrowser { AgentName = "Астра" };
        var servicePath = Path.Combine(directory, "identity-service.json");
        var services = new ServiceCoordinator(browser, servicePath);
        var store = new SettingsStore(Path.Combine(directory, "identity-settings.json"));
        store.Save(new() { ConversationId = Chat });
        var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "identity-user")));
        var processes = new Stage3SelfTest.FakeProcesses();
        using var controller = ControllerFixture.Create(browser, store, services: services, conversation: user,
            games: new GameSessions(processes, Path.Combine(directory, "identity-games.json")));
        await controller.StartAsync();
        Check("startup obtains identity through one connection check", controller.CanContinue && !controller.GameReady &&
            controller.AgentName == "Астра" && browser.Services == 1 && user.History.Count == 0);
        Check("the ChatGPT handshake asks the replying assistant for its own name", AsksForAssistantName(browser.LastServiceText));
        await controller.AttachAsync(processes.Process);
        Check("attachment uses the connected identity", controller.AgentName == "Астра" && browser.Services == 1 &&
            browser.LastServiceText!.Contains("HOODWIN_NAME") && user.History.Count == 0);
        browser.AgentName = "Nova";
        await controller.ReconnectAsync();
        await controller.AttachAsync(processes.Process);
        Check("reconnect refreshes the name in the same chat", controller.AgentName == "Nova" && browser.Services == 2 && controller.GameReady);
        await controller.SendTextAsync("Line one\nLine two");
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var toast = new ResponseToast { Left = -2000 };
        try {
            window.Show(); window.UpdateLayout(); toast.Show();
            toast.Present(user.History.Single(), false, "F9", 1920, 1080, controller.AgentName, user.Buffer);
            Check("chat and popup display the name while preserving user labels and response text", Text(window).Contains("Nova") &&
                Text(window).Contains("YOU") && Text(window).Contains("Line one\nLine two") && Text(toast).Contains("Nova · response complete") &&
                Text(window).Contains(user.History.Single().Response));
            var foreground = M.Color.FromRgb(243, 244, 246);
            Check("the agent name in both windows and the message text use the accepted light foreground",
                LabelColor(window, "Nova") == foreground && LabelColor(window, "Line one\nLine two") == foreground &&
                LabelColor(toast, "Nova · response complete") == foreground);
            browser.AgentName = "Астра Fox";
            await controller.ReconnectAsync();
            await controller.AttachAsync(processes.Process);
            await controller.SendTextAsync("New attachment question"); window.UpdateLayout();
            toast.Present(user.History.Last(), false, "F9", 1920, 1080, controller.AgentName, user.Buffer);
            Check("fresh connection refreshes chat and popup labels", browser.Services == 3 && controller.AgentName == "Астра Fox" &&
                Text(window).Contains("Астра Fox") && user.History.Any(turn => turn.AgentName == "Nova") && Text(toast).Contains("Астра Fox · response complete"));
            await controller.MonitorAsync();
            Check("monitoring does not repeatedly request the name", browser.Services == 3);
            browser.AgentName = "<Astra & Fox>";
            await controller.ReconnectAsync();
            await controller.AttachAsync(processes.Process);
            await controller.SendTextAsync("Literal name question"); window.UpdateLayout();
            Check("name markup is rendered literally", Text(window).Contains("<Astra & Fox>"));
            Render(window, Path.Combine(directory, "identity-chat.png"));
            toast.Present(user.History.Last(), false, "F9", 1920, 1080, controller.AgentName, user.Buffer);
            Render(toast, Path.Combine(directory, "identity-toast.png"));
            Check("another conversation and a fresh coordinator cannot reuse the old name", services.NameFor("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa") == "ChatGPT" &&
                new ServiceCoordinator(browser, servicePath).NameFor(Chat) == "ChatGPT" && !File.ReadAllText(servicePath).Contains("Астра"));
            browser.AgentName = null;
            await controller.ReconnectAsync();
            Check("missing identity leaves an explicit handshake failure", controller.State == ConnectionState.ServiceError &&
                controller.HandshakeStatus.Contains("valid display name") && !controller.CanSend);
            int beforeReconnect = browser.Services;
            browser.AgentName = "Fresh attachment name";
            await controller.ReconnectAsync();
            Check("reconnect checks identity without an ordinary send", controller.CanContinue && controller.Games?.Current == null &&
                !controller.CanSend && browser.Services == beforeReconnect + 1 && controller.AgentName == "Fresh attachment name");
            await controller.AttachAsync(processes.Process);
            await controller.SendTextAsync("After reconnect question"); window.UpdateLayout();
            Check("explicit attachment after reconnect uses its identity", browser.Services == beforeReconnect + 1 &&
                controller.AgentName == "Fresh attachment name" && Text(window).Contains("Fresh attachment name"));
        } finally { window.Close(); toast.Close(); }
        await NativeChecks(directory, Check);
    }

    static IEnumerable<string> Text(W.DependencyObject parent)
    {
        if (parent is C.TextBlock block) yield return block.Text;
        if (parent is SelectableHistoryText selectable) yield return selectable.Text;
        if (parent is RichResponseText rich) yield return rich.Text;
        for (int i = 0; i < M.VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var value in Text(M.VisualTreeHelper.GetChild(parent, i))) yield return value;
    }

    static M.Color? LabelColor(W.DependencyObject parent, string text)
    {
        if (parent is C.TextBlock block && block.Text == text) return (block.Foreground as M.SolidColorBrush)?.Color;
        if (parent is SelectableHistoryText selectable && selectable.Text == text) return (selectable.Foreground as M.SolidColorBrush)?.Color;
        if (parent is RichResponseText rich && rich.Text == text) return (rich.Foreground as M.SolidColorBrush)?.Color;
        for (int i = 0; i < M.VisualTreeHelper.GetChildrenCount(parent); i++)
            if (LabelColor(M.VisualTreeHelper.GetChild(parent, i), text) is { } color) return color;
        return null;
    }

    static void Render(W.Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new M.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, M.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }

    static async Task NativeChecks(string directory, Action<string, bool> check)
    {
        const string html = """
            <!doctype html><style>.sr-only{position:absolute;width:1px;height:1px;clip:rect(0,0,0,0);overflow:hidden}.hidden{display:none}</style><main><div data-message-author-role='user' data-message-id='fixture-existing-user'></div></main><form><div id='prompt-textarea' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>
            <script>
            window.clicks=0;window.nameLine='HOODWIN_NAME "Астра"';window.noAck=false;
            document.querySelector('button').onclick=()=>{
                window.clicks++;const text=document.querySelector('#prompt-textarea').innerText;
                document.querySelector('#prompt-textarea').innerText='';
                const service=text.match(/\[Hoodwin service ([a-f0-9]+)\]/);
                const id=service?service[1]:crypto.randomUUID();
                const turn=document.createElement('div');turn.dataset.turnKey=id;
                const user=document.createElement('div');user.dataset.messageAuthorRole='user';user.dataset.messageId='u'+id;user.innerText=text;turn.append(user);
                const answer=document.createElement('div');answer.dataset.chatgptSearchUnitKey=id+':assistant';
                const label=document.createElement('h4');label.className='sr-only';label.innerHTML='<span>ChatGPT said:</span><span class=hidden>ChatGPT</span>';answer.append(label);
                const content=document.createElement('div');content.className=window.legacy?'markdown':'MarkdownRoot-fixture';
                content.innerText=!service?'ChatGPT said:\nQuoted example\nLine two':window.noAck?'HOODWIN_NAME "HOODWIN_OK '+id+'"':'HOODWIN_OK '+id+'\n'+window.nameLine;
                answer.append(content);turn.append(answer);
                const copy=document.createElement('button');copy.dataset.testid='copy-turn-action-button';copy.textContent='Copy';turn.append(copy);
                document.querySelector('main').append(turn);
            };
            </script>
            """;
        using var browser = new SetupBrowser(Path.Combine(directory, "identity-profile"), configure: core => {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html; charset=utf-8");
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await browser.InitializeAsync(timeout.Token);
        await browser.NavigateAsync("https://chatgpt.com/c/" + Chat, timeout.Token);
        ServiceRequest? saved = null;
        async Task<ServiceReceipt> Exchange(string kind) {
            var id = Guid.NewGuid().ToString("N");
            return await browser.ExchangeAsync(new(id, kind, kind, "[Hoodwin service " + id + "]\nCheck", Chat), update => saved = update, timeout.Token);
        }
        var first = await Exchange("connection");
        check("native completed initial response supplies Unicode identity", first.AgentName == "Астра" && first.ConversationId == Chat);
        await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.oldReads=0;for(const e of document.querySelectorAll('main [data-message-author-role],main [data-chatgpt-search-unit-key]'))for(const p of ['innerText','textContent'])Object.defineProperty(e,p,{configurable:true,get(){window.oldReads++;throw Error('old_history_read')}})");
        bool oldReceiptRefused = false;
        try { await browser.ExchangeAsync(saved!, _ => { }, timeout.Token); }
        catch (IOException ex) { oldReceiptRefused = ex.Message.Contains("inactive_operation"); }
        check("old identity receipt cannot reread history or resend", oldReceiptRefused && await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.clicks===1&&window.oldReads===0") == "true");
        await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.nameLine='HOODWIN_NAME \"Nova\"'");
        var second = await Exchange("connection");
        check("a later connection response updates identity from its own message ID", second.AgentName == "Nova" && second.MessageId != first.MessageId);
        await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.nameLine=''");
        check("native legacy acknowledgement still completes", (await Exchange("connection")).AgentName == null);
        await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.noAck=true");
        bool rejected = false;
        try { await Exchange("connection"); } catch (ServiceResponseException) { rejected = true; }
        check("name metadata cannot satisfy acknowledgement", rejected && await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.clicks") == "4");
        string? previous = null;
        for (int i = 0; i < 2; i++) {
            if (i == 1) await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.legacy=true");
            string response = "";
            var receipt = await browser.SendUserAsync(new(Guid.NewGuid().ToString("N"), "user", "user", "Repeated\r\nquestion", Chat),
                _ => { }, content => response = string.Join("\n\n", MarkdownPresentation.Parse(content.Text, content.Markdown).Blocks.Select(b => b.Text)), timeout.Token);
            check("ordinary repeated text excludes website labels but preserves quoted text and ID " + (i + 1), response == "ChatGPT said:\nQuoted example\nLine two" && receipt.MessageId != previous && receipt.AgentName == null);
            previous = receipt.MessageId;
        }
        var core = browser.BrowserControl.CoreWebView2;
        check("completed exchange releases page ownership", await core.ExecuteScriptAsync(
            "window.__hoodwinActiveExchange === undefined && window.__hoodwinResponseMedia === undefined") == "true");
        await core.ExecuteScriptAsync("window.noAck=false;window.nameLine='HOODWIN_NAME \"Astra\"'");
        var services = new ServiceCoordinator(browser, Path.Combine(directory, "web-handshake.json"));
        var verified = await services.VerifyAsync(Chat, timeout.Token);
        var submitted = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
            "document.querySelector('main').lastElementChild.querySelector('[data-message-author-role=user]').innerText"));
        check("WebView delivers the complete Hoodwin handshake and accepts the matching reply",
            verified == Chat && services.NameFor(Chat) == "Astra" && AsksForAssistantName(submitted));
        var operationId = Guid.NewGuid().ToString("N");
        var requestId = Guid.NewGuid().ToString("N");
        async Task<JsonElement> Observe(string action)
        {
            var payload = JsonSerializer.Serialize(new { action, operationId, kind = "user", id = requestId,
                text = "Speaker-only fixture", conversationId = Chat });
            return JsonSerializer.Deserialize<JsonElement>(await core.ExecuteScriptAsync(BrowserScripts.Service + "(" + payload + ")"));
        }
        await Observe("inspect");
        await Observe("prepare");
        await Observe("send");
        await core.ExecuteScriptAsync("document.querySelector('main').lastElementChild.querySelector('.markdown').remove()");
        var snapshot = await Observe("inspect");
        check("speaker-only fallback is empty and cannot complete a response", snapshot.GetProperty("text").GetString() == "" &&
            snapshot.GetProperty("state").GetString() == "waiting");
    }
}

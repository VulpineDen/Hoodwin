using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class WebViewHarness : Form
{
    readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    readonly GroupReport results;
    readonly List<JsonElement> events = [];
    readonly string root;
    TaskCompletionSource<bool>? completed;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
    public WebViewHarness(string directory, GroupReport report)
    {
        root = directory;
        results = report;
        Width = 800; Height = 600; ShowInTaskbar = false; Opacity = 0;
        Controls.Add(browser);
    }

    async Task<object?> Eval(string code) => JsonSerializer.Deserialize<object>(await browser.CoreWebView2.ExecuteScriptAsync(code));
    async Task Reset(string extra="") {
        string html="<main><article><div data-message-author-role='assistant'>OLD HISTORY MUST NOT BE RETURNED</div></article></main><form><div id='prompt-textarea' contenteditable='true'></div><input type='file' accept='image/png'><button type='button' data-testid='send-button' disabled>Send</button></form>";
        await Eval("document.body.innerHTML="+JsonSerializer.Serialize(html)+";history.replaceState({},'', '/c/test');delete window.__novaWebViewPoc;window.clicks=0;window.uploaded='';"+extra);
        string adapter=BrowserScripts.Chat.Replace("https://chatgpt.com","https://nova-fixture.test");
        await Eval(adapter); events.Clear();
    }
    string Payload(string target="test", string text="Describe pixels")=>JsonSerializer.Serialize(new {id="fixture",target,text,name="fixture.png",mime="image/png",data=Convert.ToBase64String(new byte[]{137,80,78,71,13,10,26,10})});
    async Task AssertReject(string name,string extra,string reason,string target="test") {
        await Reset(extra); string result=await browser.CoreWebView2.ExecuteScriptAsync("window.__novaWebViewPoc.start("+Payload(target)+")");
        using var d=JsonDocument.Parse(result);
        bool pass=!d.RootElement.GetProperty("accepted").GetBoolean() && d.RootElement.GetProperty("reason").GetString()==reason;
        results.Add(new {name,pass}); if(!pass) throw new Exception(name+": "+result);
    }
    async Task SetupChecks() {
        var setup = BrowserScripts.Setup.Replace("https://chatgpt.com", "https://nova-fixture.test");
        var script = setup + "(false)";
        const string id = "12345678-1234-1234-1234-123456789abc";
        const string account = "<button data-testid='accounts-profile-button'>Account</button>";
        const string editor = "<form><div id='prompt-textarea' contenteditable='true'></div></form>";
        async Task Test(string name, string html, string expected, int count = 0, bool draft = false) {
            await Eval("document.body.innerHTML=" + JsonSerializer.Serialize(html) + ";history.replaceState({},'', '/');");
            using var snapshot = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(script));
            var p = snapshot.RootElement;
            bool pass = p.GetProperty("state").GetString() == expected && p.GetProperty("chats").GetArrayLength() == count && p.GetProperty("draft").GetBoolean() == draft;
            results.Add(new { name, pass });
            if (!pass) throw new Exception(name + ": " + p);
        }
        await Test("setup: anonymous composer does not prove sign in", editor, "loading");
        await Test("setup: sign in button takes priority over stale account UI", account + editor + "<button data-testid='login-button'>Log in</button>", "signIn");
        await Test("setup: sign-in words do not identify an unrelated button", editor + "<button>Log in</button>", "loading");
        await Test("setup: localized sign in uses the auth route", editor + "<a href='/auth/login'>ログイン</a>", "signIn");
        await Test("setup: bare signup URL has no label requirement", editor + "<a href='/auth/signup' style='display:block;width:40px;height:20px'></a>", "signIn");
        await Test("setup: the anonymous composer identifies the new guest homepage",
            "<form method='post' action='/unauth-mweb/conversation'><textarea id='prompt-textarea'></textarea></form>", "signIn");
        await Test("setup: website verification is distinct from loading", "<div id='challenge-running'>Please wait</div>", "verification");
        await Eval("history.replaceState({}, '', '/auth/error'); document.body.innerHTML='<div role=alert>Sign-in expired</div>'");
        using (var loginError = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(setup + "(true)")))
            results.Check("provider account page reports its visible sign-in error", loginError.RootElement.GetProperty("state").GetString() == "authError" &&
                loginError.RootElement.GetProperty("errorMessage").GetString() == "Sign-in expired");
        await Test("setup: account and usable composer establish session", account + editor, "signedIn");
        await Test("setup: saved sidebar account button has no label requirement", "<div class='h-toolbar'><div class='sidebar-item'><img alt='任意'><button aria-haspopup='menu'>◉</button></div></div>" + editor, "signedIn");
        await Test("setup: current home composer has no legacy ID", account + "<form data-composer-placement='home'><div role='textbox' contenteditable='true'></div></form>", "signedIn");
        await Test("setup: current thread composer has no legacy ID", account + "<form data-composer-placement='thread'><div role='textbox' contenteditable='true'></div></form>", "signedIn");
        await Test("setup: current composer wins over hidden legacy editor", account + "<textarea id='prompt-textarea' style='display:none'></textarea><form data-composer-placement='home'><div role='textbox' contenteditable='true'>Keep draft</div></form>", "signedIn", draft: true);
        await Test("setup: current anonymous composer does not establish sign in", "<form data-composer-placement='home'><div role='textbox' contenteditable='true'></div></form>", "loading");
        await Test("setup: unrelated editable text does not establish a composer", account + "<div role='textbox' contenteditable='true'></div>", "loading");
        await Test("setup: disabled composer cannot establish readiness", account + "<form data-composer-placement='home'><div role='textbox' contenteditable='true' aria-disabled='true'></div></form>", "loading");
        await Test("setup: legacy textarea composer remains supported", account + "<textarea id='prompt-textarea'></textarea>", "signedIn");
        await Test("setup: hidden login controls do not override session", account + editor + "<button data-testid='login-button' style='display:none'>Log in</button>", "signedIn");
        await Test("setup: account without composer is still loading", account, "loading");
        await Test("setup: sidebar conversations are filtered and deduplicated", account + editor +
            $"<nav><a href='/c/{id}'>One</a><a href='/c/{id}'>Duplicate</a><a href='https://example.com/c/{id}'>Foreign</a><a href='/g/custom'>Custom GPT</a></nav><main><a href='/c/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'>Content link</a></main>", "signedIn", 1);
        await Test("setup: unavailable conversation is recognized by its marker", account + editor + "<div role='alert' data-testid='conversation-not-found'>Cette conversation est indisponible</div>", "unavailable");
        await Test("setup: existing new-chat draft is detected", account + "<div id='prompt-textarea' contenteditable='true'>Keep my draft</div>", "signedIn", draft: true);
        await Test("setup: existing attachment preview is detected", account + "<form><div id='prompt-textarea' contenteditable='true'></div><img src='data:image/png;base64,iVBORw0KGgo='></form>", "signedIn", draft: true);
        var pickerHtml = account + editor + $"<nav><a href='/c/{id}'>Listed chat</a></nav>" +
            "<article data-message-author-role='assistant'><aside><a href='/c/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'>Private text</a></aside></article>";
        await Eval("document.body.innerHTML=" + JsonSerializer.Serialize(pickerHtml) +
            ";for(const e of [document.querySelector('#prompt-textarea'),document.querySelector('article a')])" +
            "for(const key of ['innerText','textContent'])Object.defineProperty(e,key,{get(){throw Error('payload_read')}})");
        using var metadata = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(setup + "(true)"));
        var list = metadata.RootElement.GetProperty("chats");
        results.Check("picker reads only sidebar metadata, skipping the composer and conversation links inside earlier replies",
            list.GetArrayLength() == 1 && list[0].GetProperty("id").GetString() == id && !metadata.RootElement.TryGetProperty("serviceDraft", out _));
        await Eval($"history.replaceState({{}}, '', '/c/{id}')");
        using var shell = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(setup + "(true)"));
        results.Check("picker waits for a thread at an authenticated but empty conversation URL",
            shell.RootElement.GetProperty("waitingForThread").GetBoolean());
        await Eval("const main = document.createElement('main'); document.body.append(main); main.append(document.querySelector('article'))");
        using var threadPage = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(setup + "(true)"));
        results.Check("picker recognizes a loaded conversation at that URL without reading the message text",
            !threadPage.RootElement.GetProperty("waitingForThread").GetBoolean());
        await Eval("const message = document.querySelector('main article'); message.removeAttribute('data-message-author-role');" +
            "message.setAttribute('data-chatgpt-search-unit-key','fixture:assistant');" +
            "for (const key of ['innerText','textContent']) Object.defineProperty(message,key,{get(){throw Error('message_read')}})");
        using var searchUnit = JsonDocument.Parse(await browser.CoreWebView2.ExecuteScriptAsync(setup + "(true)"));
        results.Check("picker recognizes the current ChatGPT message marker without reading the transcript",
            searchUnit.RootElement.GetProperty("state").GetString() == "signedIn" && !searchUnit.RootElement.GetProperty("waitingForThread").GetBoolean());
        await CheckLauncherSignInAsync();
    }

    async Task CheckLauncherSignInAsync()
    {
        var folder = Path.Combine(root, "launcher-login");
        var profile = new BrowserProfile(Path.Combine(folder, "profile"));
        SetupBrowser? visibleHost = null;
        var signedIn = false;
        const string loginUrl = "https://chatgpt.com/auth/login";
        const string guestPage = """
            <button data-testid="login-button" onclick="window.loginClicks++">Log in</button>
            <div role="dialog" id="cookie-consent"><form><button type="button">Cookie preferences</button></form></div>
            <script>window.loginClicks=0;</script>
            """;
        const string loginPage = """
            <form id="login"><input type="email">
              <button type="button" onclick="window.selectedMethod='external'">External provider</button>
              <button type="button" onclick="window.selectedMethod='email'">Continue with email</button>
            </form><script>window.selectedMethod=null;</script>
            """;
        void MapLoginPages(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
            {
                var address = new Uri(args.Request.Uri);
                var html = address.Host == "auth.openai.com" ? "<div role='alert'>This fixture sign-in expired.</div>" :
                    address.AbsoluteUri == loginUrl ? loginPage : signedIn ?
                    "<button data-testid='accounts-profile-button'>Account</button><form><div id='prompt-textarea' contenteditable='true'></div></form>" : guestPage;
                args.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
        }
        var connection = new SetupBrowser(profile, configure: MapLoginPages);
        using var controller = ControllerFixture.Create(connection, new SettingsStore(Path.Combine(folder, "settings.json")),
            picker: () => visibleHost = new SetupBrowser(profile, configure: MapLoginPages));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await controller.StartAsync(browseOnly: true);
        var pickerControl = visibleHost!.BrowserControl;
        var core = pickerControl.CoreWebView2;
        async Task WaitForLoginFormAsync()
        {
            var currentCore = visibleHost!.BrowserControl.CoreWebView2;
            while (currentCore.Source != loginUrl || await currentCore.ExecuteScriptAsync("!!document.querySelector('form#login')") != "true")
                await Task.Delay(20, timeout.Token);
        }
        await core.ExecuteScriptAsync("document.body.insertAdjacentHTML('beforeend', '<form id=started><input type=email></form>')");
        await visibleHost.ShowSignInFormAsync();
        results.Check("an in-progress form on the home URL is preserved",
            await core.ExecuteScriptAsync("!!document.querySelector('#started') && window.loginClicks === 0") == "true");
        visibleHost.HideSignIn();
        await core.ExecuteScriptAsync("document.querySelector('#started').remove()");
        await core.ExecuteScriptAsync("document.body.insertAdjacentHTML('afterbegin', '<div id=challenge-running>Verify</div>')");
        await visibleHost.ShowSignInFormAsync();
        results.Check("opening a verification page preserves it and leaves the login action alone",
            await core.ExecuteScriptAsync("!!document.querySelector('#challenge-running') && window.loginClicks === 0") == "true");
        await core.ExecuteScriptAsync("document.querySelector('#challenge-running').remove()");
        await visibleHost.ReadMetadataAsync(timeout.Token);
        await WaitForLoginFormAsync();
        results.Check("completed verification opens the official login URL without another sign-in gesture", core.Source == loginUrl);
        visibleHost.HideSignIn();
        await visibleHost.NavigateAsync("https://chatgpt.com/", timeout.Token);
        await controller.SignInToPickerAsync();
        await WaitForLoginFormAsync();
        results.Check("one launcher action opens the exact login URL from the guest page with a cookie dialog",
            controller.SigningIn && visibleHost.Visible && pickerControl == visibleHost.BrowserControl &&
            await core.ExecuteScriptAsync("document.querySelectorAll('#login button').length === 2 && window.selectedMethod === null") == "true");
        await core.ExecuteScriptAsync("window.fixtureFormInProgress = true");
        var headerHost = visibleHost.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
        var header = (Hoodwin.Desktop.ProviderSignInHeader)headerHost.Child;
        results.Check("the Hoodwin header identifies the current site above the usable browser",
            headerHost.Visible && header.Site.Text == "chatgpt.com" && headerHost.Bottom <= pickerControl.Top &&
            pickerControl.Bottom == visibleHost.ClientSize.Height && pickerControl.Height > headerHost.Height);
        await RecordWebAuthnCapabilitiesAsync(pickerControl.CoreWebView2, timeout.Token);
        header.CloseButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await controller.MonitorAsync();
        results.Check("closing from the header dismisses sign-in and permits retry",
            !visibleHost.Visible && !controller.SigningIn && controller.PickerSignInCancelled);
        results.Check("dismissing the header restores the hidden browser viewport",
            pickerControl.Bounds == visibleHost.ClientRectangle);
        await controller.SignInToPickerAsync();
        results.Check("reopening an in-progress login keeps the existing form and leaves its methods untouched",
            await core.ExecuteScriptAsync("window.fixtureFormInProgress === true && window.selectedMethod === null") == "true");
        await visibleHost.NavigateAsync("https://auth.openai.com/auth/error?fixture=private", timeout.Token);
        results.Check("the shell displays the new site without its path or query", header.Site.Text == "auth.openai.com");
        await controller.MonitorAsync();
        results.Check("a provider-reported error closes the authentication window and retains the reason",
            !visibleHost.Visible && controller.PickerFailed && controller.PickerMessage == "This fixture sign-in expired.");
        await controller.OpenChatPickerAsync();
        await controller.SignInToPickerAsync();
        await WaitForLoginFormAsync();
        signedIn = true;
        await visibleHost.NavigateAsync("https://chatgpt.com/", timeout.Token);
        await controller.MonitorAsync();
        results.Check("login retry closes the authenticated WebView and enables an empty conversation list",
            !visibleHost.Visible && controller.PickerReady && !controller.SigningIn && controller.PickerChats.Count == 0);
        await controller.PrepareExitAsync();
    }

    async Task RecordWebAuthnCapabilitiesAsync(CoreWebView2 core, CancellationToken token)
    {
        // A locally served HTTPS fixture can check advertised support without requesting any credentials.
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (args.Source == core.Source) received.TrySetResult(JsonSerializer.Deserialize<JsonElement>(args.WebMessageAsJson));
        }
        core.WebMessageReceived += OnMessage;
        try
        {
            await core.ExecuteScriptAsync("""
                void (async () => {
                    const key = window.PublicKeyCredential;
                    const available = async method => {
                        try { return await key?.[method]?.() ?? null; } catch { return null; }
                    };
                    chrome.webview.postMessage({
                        webAuthn: typeof key === 'function' && typeof navigator.credentials?.get === 'function',
                        platformAuthenticator: await available('isUserVerifyingPlatformAuthenticatorAvailable'),
                        conditionalMediation: await available('isConditionalMediationAvailable')
                    });
                })()
                """);
            var capabilities = await received.Task.WaitAsync(token);
            results.Add(new { name = "Capabilities reported by the isolated sign-in WebView on this machine",
                pass = true, runtime = core.Environment.BrowserVersionString, capabilities });
        }
        finally { core.WebMessageReceived -= OnMessage; }
    }
    async Task HiddenBrowserCheck() {
        var fixture = Path.Combine(root, "hidden-fixture");
        Directory.CreateDirectory(fixture);
        File.WriteAllText(Path.Combine(fixture, "index.html"), "<!doctype html><html><body><button data-testid='accounts-profile-button'>Account</button><div id='prompt-textarea' contenteditable='true'></div></body></html>");
        var control = new WebView2();
        var handshakeTrace = new ChatGptHandshakeTrace();
        using var host = new SetupBrowser(Path.Combine(root, "hidden-selftest-profile"), control, handshakeTrace: handshakeTrace);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(105));
        await host.InitializeAsync(timeout.Token);
        // This host is mapped entirely to a local fixture before any navigation.
        control.CoreWebView2.SetVirtualHostNameToFolderMapping("chatgpt.com", fixture, CoreWebView2HostResourceAccessKind.DenyCors);
        await host.NavigateAsync("https://chatgpt.com/index.html", timeout.Token);
        await control.CoreWebView2.ExecuteScriptAsync("history.replaceState({}, '', '/')");
        var page = await host.ReadAsync(timeout.Token);
        bool pass = !host.Visible && host.ClientSize.Width > 0 && host.ClientSize.Height > 0 && page.State == "signedIn" && page.Path == "/";
        results.Add(new { name = "setup: production hidden host initializes and reads a local mapped page without being shown", pass });
        if (!pass) throw new Exception("hidden browser failed");
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var request = new ServiceRequest("01234567890123456789012345678901", "connection", "connection", "Hoodwin service test", null);
        await control.CoreWebView2.ExecuteScriptAsync("document.body.innerHTML=" + JsonSerializer.Serialize(
            "<button data-testid='accounts-profile-button'>Account</button><main></main><form data-composer-placement='home'><div role='textbox' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>") + ";window.clicks=0;document.querySelector('[data-testid=send-button]').onclick=()=>{window.clicks++;document.querySelector('[role=textbox]').innerText='';history.replaceState({},'', '/c/" + chatId + "');document.querySelector('main').innerHTML=" + JsonSerializer.Serialize(
            "<div data-turn-key='service'><div data-message-author-role='user' data-message-id='service-user'>Hoodwin service test</div><div data-message-author-role='assistant' data-message-id='service-reply'><div class='markdown'>HOODWIN_OK " + request.Id + "</div></div><button data-testid='copy-turn-action-button'>Copy</button></div>") + ";}");
        ServiceRequest? saved = null;
        var phases = new List<ServicePhase>();
        await control.CoreWebView2.ExecuteScriptAsync("document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button style=display:none>Stop</button>');const originalSend=document.querySelector('[data-testid=send-button]').onclick;document.querySelector('[data-testid=send-button]').onclick=()=>{originalSend();document.querySelector('[data-testid=stop-button]').style.display='block'}");
        var exchange = host.ExchangeAsync(request, update => saved = update, timeout.Token, p => phases.Add(p.Phase));
        for (int i = 0; i < 30 && !phases.Contains(ServicePhase.WaitingForResponse); i++) await Task.Delay(100);
        pass = !exchange.IsCompleted && phases.Contains(ServicePhase.WaitingForResponse);
        results.Add(new { name = "handshake: matching acknowledgement with final controls still waits while generation is active", pass });
        if (!pass) throw new Exception("service finished before generation stopped");
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-testid=stop-button]').remove()");
        var receipt = await exchange;
        pass = receipt.ConversationId == chatId && saved?.MayHaveSent == true && saved?.MessageId == "service-user" && !host.Visible &&
            phases.SequenceEqual(new[] { ServicePhase.Preparing, ServicePhase.Sending, ServicePhase.ConfirmingSubmission, ServicePhase.WaitingForResponse });
        results.Add(new { name = "stage 2: production hidden host sends new-chat handshake and captures permanent route and message ID", pass });
        if (!pass) throw new Exception("service host failed");
        bool oldServiceRefused = false;
        try { await host.ExchangeAsync(saved!, _ => { }, timeout.Token); }
        catch (IOException ex) { oldServiceRefused = ex.Message.Contains("inactive_operation"); }
        pass = oldServiceRefused && await control.CoreWebView2.ExecuteScriptAsync("window.clicks") == "1";
        results.Add(new { name = "stage 2: a completed service receipt cannot authorize another history lookup or send", pass });
        if (!pass) throw new Exception("old service receipt was not refused");
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-testid=send-button]').disabled=true");
        using var cancel = new CancellationTokenSource(500);
        phases.Clear();
        try { await host.ExchangeAsync(request with { Id = "cancel", ConversationId = chatId }, _ => { }, cancel.Token, p => phases.Add(p.Phase)); }
        catch (OperationCanceledException) { }
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-testid=send-button]').disabled=false");
        await Task.Delay(400);
        pass = await control.CoreWebView2.ExecuteScriptAsync("window.clicks") == "1" &&
            phases.Contains(ServicePhase.WaitingForSend) && !phases.Contains(ServicePhase.WaitingForResponse);
        results.Add(new { name = "stage 2: cancelled preparation never submits later", pass });
        if (!pass) throw new Exception("cancel left a sender running");
        await CheckHandshakeDispatchRetryAsync(host, control, chatId, timeout.Token);
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=textbox]').innerText='';window.userSends=0;document.querySelector('[data-testid=send-button]').onclick=()=>{window.userSends++;let n=window.userSends;let text=document.querySelector('[role=textbox]').innerText;document.querySelector('[role=textbox]').innerText='';let turn=document.createElement('div');turn.setAttribute('data-turn-key','ordinary'+n);let user=document.createElement('div');user.setAttribute('data-message-author-role','user');user.setAttribute('data-message-id','ordinary-user'+n);user.innerText=text;turn.append(user);let answer=document.createElement('div');answer.setAttribute('data-message-author-role','assistant');answer.innerHTML='<div class=markdown>Increment one</div>';turn.append(answer);document.querySelector('main').append(turn);setTimeout(()=>answer.querySelector('.markdown').innerText='Increment one\\nIncrement two',650);setTimeout(()=>turn.insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>'),1000)}");
        ServiceRequest? ordinarySaved = null;
        var frozen = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "first\n  second", chatId);
        Task<string>? edited = null;
        bool conflict = false;
        try {
            await host.SendUserAsync(frozen, update => {
                ordinarySaved = update;
                if (update.MayHaveSent && edited == null)
                    edited = control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=textbox]').textContent = 'first second'");
            }, _ => { }, timeout.Token);
        } catch (IOException ex) {
#if HOODWIN_LOCALIZATION
            conflict = ex.Message == Hoodwin.Localization.UiMessage.Resource("DraftPreservedReason", "draft_changed").ToString();
#else
            conflict = ex.Message.Contains("draft_changed");
#endif
        }
        if (edited != null) await edited;
        results.Check("ordinary Send preserves an edit made at the dispatch checkpoint and restores the unsent receipt",
            conflict && ordinarySaved is { MayHaveSent: false, MessageId: null } &&
            await control.CoreWebView2.ExecuteScriptAsync("window.userSends === 0 && document.querySelector('[role=textbox]').textContent === 'first second'") == "true");
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=textbox]').replaceChildren()");
        await control.CoreWebView2.ExecuteScriptAsync(
            "document.querySelector('[data-testid=send-button]').addEventListener('click', () => " +
            "window.submittedText = document.querySelector('[role=textbox]').innerText, true)");
        for (int n = 1; n <= 2; n++) {
            var updates = new List<string>();
            var ordinary = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "[Hoodwin | game=literal]\r\n  Same  text\t🦊  ", chatId)
                { GeneratedPrefix = "[Hoodwin | game=Cyberpunk2077]" };
            var ordinaryReceipt = await host.SendUserAsync(ordinary, value => ordinarySaved = value, value => updates.Add(value.Text), timeout.Token);
            var received = await control.CoreWebView2.ExecuteScriptAsync("window.submittedText");
            pass = JsonSerializer.Deserialize<string>(received) == "[Hoodwin | game=Cyberpunk2077] [Hoodwin | game=literal]\n  Same  text\t🦊  ";
            results.Add(new { name = "user prefix, literal text and spacing reach the local Send button " + n, pass });
            if (!pass) throw new InvalidDataException("The local page received different ordinary message text: " + received);
            pass = ordinaryReceipt.MessageId == "ordinary-user" + n && updates.Distinct().Count() >= 2 && updates.Last().Contains("\n") && !host.Visible;
            results.Add(new { name = "stage 3: hidden production host streams repeated ordinary message " + n + " with its own ID", pass });
            if (!pass) throw new Exception("ordinary stream or association failed");
        }
        bool oldOrdinaryRefused = false;
        await control.CoreWebView2.ExecuteScriptAsync("window.oldReads=0;for(const e of document.querySelectorAll('main [data-message-author-role]'))for(const name of ['innerText','textContent'])Object.defineProperty(e,name,{configurable:true,get(){window.oldReads++;throw Error('old_history_read')}})");
        try { await host.SendUserAsync(ordinarySaved!, _ => { }, _ => { }, timeout.Token); }
        catch (OrdinaryTurnException ex) { oldOrdinaryRefused = ex.Failure == OrdinaryTurnFailure.ReplyInterrupted; }
        pass = oldOrdinaryRefused && await control.CoreWebView2.ExecuteScriptAsync("window.userSends===2&&window.oldReads===0") == "true";
        results.Add(new { name = "stage 3: old ordinary receipt is refused without reading transcript text or sending", pass });
        if (!pass) throw new Exception("old ordinary receipt was not refused");
        await HiddenImageChecks(host, control, handshakeTrace, chatId, timeout.Token);
        await IncomingImageChecks(host, control, chatId, timeout.Token);
        await ChatGptReplyImageChecks.RunAsync(root, fixture, host, chatId, results.Check, timeout.Token);
        await ChatGptHandshakeDiagnosticsChecks.RunAsync(root, host, handshakeTrace, chatId, results.Check, timeout.Token);
    }

    async Task CheckHandshakeDispatchRetryAsync(SetupBrowser host, WebView2 control, string chatId, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("N");
        var request = new ServiceRequest(id, "connection", "connection", $"[Hoodwin service {id}]\nCheck connection", chatId);
        var core = control.CoreWebView2;
        await core.ExecuteScriptAsync($$"""
            window.recoveredSends=[];
            document.querySelector('[data-testid=send-button]').onclick=() => {
              const editor=document.querySelector('[role=textbox]');
              const text=editor.innerText;
              window.recoveredSends.push(text);
              editor.replaceChildren();
              const turn=document.createElement('article');
              turn.dataset.turnKey='recovered';
              turn.innerHTML='<div data-message-author-role="user" data-message-id="recovered-user"></div>' +
                '<div data-message-author-role="assistant"><div class="markdown">HOODWIN_OK {{id}}</div></div>' +
                '<button data-testid="copy-turn-action-button">Copy</button>';
              turn.firstElementChild.innerText=text;
              document.querySelector('main').append(turn);
            };
            """);
        Task<string>? remount = null;
        bool restoredUnsent = false;
        var receipt = await host.ExchangeAsync(request, update => {
            if (update.MayHaveSent && remount == null)
                remount = core.ExecuteScriptAsync("{ const editor=document.querySelector('[role=textbox]'); editor.replaceWith(editor.cloneNode(true)); }");
            else if (!update.MayHaveSent && remount != null)
                restoredUnsent = true;
        }, token);
        results.Check("handshake: a zero-click dispatch conflict restores the unsent checkpoint and sends the same request once",
            restoredUnsent && receipt.MessageId == "recovered-user" &&
            JsonSerializer.Deserialize<string[]>(await core.ExecuteScriptAsync("window.recoveredSends"))!.SequenceEqual(new[] { request.Text }));
    }

    async Task IncomingImageChecks(SetupBrowser host, WebView2 control, string chatId, CancellationToken token)
    {
        void Check(string name, bool pass) { results.Add(new { name = "incoming media: " + name, pass }); if (!pass) throw new Exception(name); }
        static bool HasPixels(ReceivedImage image)
        {
            if (image.Bytes == null) return false;
            using var stream = new MemoryStream(image.Bytes);
            using var decoded = new Bitmap(stream);
            return decoded.Width == image.Width && decoded.Height == image.Height;
        }
        using var bitmap = new Bitmap(160, 90); using var stream = new MemoryStream();
        using (var g = Graphics.FromImage(bitmap)) g.Clear(System.Drawing.Color.CornflowerBlue);
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        string data = "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
        await control.CoreWebView2.ExecuteScriptAsync("document.body.innerHTML=" + JsonSerializer.Serialize("<main><div data-message-author-role='user' data-message-id='fixture-existing-user'></div></main><form><div id='prompt-textarea' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>") + ";window.incomingSends=0;document.querySelector('button').onclick=()=>{let n=++window.incomingSends;let editor=document.querySelector('#prompt-textarea');let turn=document.createElement('article');let user=document.createElement('div');user.dataset.messageAuthorRole='user';user.dataset.messageId='incoming-user-'+n;user.innerText=editor.innerText;editor.innerText='';turn.append(user);let answer=document.createElement('div');answer.dataset.messageAuthorRole='assistant';answer.dataset.messageId='incoming-answer-'+n;let content=document.createElement('div');content.className='markdown';if(n>1)content.innerText='Mixed text\\nsecond line';answer.append(content);turn.append(answer);document.querySelector('main').append(turn);let stop=document.createElement('button');stop.dataset.testid='stop-button';document.body.append(stop);let img=document.createElement('img');img.src=" + JsonSerializer.Serialize(data) + ";content.append(img);Object.defineProperty(img,'complete',{configurable:true,get:()=>false});setTimeout(()=>{delete img.complete;stop.remove();turn.insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>')},700);if(n===2){let bad=document.createElement('img');bad.src='data:image/png;base64,broken';content.append(bad);let duplicate=img.cloneNode();content.append(duplicate);let avatar=img.cloneNode();avatar.alt='avatar';answer.append(avatar)}};");
        ServiceRequest? saved = null;
        for (int n = 1; n <= 3; n++) {
            var updates = new List<ResponseContent>();
            var receipt = await host.SendUserAsync(new(Guid.NewGuid().ToString("N"), "user", "user", "Repeated\nquestion", chatId), r => saved = r, updates.Add, token);
            var last = updates.Last();
            Check("image-only/mixed/following answer " + n + " completes with correct ID and pixels", receipt.MessageId == "incoming-user-" + n && last.GenerationComplete && HasPixels(last.Images[0]) && last.Images.Length == (n == 2 ? 2 : 1) && (n == 1 ? last.Text == "" : last.Text.Contains("second line")));
            Check("loading is independent of generation " + n, updates.Any(u => u.Images.Any(i => i.State == "loading") && !u.GenerationComplete));
            if (n == 2) Check("broken image settles without losing text or duplicating images", last.Images[1].State == "unavailable" && last.Text.Contains("Mixed text"));
        }
        bool oldMediaRefused = false;
        try { await host.SendUserAsync(saved!, _ => { }, _ => { }, token); }
        catch (OrdinaryTurnException ex) { oldMediaRefused = ex.Failure == OrdinaryTurnFailure.ReplyInterrupted; }
        Check("old receipt cannot reload remote media or send again", oldMediaRefused && await control.CoreWebView2.ExecuteScriptAsync("window.incomingSends") == "3");
        // Structure observed in the user's live page: generated media has an ID,
        // but no assistant role/search-unit marker. Its final action is Copy image.
        var galleryHtml = "<div data-turn-key='gallery-turn'><div data-chatgpt-search-unit-key='g:user' data-chatgpt-search-message-ids='gallery-user'>Earlier request</div>" +
            "<div class='turn-action-controls'><button aria-label='Copy message'>Copy</button></div>" +
            "<div data-chatgpt-search-message-ids='generated-reply'><div data-testid='generated-image-gallery'><button data-testid='generated-image-preview'><img src='" + data + "'></button></div></div>" +
            "<button data-testid='copy-turn-action-button'>Earlier text action</button></div>" +
            "<div data-turn-key='later'><div data-chatgpt-search-unit-key='l:user' data-chatgpt-search-message-ids='later-user'>Later request</div>" +
            "<div data-testid='generated-image-gallery'><img src='data:image/png;base64,broken'></div><div class='turn-action-controls'><button aria-label='Copy image'>Copy</button></div></div>";
        await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('[data-testid=send-button]').onclick=()=>{window.incomingSends++;document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(galleryHtml.Split("<div data-turn-key='later'>")[0]) +
            ");setTimeout(()=>document.querySelector('[data-turn-key=gallery-turn]').insertAdjacentHTML('beforeend','<div class=turn-action-controls><button aria-label=\"Copy image\">Copy</button></div>'),1000)}");
        var galleryUpdates = new List<ResponseContent>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var galleryRequest = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Earlier request", chatId);
        bool laterAdded = false;
        await host.SendUserAsync(galleryRequest, _ => { }, update => {
            galleryUpdates.Add(update);
            if (!laterAdded) { laterAdded = true; _ = control.CoreWebView2.ExecuteScriptAsync("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize("<div data-turn-key='later'>" + galleryHtml.Split("<div data-turn-key='later'>")[1]) + ")"); }
        }, token);
        Check("active roleless gallery reads only its own image and waits for its own controls", clock.Elapsed.TotalSeconds >= 2.8 && galleryUpdates.Last().Text == "" && galleryUpdates.Last().Images is [var received] && HasPixels(received) && galleryUpdates.Last().GenerationComplete && await control.CoreWebView2.ExecuteScriptAsync("window.incomingSends") == "4");
    }

    async Task HiddenImageChecks(SetupBrowser host, WebView2 control, ChatGptHandshakeTrace trace, string chatId, CancellationToken token)
    {
        void Check(string name, bool pass) { results.Add(new { name = "stage 5 host: " + name, pass }); if (!pass) throw new Exception(name); }
        using var bitmap = new Bitmap(2, 2); using var stream = new MemoryStream(); bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        byte[] png = stream.ToArray();
        using var jpegStream = new MemoryStream(); bitmap.Save(jpegStream, System.Drawing.Imaging.ImageFormat.Jpeg);
        byte[] jpeg = jpegStream.ToArray();
        string dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
        async Task EvalHost(string script) => await control.CoreWebView2.ExecuteScriptAsync(script);
        await EvalHost("document.body.innerHTML=" + JsonSerializer.Serialize("<main><div data-message-author-role='user' data-message-id='fixture-existing-user'></div></main><form data-composer-placement='thread'><div role='textbox' contenteditable='true'></div><input type='file' accept='image/png,image/jpeg'><button type='button' data-testid='send-button'>Send</button></form>") + ";window.imageSends=0;window.uploads=0;delete window.__hoodwinUpload;");
        await EvalHost("document.querySelector('input').onchange=function(){if(!this.files.length)return;window.uploads++;let img=document.createElement('img');img.src=" + JsonSerializer.Serialize(dataUrl) + ";document.querySelector('form').append(img);let remove=document.createElement('button');remove.type='button';remove.dataset.testid='remove-image-button';remove.setAttribute('aria-label','إزالة');remove.onclick=()=>{img.remove();remove.remove();document.querySelector('input').value=''};document.querySelector('form').append(remove)};" +
            "document.querySelector('[data-testid=send-button]').onclick=()=>{window.imageSends++;let n=window.imageSends;let editor=document.querySelector('[role=textbox]');let text=editor.innerText;editor.innerText='';document.querySelector('input').value='';document.querySelector('[data-testid=remove-image-button]')?.click();let turn=document.createElement('div');turn.dataset.turnKey='image'+n;let user=document.createElement('div');user.dataset.messageAuthorRole='user';user.dataset.messageId='image-user'+n;user.innerText=text;let img=document.createElement('img');img.src=" + JsonSerializer.Serialize(dataUrl) + ";user.append(img);turn.append(user);let answer=document.createElement('div');answer.dataset.messageAuthorRole='assistant';answer.innerHTML='<div class=markdown>Image increment one</div>';turn.append(answer);document.querySelector('main').append(turn);let stop=document.createElement('button');stop.dataset.testid='stop-button';document.body.append(stop);setTimeout(()=>answer.querySelector('.markdown').innerText='Image increment one\\nImage increment two',650);setTimeout(()=>{stop.remove();turn.insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>')},1200)}");
        ServiceRequest? saved = null;
        await EvalHost("(()=>{const input=document.querySelector('input');const previous=input.onchange;input.onchange=function(){if(this.files.length){window.uploadedType=this.files[0].type;window.uploadedName=this.files[0].name;this.files[0].arrayBuffer().then(b=>window.uploadedSignature=Array.from(new Uint8Array(b).slice(0,3)).join(','))}return previous.call(this)}})()");
        for (int n = 1; n <= 3; n++) {
            bool submittedBeforeComplete = false;
            var updates = new List<string>();
            var request = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", n < 3 ? "" : "Comment\r\nsecond line", chatId,
                ImageName: "hoodwin-" + n + (n == 3 ? ".jpg" : ".png"), ImageMime: n == 3 ? "image/jpeg" : null)
                { ImageBytes = n == 3 ? jpeg : png, GeneratedPrefix = "[Hoodwin | game=Cyberpunk2077]" };
            var receipt = await host.SendUserAsync(request, update => { saved = update; if (update.MessageId != null) submittedBeforeComplete = true; }, text => updates.Add(text.Text), token);
            Check("image " + n + " has correct ID, incremental response and hidden host", receipt.MessageId == "image-user" + n && submittedBeforeComplete && updates.Distinct().Count() >= 2 && !host.Visible);
            var received = await control.CoreWebView2.ExecuteScriptAsync($"document.querySelector('[data-message-id=image-user{n}]').innerText");
            Check("image " + n + " reaches the page with its exact prefix and caption", JsonSerializer.Deserialize<string>(received) ==
                (n < 3 ? "[Hoodwin | game=Cyberpunk2077]" : "[Hoodwin | game=Cyberpunk2077] Comment\nsecond line"));
            if (n == 3) Check("JPEG bytes, extension and MIME reach the native File unchanged", saved?.ImageMime == "image/jpeg" && await control.CoreWebView2.ExecuteScriptAsync("window.uploadedType==='image/jpeg' && window.uploadedName==='hoodwin-3.jpg' && window.uploadedSignature==='255,216,255'") == "true");
        }
        bool oldImageRefused = false;
        try { await host.SendUserAsync(saved! with { ImageBytes = null }, _ => { }, _ => { }, token); }
        catch (OrdinaryTurnException ex) { oldImageRefused = ex.Failure == OrdinaryTurnFailure.ReplyInterrupted; }
        Check("old image receipt is refused without upload or duplicate send", oldImageRefused && await control.CoreWebView2.ExecuteScriptAsync("[window.imageSends,window.uploads]") == "[3,3]");

        var cancelRequest = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Cancelled upload", chatId, ImageName: "cancel.png")
            { ImageBytes = png, GeneratedPrefix = "[Hoodwin | game=Cyberpunk2077]" };
        // A cancelled token would throw immediately if discard entered the browser loop.
        await host.DiscardUserDraftAsync(cancelRequest, new CancellationToken(canceled: true));
        Check("discard before the preparation checkpoint never enters the browser", await control.CoreWebView2.ExecuteScriptAsync("window.imageSends") == "3");
        ServiceRequest? cancelled = null;
        using (var cancel = new CancellationTokenSource(150)) {
            try { await host.SendUserAsync(cancelRequest, value => cancelled = value, _ => { }, cancel.Token); }
            catch (OperationCanceledException) { }
        }
        await Task.Delay(1100);
        Check("cancelled upload never leaves an asynchronous sender", cancelled?.MayHaveSent == false && await control.CoreWebView2.ExecuteScriptAsync("window.imageSends") == "3");
        await host.DiscardUserDraftAsync(cancelled!, token);
        Check("cancel removes owned native attachment and comment", await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=textbox]').innerText==='' && !document.querySelector('form img') && document.querySelector('input').files.length===0") == "true");

        // Simulate a crash after the durable possible-send checkpoint, before click.
        ServiceRequest? uncertain = null;
        try { await host.SendUserAsync(cancelRequest with { Id = Guid.NewGuid().ToString("N"), ImageName = "uncertain.png" }, value => {
            uncertain = value; if (value.MayHaveSent) throw new IOException("Simulated interruption before dispatch");
        }, _ => { }, token); } catch (IOException) { }
        bool refused = false;
        try { await host.SendUserAsync(uncertain! with { ImageBytes = null }, _ => { }, _ => { }, token); }
        catch (OrdinaryTurnException ex) { refused = ex.Failure == OrdinaryTurnFailure.ReplyUnconfirmed; }
        Check("uncertain missing image refuses history lookup and resend after restart", refused && await control.CoreWebView2.ExecuteScriptAsync("window.imageSends") == "3");

        await host.DiscardUserDraftAsync(uncertain! with { MayHaveSent = false }, token);
        var priorUploads = JsonSerializer.Deserialize<int>(await control.CoreWebView2.ExecuteScriptAsync("window.uploads"));
        await EvalHost("window.qaInput=document.querySelector('input');window.qaInput.remove();setTimeout(()=>document.querySelector('form').append(window.qaInput),850)");
        var delayed = await host.SendUserAsync(cancelRequest with { Id = Guid.NewGuid().ToString("N"), Text = "Wait for file picker" },
            _ => { }, _ => { }, token);
        Check("late file picker sends the original caption once", delayed.MessageId == "image-user4" &&
            await control.CoreWebView2.ExecuteScriptAsync("[window.imageSends,window.uploads]") == $"[4,{priorUploads + 1}]");

        await EvalHost("""
            window.qaInput.remove();
            document.body.insertAdjacentHTML('beforeend', '<form id="private-fixture-form"></form>');
            document.querySelector('form[data-composer-placement]').insertAdjacentHTML('beforeend', `
                <div id="blocked-upload-fields">
                    <input type="file" capture disabled accept="application/x-private-fixture-type">
                    <article><input type="file" aria-disabled="true"></article>
                    <div inert><input type="file" form="private-fixture-form"></div>
                    <div data-turn-key="private-fixture-turn"><input type="file"></div>
                </div>`);
            """);
        ServiceRequest? blocked = null;
        bool returned = false;
        string attachmentNotice = Hoodwin.Localization.UiLanguage.Format("NotSentPrefix",
            Hoodwin.Localization.UiLanguage.Get("WebImageAttachmentUnavailable"));
        var uploadDiagnostics = Path.Combine(root, "image-input-diagnostics");
        trace.Dom.SetEnabled(true, uploadDiagnostics);
        try { await host.SendUserAsync(cancelRequest with { Id = Guid.NewGuid().ToString("N"), Text = "Return blocked screenshot" },
            update => blocked = update, _ => { }, token); }
        catch (UnsentImageException ex) { returned = ex.Message == attachmentNotice; }
        finally { trace.Dom.SetEnabled(false, uploadDiagnostics); }
        Check("four ineligible upload fields return a localized attachment notice and leave the screenshot unsent", returned &&
            blocked is { MayHaveSent: false, MessageId: null } &&
            await control.CoreWebView2.ExecuteScriptAsync("window.imageSends") == "4");
        string traceText = File.ReadAllText(Path.Combine(uploadDiagnostics, ChatGptDomTrace.ReplyFileName));
        var traceLines = traceText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var start = JsonDocument.Parse(traceLines.First());
        using var lastUpload = JsonDocument.Parse(traceLines.Last());
        var evidence = lastUpload.RootElement.GetProperty("lastUploadInput");
        var fields = evidence.GetProperty("fields");
        Check("opt-in upload report captures each rejection condition without page content or identifiers",
            start.RootElement.GetProperty("schemaVersion").GetInt32() == 4 &&
            evidence.GetProperty("mime").GetString() == "png" && evidence.GetProperty("result").GetString() == "missing" &&
            evidence.GetProperty("local").GetInt32() == 4 && evidence.GetProperty("eligible").GetInt32() == 0 &&
            fields.GetArrayLength() == 4 &&
            fields[0].Flag("capture") && fields[0].Flag("disabled") && fields[0].Field("formOwner") == "active" &&
            fields[1].Flag("ariaDisabled") && fields[1].Flag("article") && !fields[1].Flag("messageMarker") &&
            fields[2].Flag("inert") && fields[2].Field("formOwner") == "other" &&
            fields[3].Flag("messageMarker") && !fields[3].Flag("article") &&
            !traceText.Contains("Return blocked screenshot") && !traceText.Contains("cancel.png") && !traceText.Contains("private-fixture"));
        Check("unchanged upload details are written only once across preparation retries", traceLines.Length == 3);
        await host.DiscardUserDraftAsync(blocked!, token);
        await EvalHost("document.querySelector('#blocked-upload-fields').remove();document.querySelector('#private-fixture-form').remove();document.querySelector('form').append(window.qaInput)");
        var retried = await host.SendUserAsync(cancelRequest with { Id = Guid.NewGuid().ToString("N"), Text = "Explicit retry after input is restored" },
            _ => { }, _ => { }, token);
        Check("retry follows the known-unsent failure without reconnect or duplicate send", retried.MessageId == "image-user5" &&
            await control.CoreWebView2.ExecuteScriptAsync("window.imageSends") == "5");

        await EvalHost("(()=>{const input=window.qaInput;const original=input.onchange;input.onchange=function(){original.call(this);if(this.files.length)document.querySelector('form').insertAdjacentHTML('beforeend','<div role=alert>Upload failed</div>')}})()");
        ServiceRequest? uploadFailed = null;
        bool uploadReturned = false;
        try { await host.SendUserAsync(cancelRequest with { Id = Guid.NewGuid().ToString("N"), Text = "Failed attachment" },
            update => uploadFailed = update, _ => { }, token); }
        catch (UnsentImageException ex) { uploadReturned = ex.Message == attachmentNotice; }
        await EvalHost("document.querySelector('[role=textbox]').textContent='New browser draft';document.querySelector('[role=alert]').remove()");
        await host.DiscardUserDraftAsync(uploadFailed!, token);
        Check("failed upload removes only the owned file and preserves a newer site caption", uploadReturned &&
            uploadFailed is { MayHaveSent: false } &&
            await control.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=textbox]').innerText==='New browser draft' && !document.querySelector('form img') && window.imageSends===5") == "true");
    }

    async Task ImageChecks()
    {
        var adapter = BrowserScripts.Service.Replace("https://chatgpt.com", "https://nova-fixture.test");
        const string chat = "12345678-1234-1234-1234-123456789abc";
        using var bitmap = new Bitmap(2, 2); using var output = new MemoryStream(); bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        var data = Convert.ToBase64String(output.ToArray());
        var operationId = Guid.NewGuid().ToString("N");
        var payload = new { id = "image-fixture", kind = "user", conversationId = chat, messageId = (string?)null, text = "", imageName = "hoodwin-image-fixture.png", imageData = data };
        async Task<JsonElement> Call(string action, object? value = null) {
            var fields = JsonSerializer.SerializeToElement(value ?? payload).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value); fields["action"] = action; fields["operationId"] = operationId;
            return JsonSerializer.Deserialize<JsonElement>(await browser.CoreWebView2.ExecuteScriptAsync(adapter + "(" + JsonSerializer.Serialize(fields) + ")"));
        }
        void Check(string name, bool pass) { results.Add(new { name = "stage 5 DOM: " + name, pass }); if (!pass) throw new Exception(name); }
        await Eval("document.body.innerHTML=" + JsonSerializer.Serialize("<main><div data-message-author-role='user' data-message-id='old-image'><img src='x'></div></main><form><div id='prompt-textarea' contenteditable='true'></div><input type='file' accept='image/png'><button type='button' data-testid='send-button'>Send</button></form>") + ";history.replaceState({},'', '/c/" + chat + "');delete window.__hoodwinUpload;window.clicks=0;document.querySelector('button').onclick=()=>window.clicks++;");
        var baseline = await Call("inspect");
        Check("image baseline is ready before preparation", baseline.GetProperty("state").GetString() == "baseline");
#if HOODWIN_DATA_MINIMIZATION
        Check("image baseline exposes no prior message IDs to the host", baseline.EnumerateObject().Count() == 1);
#else
        Check("image baseline identifies the mounted user message", baseline.GetProperty("ids")[0].GetString() == "old-image");
#endif
        Check("old image-only turn cannot confirm a new send", (await Call("inspect")).GetProperty("state").GetString() == "absent");
        await Eval("document.querySelector('#prompt-textarea').innerText='Keep draft'");
        Check("image preparation preserves unrelated text", (await Call("prepare")).GetProperty("reason").GetString() == "existing_draft");
        await Eval("document.querySelector('#prompt-textarea').innerText='';document.querySelector('form').insertAdjacentHTML('beforeend','<img src=x>')");
        Check("image preparation preserves unrelated attachment", (await Call("prepare")).GetProperty("reason").GetString() == "existing_attachment");
        await Eval("document.querySelector('form img').remove();document.querySelector('input').onchange=function(){if(!this.files.length)return;window.uploadedName=this.files[0].name;window.uploadedSize=this.files[0].size;let image=document.createElement('img');image.src='data:image/png;base64," + data + "';document.querySelector('form').append(image)}");
        Check("file preparation alone cannot send", (await Call("prepare")).GetProperty("state").GetString() == "not_ready" && await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "0");
        Check("PNG bytes and filename reach File in memory", await browser.CoreWebView2.ExecuteScriptAsync("window.uploadedName==='hoodwin-image-fixture.png' && window.uploadedSize===" + output.Length) == "true");
        await Eval("document.querySelector('form').insertAdjacentHTML('beforeend','<div role=progressbar></div>')");
        await Task.Delay(850);
        Check("upload progress blocks native send even with enabled button", (await Call("send")).GetProperty("state").GetString() == "not_ready");
        await Eval("document.querySelector('[role=progressbar]').remove();document.querySelector('form').insertAdjacentHTML('beforeend','<div role=alert>Upload failed</div>')");
        Check("upload error is explicit and has no send", (await Call("prepare")).GetProperty("reason").GetString() == "image_upload_failed" && await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "0");
        await Eval("document.querySelector('[role=alert]').remove()"); await Call("prepare"); await Task.Delay(850);
        Check("stable loaded preview permits explicit image-only send", (await Call("prepare")).GetProperty("state").GetString() == "prepared" && (await Call("send")).GetProperty("state").GetString() == "clicked");
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend','<div data-turn-key=new><div data-message-author-role=user data-message-id=new-image><img src=x></div><div data-message-author-role=assistant><div class=markdown>Partial image answer</div></div></div>')");
        var receipt = await Call("inspect");
        Check("image-only user ID confirms submission before completion", receipt.GetProperty("messageId").GetString() == "new-image" && receipt.GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-turn-key=new]').insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>');document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
        Check("image final controls with active generation cannot complete", (await Call("inspect")).GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-testid=stop-button]').remove()");
        Check("image completion requires own final controls and stopped generation", (await Call("inspect")).GetProperty("state").GetString() == "complete");
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend','<div data-message-author-role=user data-message-id=later-image><img src=x></div>')");
        Check("established image ownership does not switch to a later image", (await Call("inspect")).GetProperty("messageId").GetString() == "new-image");
        var anchored = new { payload.id, payload.kind, payload.conversationId, messageId = "new-image", payload.text, payload.imageName };
        Check("exact active image ID ignores later images", (await Call("inspect", anchored)).GetProperty("text").GetString() == "Partial image answer");
        await Eval("let media=document.createElement('img');media.src='data:image/png;base64," + data + "';Object.defineProperty(media,'complete',{get:()=>false});document.querySelector('.markdown').append(media)");
        var loading = await Call("inspect", anchored);
        Check("generation evidence is independent of a deferred image", loading.GetProperty("state").GetString() == "complete" && loading.GetProperty("images")[0].GetProperty("state").GetString() == "loading");
        await Eval("for(const e of window.__hoodwinResponseMedia.entries.values())e.started-=31000");
        Check("deferred image reaches bounded unavailable state", (await Call("inspect", anchored)).GetProperty("images")[0].GetProperty("state").GetString() == "unavailable");
        await Eval("document.querySelector('[data-turn-key=new] .markdown').replaceChildren()");
        var responseMedia = new ResponseMedia();
        for (int imageCount = 1; imageCount <= 12; imageCount++) {
            bitmap.SetPixel(0, 0, Color.FromArgb(imageCount, 0, 0));
            using var png = new MemoryStream();
            bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            string imageHtml = $"<img src='data:image/png;base64,{Convert.ToBase64String(png.ToArray())}'>";
            await Eval("document.querySelector('[data-turn-key=new] .markdown').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(imageHtml) + ")");
            if (imageCount < 8) continue;

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = await Call("inspect", anchored);
            while (snapshot.GetProperty("images").EnumerateArray().Any(i => i.GetProperty("state").GetString() == "loading") &&
                   timer.Elapsed < TimeSpan.FromSeconds(5)) {
                await Task.Delay(50);
                snapshot = await Call("inspect", anchored);
            }
            var records = snapshot.GetProperty("images").EnumerateArray().Select(i =>
                (Id: i.GetProperty("id").GetString()!, State: i.GetProperty("state").GetString()!)).ToArray();
            var parsed = responseMedia.Read(snapshot, true).Images;
            Check($"adapter and receiver deliver all {imageCount} distinct images in order",
                records.Length == imageCount && records.Select(i => i.Id).Distinct().Count() == imageCount &&
                parsed.Select(i => (i.Id, i.State)).SequenceEqual(records) &&
                parsed.All(i => i.State == "ready" && i.Bytes is { Length: > 0 }));
        }
        operationId = Guid.NewGuid().ToString("N");
        var ambiguous = new { id = "ambiguous-image-fixture", payload.kind, payload.conversationId, payload.text, imageName = "ambiguous.png", imageData = data };
        await Eval("document.querySelector('input').value='';document.querySelector('form img').remove();delete window.__hoodwinUpload");
        await Call("inspect", ambiguous); await Call("prepare", ambiguous); await Task.Delay(100); await Call("prepare", ambiguous); await Task.Delay(850);
        Check("ambiguous-image fixture dispatches one owned native send", (await Call("prepare", ambiguous)).GetProperty("state").GetString() == "prepared" && (await Call("send", ambiguous)).GetProperty("state").GetString() == "clicked");
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend','<div data-message-author-role=user data-message-id=fresh-image-one><img src=x></div><div data-message-author-role=user data-message-id=fresh-image-two><img src=x></div>');for(const e of document.querySelectorAll('[data-message-id^=fresh-image]'))Object.defineProperty(e,'innerText',{get(){throw Error('ambiguous_candidate_read')}})");
        Check("two fresh image IDs reject association before candidate text reads", (await Call("inspect", ambiguous)).GetProperty("reason").GetString() == "ambiguous_image_message");
    }

    async Task ConnectionComposerChecks(string chat, Func<string, object?, Task<JsonElement>> call)
    {
        const string page = """
            <main><div data-message-author-role="user" data-message-id="baseline"></div></main>
            <form data-composer-placement="thread">
              <div role="textbox" contenteditable="true"></div>
              <button type="button" data-testid="send-button" disabled
                onclick="window.submitted.push(this.form.querySelector('[role=textbox]').innerText)">Send</button>
            </form>
            """;
        const string editor = "document.querySelector('[role=textbox]')";
        const string enableSend = "document.querySelector('[data-testid=send-button]').disabled=false";
        const string replaceForm = "{ const form=document.querySelector('form'); form.replaceWith(form.cloneNode(true)); }";
        async Task<(object Request, string Text)> StartWaitingAsync(string beforePrepare = "")
        {
            string id = Guid.NewGuid().ToString("N");
            string text = $"[Hoodwin service {id}]\nConnection check.\nWhat is your name?\nReply with HOODWIN_OK {id}.\nInclude your name.";
            var request = new { id, kind = "connection", conversationId = chat, text };
            await Eval($"document.body.innerHTML={JsonSerializer.Serialize(page)}; history.replaceState({{}},'', '/c/{chat}'); window.submitted=[]; {beforePrepare}");
            await call("inspect", request);
            if ((await call("prepare", request)).GetProperty("state").GetString() != "not_ready")
                throw new InvalidOperationException("The handshake fixture must begin with a prepared draft waiting for Send.");
            return (request, text);
        }

        async Task<bool> SendExactAsync(object handshake, string expected) =>
            (await call("prepare", handshake)).GetProperty("state").GetString() == "prepared" &&
            (await call("send", handshake)).GetProperty("state").GetString() == "clicked" &&
            JsonSerializer.Deserialize<string[]>(await browser.CoreWebView2.ExecuteScriptAsync("window.submitted"))!
                .SequenceEqual(new[] { expected });

        var (handshake, expected) = await StartWaitingAsync();
        await Eval($"{{ const box={editor}; box.innerText=box.innerText; }} {replaceForm} {enableSend}");
        results.Check("handshake: a redraw while waiting preserves every line and sends the current request once",
            await SendExactAsync(handshake, expected));

        (handshake, expected) = await StartWaitingAsync(
            $"{editor}.addEventListener('input', e => {{ e.target.replaceWith(e.target.cloneNode(true)); {enableSend}; }}, {{once:true}})");
        results.Check("handshake: replacing the editor during input waits for a new prepare before sending once",
            await SendExactAsync(handshake, expected));

        (handshake, expected) = await StartWaitingAsync(editor + ".textContent='Existing unsent draft'");
        results.Check("handshake: preparation replaces a pre-existing draft with the exact request",
            JsonSerializer.Deserialize<string>(await browser.CoreWebView2.ExecuteScriptAsync(editor + ".innerText")) == expected);
        await Eval($"{replaceForm} {editor}.textContent='Edited during preparation'; {enableSend}");
        results.Check("handshake: an edit while waiting cannot reach Send with the request",
            await SendExactAsync(handshake, expected));

        (handshake, expected) = await StartWaitingAsync();
        await Eval("""
            document.querySelector('form').insertAdjacentHTML('beforeend',
              '<div id="attachment" data-testid="attachment-preview"><img alt="Attachment"><button type="button" aria-label="إزالة"></button></div>');
            window.removeClicks=0;
            document.querySelector('#attachment button').onclick=e => {
              window.removeClicks++;
              const attachment=e.currentTarget.parentElement;
              window.finishNativeRemoval=() => attachment.remove();
            };
            """ + enableSend);
        results.Check("handshake: clicks native Remove and waits for the page to clear the attachment before Send",
            (await call("prepare", handshake)).GetProperty("state").GetString() == "not_ready" &&
            await browser.CoreWebView2.ExecuteScriptAsync("window.removeClicks === 1 && window.submitted.length === 0 && !!document.querySelector('#attachment img')") == "true");
        await Eval("window.finishNativeRemoval()");
        results.Check("handshake: sends only the exact request after native removal completes",
            await SendExactAsync(handshake, expected));

        (handshake, _) = await StartWaitingAsync();
        await Eval($"document.querySelector('form').append(document.createElement('img')); {enableSend}");
        var unresolved = await call("prepare", handshake);
        results.Check("handshake: a preview without a native removal control prevents Send",
            unresolved.GetProperty("state").GetString() is "error" or "not_ready" &&
            await browser.CoreWebView2.ExecuteScriptAsync("window.submitted.length === 0 && !!document.querySelector('form img')") == "true");

        (handshake, _) = await StartWaitingAsync();
        await Eval(enableSend);
        var ready = await call("prepare", handshake);
        await Eval(replaceForm);
        results.Check("handshake: replacing the ready form cannot inherit its Send",
            ready.GetProperty("state").GetString() == "prepared" &&
            (await call("send", handshake)).GetProperty("reason").GetString() == "draft_changed" &&
            await browser.CoreWebView2.ExecuteScriptAsync("window.submitted.length") == "0");
    }

    async Task ServiceChecks()
    {
        var adapter = BrowserScripts.Service.Replace("https://chatgpt.com", "https://nova-fixture.test");
        const string id = "12345678-1234-1234-1234-123456789abc";
        var payload = new { id = "service-one", kind = "connection", conversationId = id, messageId = (string?)null, text = "[Hoodwin service service-one]\r\nCheck connection" };
        var tokens = new Dictionary<string, string>();
        var dispatched = new HashSet<string>();
        async Task<JsonElement> Call(string action, object? p = null) {
            var fields = JsonSerializer.SerializeToElement(p ?? payload).EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value);
            var requestId = ((JsonElement)fields["id"]!).GetString()!;
            if (!tokens.TryGetValue(requestId, out var operationId)) tokens[requestId] = operationId = Guid.NewGuid().ToString("N");
            fields["action"] = action; fields["operationId"] = operationId; fields["mayHaveSent"] = dispatched.Contains(requestId);
            var result = JsonSerializer.Deserialize<JsonElement>(await browser.CoreWebView2.ExecuteScriptAsync(adapter + "(" + JsonSerializer.Serialize(fields) + ")"));
            if (action == "send" && result.GetProperty("state").GetString() == "clicked") dispatched.Add(requestId);
            return result;
        }
        await ConnectionComposerChecks(id, Call);
        void Check(string name, bool pass) { results.Add(new { name = "stage 2: " + name, pass }); if (!pass) throw new Exception(name); }
        await Eval("document.body.innerHTML=" + JsonSerializer.Serialize("<main><div data-message-author-role='user' data-message-id='fixture-existing-user'></div></main><form data-composer-placement='thread'><div role='textbox' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>") + ";history.replaceState({},'', '/c/" + id + "');window.clicks=0;document.querySelector('button').onclick=()=>window.clicks++");
        const string editor = "document.querySelector('[role=textbox]')";
        foreach (var (difference, requested, existing) in new[] {
            ("line break", "first\n  second", "first second"), ("spaces", "a b", "a  b"),
            ("emoji joiner", "👩‍💻", "👩💻"), ("whitespace-only draft", "", "  ")
        }) {
            var message = new { id = Guid.NewGuid().ToString("N"), kind = "user", conversationId = id, text = requested };
            await Eval(editor + ".textContent=" + JsonSerializer.Serialize(existing));
            await Call("inspect", message);
            Check("literal composer conflict preserves the draft and never clicks: " + difference,
                (await Call("prepare", message)).GetProperty("reason").GetString() == "existing_draft" &&
                JsonSerializer.Deserialize<string>(await browser.CoreWebView2.ExecuteScriptAsync(editor + ".textContent")) == existing &&
                await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "0");
        }
        var exact = new { id = "frozen-composer", kind = "user", conversationId = id, text = "first\r\n  👩‍💻" };
        await Eval(editor + ".replaceChildren()");
        await Call("inspect", exact);
        Check("a CRLF ordinary payload prepares with its literal spaces and emoji", (await Call("prepare", exact)).GetProperty("state").GetString() == "prepared");
        await Eval(editor + ".textContent='first  👩‍💻'");
        Check("a colliding edit after preparation preserves the editor and dispatches nothing",
            (await Call("send", exact)).GetProperty("reason").GetString() == "draft_changed" &&
            await browser.CoreWebView2.ExecuteScriptAsync(editor + ".textContent === 'first  👩‍💻' && window.clicks === 0") == "true");
        await Eval(editor + ".innerHTML='<p>first</p><p>  👩‍💻</p>';" + editor + ".replaceWith(" + editor + ".cloneNode(true))");
        Check("a replacement composer with identical text cannot inherit the prepared Send",
            (await Call("send", exact)).GetProperty("reason").GetString() == "draft_changed" &&
            await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "0");
        await Eval(editor + ".replaceChildren()");
        Check("wrong chat rejected", (await Call("prepare", new { id = "wrong", conversationId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", text = "Check" })).GetProperty("reason").GetString() == "wrong_chat");
        var userDraft = new { id = "ordinary-draft", kind = "user", conversationId = id, text = "Send from overlay" };
        await Call("inspect", userDraft);
        await Eval("document.querySelector('[role=textbox]').textContent='Preserve draft'");
        Check("ordinary Send preserves an existing draft", (await Call("prepare", userDraft)).GetProperty("reason").GetString() == "existing_draft");
        await Eval("document.querySelector('[role=textbox]').textContent='';document.querySelector('form').insertAdjacentHTML('beforeend','<img src=x>')");
        Check("ordinary Send preserves an existing attachment", (await Call("prepare", userDraft)).GetProperty("reason").GetString() == "existing_attachment");
        await Eval("document.querySelector('img').remove();document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
        Check("service baseline is captured without reading old messages", (await Call("inspect")).GetProperty("state").GetString() == "baseline");
        Check("generation blocks another send", (await Call("prepare")).GetProperty("reason").GetString() == "generation_in_progress");
        await Eval("document.querySelector('[data-testid=stop-button]').remove()");
        Check("preparation does not click send", (await Call("prepare")).GetProperty("state").GetString() == "prepared" && await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "0");
        Check("explicit send clicks once", (await Call("send")).GetProperty("state").GetString() == "clicked" && await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "1");
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize("<div data-turn-key='old'><div data-message-author-role='assistant'><div class='markdown'>OLD RESPONSE</div></div><button data-testid='copy-turn-action-button'>Copy</button></div><div data-turn-key='one'><div data-chatgpt-search-unit-key='one:user' data-chatgpt-search-message-ids='user-one'>[Hoodwin service service-one]<br>Check&nbsp; connection</div><div data-chatgpt-search-unit-key='one:assistant' data-chatgpt-search-message-ids='answer-one'><div class='markdown'>HOODWIN_OK service-one</div></div></div>") + ")");
        var snapshot = await Call("inspect");
        Check("CRLF and NBSP matching anchors the correct message ID", snapshot.GetProperty("messageId").GetString() == "user-one");
        Check("stable text with old final actions is not completion", snapshot.GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-turn-key=one]').insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>');document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
        Check("final action while generating is not completion", (await Call("inspect")).GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-testid=stop-button]').remove()");
        Check("own final action and acknowledgement confirm completion", (await Call("inspect")).GetProperty("state").GetString() == "complete");
        var second = new { id = "service-two", kind = "connection", conversationId = id, messageId = (string?)null, text = "[Hoodwin service service-two]\nSecond check" };
        Check("second service operation starts with a fresh ID baseline", (await Call("inspect", second)).GetProperty("state").GetString() == "baseline");
        Check("earlier answer cannot satisfy another request", (await Call("inspect", second)).GetProperty("state").GetString() == "absent");
        await Eval("document.querySelector('[role=textbox]').replaceChildren()");
        await Call("prepare", second); await Call("send", second);
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize("<div data-turn-key='two'><div data-message-author-role='user' data-message-id='user-two'>[Hoodwin service service-two]<br>Second check</div><div data-message-author-role='assistant'><div class='markdown'>HOODWIN_OK service-two</div></div><button data-testid='copy-turn-action-button'>Copy</button></div>") + ")");
        var two = await Call("inspect", second);
        Check("second consecutive response has its own ID", two.GetProperty("state").GetString() == "complete" && two.GetProperty("messageId").GetString() == "user-two");
        await Eval("document.querySelector('[data-turn-key=one] .markdown').textContent='Wrong acknowledgement'");
        Check("later answer cannot complete the first turn", (await Call("inspect")).GetProperty("state").GetString() == "error");
        Check("inspection of old receipt does not click send", await browser.CoreWebView2.ExecuteScriptAsync("window.clicks") == "2");
        void UserCheck(string name, bool pass) { results.Add(new { name = "stage 3: " + name, pass }); if (!pass) throw new Exception(name); }
        var ordinary = new { id = "ordinary", kind = "user", conversationId = id, messageId = (string?)null, text = "Same text\r\nline" };
        await Eval("document.querySelector('main').innerHTML=" + JsonSerializer.Serialize("<div data-turn-key='old'><div data-message-author-role='user' data-message-id='old-user'>Same text<br>line</div><div data-message-author-role='assistant'><div class='markdown'>Old answer</div></div><button data-testid='copy-turn-action-button'>Copy</button></div>"));
        var baseline = await Call("inspect", ordinary);
        UserCheck("ordinary baseline is ready before preparation", baseline.GetProperty("state").GetString() == "baseline");
#if HOODWIN_DATA_MINIMIZATION
        UserCheck("ordinary baseline exposes no prior message IDs to the host", baseline.EnumerateObject().Count() == 1);
#else
        UserCheck("ordinary baseline identifies the mounted user message", baseline.GetProperty("ids")[0].GetString() == "old-user");
#endif
        UserCheck("identical prior message cannot satisfy a new ordinary send", (await Call("inspect", ordinary)).GetProperty("state").GetString() == "absent");
        await Eval("document.querySelector('[role=textbox]').replaceChildren()");
        await Call("prepare", ordinary); await Call("send", ordinary);
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize("<div data-turn-key='current'><div data-message-author-role='user' data-message-id='new-user'>Same&nbsp;text<br>line</div><div data-message-author-role='assistant'><div class='markdown'>Partial<br>response</div></div></div>") + ")");
        var update = await Call("inspect", ordinary);
        UserCheck("ordinary CRLF and NBSP match the new ID and preserve response lines", update.GetProperty("messageId").GetString() == "new-user" && update.GetProperty("text").GetString()!.Contains("\n") && update.GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-turn-key=current]').insertAdjacentHTML('beforeend','<div class=turn-action-controls hidden><button aria-label=نسخ>+</button></div>');document.querySelector('[data-turn-key=current] .markdown').insertAdjacentHTML('beforeend','<div role=toolbar><button></button><button></button></div>')");
        UserCheck("hidden and embedded action panels do not complete an ordinary reply", (await Call("inspect", ordinary)).GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-turn-key=current] [role=toolbar]').remove();document.querySelector('[data-turn-key=current]').insertAdjacentHTML('beforeend','<div role=toolbar><button aria-label=複製>+</button><button>⋯</button></div>');document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button aria-label=停止>×</button>')");
        UserCheck("ordinary final actions cannot complete active generation", (await Call("inspect", ordinary)).GetProperty("state").GetString() == "waiting");
        await Eval("document.querySelector('[data-testid=stop-button]').remove()");
        UserCheck("the current reply toolbar completes without an English label or service acknowledgement", (await Call("inspect", ordinary)).GetProperty("state").GetString() == "complete");
        await Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize("<div data-turn-key='later'><div data-message-author-role='user' data-message-id='later-user'>Same text<br>line</div><div data-message-author-role='assistant'><div class='markdown'>Later answer</div></div><button data-testid='copy-turn-action-button'>Copy</button></div>") + ")");
        UserCheck("active ownership remains on its original ID after later repeated text", (await Call("inspect", ordinary)).GetProperty("messageId").GetString() == "new-user");
        var anchored = new { id = "ordinary", kind = "user", conversationId = id, messageId = "new-user", text = ordinary.text };
        UserCheck("active message ID cannot use a later answer", (await Call("inspect", anchored)).GetProperty("text").GetString() == "Partial\nresponse");
        await Eval("document.querySelector('[data-turn-key=later]').insertAdjacentHTML('beforeend','<div data-testid=image-gen-loading-game-board>Game</div>')");
        var media = new ResponseMedia();
        var row = new ChatTurn("ordinary", id, ordinary.text) { AgentName = "Nova" };
        async Task SampleActivity(string markup, AgentActivity expected, string expectedText = "")
        {
            await Eval("document.querySelector('[data-turn-key=current] [data-message-author-role=assistant]').innerHTML=" + JsonSerializer.Serialize(markup));
            var sample = media.Read(await Call("inspect", anchored), false);
            row.ApplyResponse(sample, []);
            UserCheck("owned web activity " + expected + " preserves the answer body [" + expectedText + "]",
                row.Activity.Kind == expected && row.Response == expectedText && sample.Images.Length == 0);
        }
        await SampleActivity("<span data-response-starting aria-live=polite><span aria-hidden=true>考え中</span></span>", AgentActivity.Waiting);
        await SampleActivity("<span data-response-starting>Buscando</span>", AgentActivity.Waiting);
        await SampleActivity("<span data-response-starting>任意</span><span aria-live=polite data-markdown-copy aria-busy=true>Analyseren</span>", AgentActivity.Analyzing);
        await SampleActivity("<span aria-live=polite data-markdown-copy aria-busy=false>Analyzed</span>", AgentActivity.Waiting);
        await SampleActivity("<div data-testid=generated-image-gallery aria-busy=true aria-label='إنشاء صورة'>Bild wird erstellt</div>", AgentActivity.GeneratingImage);
        await SampleActivity("<div data-testid=image-gen-loading-game-board><img src=x>Creating image</div>", AgentActivity.GeneratingImage);
        await SampleActivity("<div class=markdown>Thinking</div>", AgentActivity.Writing, "Thinking");
        await SampleActivity("<div class=markdown>Thinking</div><span data-response-starting>جاري البحث</span>", AgentActivity.Writing, "Thinking");
    }
    async Task ComparisonChecks() {
        const string chat = "12345678-1234-1234-1234-123456789abc";
        string adapter = BrowserScripts.Service.Replace("https://chatgpt.com", "https://nova-fixture.test");
        string modal = "<div class='codex-dialog' data-testid='response-comparison'><h2>回答を比較</h2><h3>任意の見出し</h3><div data-message-author-role='assistant'>Unbound option</div><button id='vote'>Abstimmen</button><button id='skip' data-action='skip'>تخطَّ</button></div>";
        string operationId = "";
        async Task ResetComparison(string suffix = "") {
            operationId = Guid.NewGuid().ToString("N");
            string html = "<main><div data-message-author-role='user' data-message-id='fixture-existing-user'></div></main>" + modal + "<form><div id='prompt-textarea' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>";
            await Eval("document.body.innerHTML=" + JsonSerializer.Serialize(html) + ";history.replaceState({},'', '/c/" + chat + "');window.skips=0;window.votes=0;window.sends=0;document.querySelector('#skip').onclick=()=>{window.skips++;document.querySelector('.codex-dialog').remove();document.querySelector('[data-turn-key=current]').insertAdjacentHTML('beforeend','<div data-message-author-role=assistant><div class=markdown>Recovered<br>answer</div></div><button data-testid=copy-turn-action-button>Copy</button>')};document.querySelector('#vote').onclick=()=>window.votes++;document.querySelector('[data-testid=send-button]').onclick=()=>{window.sends++;document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('main').insertAdjacentHTML('beforeend','<div data-turn-key=current><div data-message-author-role=user data-message-id=own>Image comment</div></div>')};");
            await Call("inspect", null); await Call("prepare", null); await Call("send", null); await Call("inspect", null);
            if (suffix.Length != 0) await Eval("document.querySelector('main').insertAdjacentHTML('beforeend'," + JsonSerializer.Serialize(suffix) + ")");
        }
        async Task<JsonElement> Call(string action = "inspect", string? anchor = "own", string conversation = chat) => JsonSerializer.Deserialize<JsonElement>(await browser.CoreWebView2.ExecuteScriptAsync(adapter + "(" + JsonSerializer.Serialize(new { action, operationId, kind = "user", id = "comparison", conversationId = conversation, messageId = anchor, text = "Image comment" }) + ")"));
        void Check(string name, bool pass) { results.Add(new { name = "comparison: " + name, pass }); if (!pass) throw new Exception(name); }
        await ResetComparison();
        var found = await Call();
        Check("active send reports its anchored comparison without reading portal answers or extra clicks", found.GetProperty("state").GetString() == "comparison" && found.GetProperty("messageId").GetString() == "own" && !found.TryGetProperty("text", out _) && await browser.CoreWebView2.ExecuteScriptAsync("window.skips+window.votes+window.sends") == "1");
        Check("unanchored dismissal is refused", (await Call("dismiss_comparison", null)).GetProperty("reason").GetString() == "comparison_requires_anchor");
        Check("wrong conversation cannot dismiss", (await Call("dismiss_comparison", conversation: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")).GetProperty("reason").GetString() == "wrong_chat");
        Check("Skip dismisses once without voting or submitting again", (await Call("dismiss_comparison")).GetProperty("state").GetString() == "comparison_dismissed" && await browser.CoreWebView2.ExecuteScriptAsync("window.skips===1&&window.votes===0&&window.sends===1") == "true");
        var answer = await Call();
        Check("normal anchored response becomes readable after Skip with line breaks", answer.GetProperty("state").GetString() == "complete" && answer.GetProperty("text").GetString() == "Recovered\nanswer" && answer.GetProperty("messageId").GetString() == "own");
        await Eval("document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')");
        Check("final controls still cannot finish active generation", (await Call()).GetProperty("state").GetString() == "waiting");
        Check("repeated dismissal cannot click anything else", (await Call("dismiss_comparison")).GetProperty("state").GetString() == "comparison_absent" && await browser.CoreWebView2.ExecuteScriptAsync("window.skips") == "1");
        await ResetComparison(); await Eval("document.querySelector('#skip').disabled=true");
        Check("disabled Skip reports a recoverable error", (await Call("dismiss_comparison")).GetProperty("reason").GetString() == "comparison_skip_unavailable");
        await ResetComparison(); await Eval("document.querySelector('#skip').removeAttribute('data-action');document.querySelector('#skip').textContent='Skip'");
        Check("a localized label alone cannot authorize an unknown neutral action",
            (await Call("dismiss_comparison")).GetProperty("reason").GetString() == "comparison_skip_unavailable" &&
            await browser.CoreWebView2.ExecuteScriptAsync("window.skips+window.votes") == "0");
        await ResetComparison("<div data-message-author-role='user' data-message-id='later'>Later message</div>");
        Check("an active earlier request cannot dismiss a later comparison", (await Call("dismiss_comparison")).GetProperty("state").GetString() == "comparison_absent" && await browser.CoreWebView2.ExecuteScriptAsync("window.skips") == "0");
        await ResetComparison(); await Eval("document.querySelector('.codex-dialog').removeAttribute('data-testid');document.querySelector('h2').textContent='Compare responses'");
        Check("unrelated dialog and its unbound response are ignored", (await Call("dismiss_comparison")).GetProperty("state").GetString() == "comparison_absent" && (await Call()).GetProperty("text").GetString() == "" && await browser.CoreWebView2.ExecuteScriptAsync("window.skips") == "0");
    }

    async Task SignOutControlChecks()
    {
        var script = BrowserScripts.SignOut.Replace("https://chatgpt.com", "https://nova-fixture.test");
        async Task Check(string name, string location, string html, string action, string state, int clicked)
        {
            await Eval("history.replaceState(null,''," + JsonSerializer.Serialize(location) + ");document.body.innerHTML=" +
                JsonSerializer.Serialize(html) +
                ";window.logoutClicks=0;document.onclick=e=>{if(e.target.matches('button,a')){e.preventDefault();window.logoutClicks++}};");
            var actual = (JsonElement)(await Eval(script + "(" + JsonSerializer.Serialize(action) + ")"))!;
            var clicks = (JsonElement)(await Eval("window.logoutClicks"))!;
            results.Check(name, actual.GetString() == state && clicks.GetInt32() == clicked);
        }

        const string profile = "<button data-testid='profile-button' aria-expanded='true' aria-controls='account-menu'>Profile</button>";
        await Check("logout uses the linked account menu and an exact first-party link with no label", "/",
            profile + "<div role='menu'><button data-testid='logout-menu-item'>Wrong menu</button></div>" +
            "<div role='menu' id='account-menu'><a href='/auth/logout' style='display:block;width:40px;height:20px'></a></div>",
            "findLogout", "logoutSelected", 1);
        await Check("logout ignores links that request an unrecognized scope", "/",
            profile + "<div role='menu' id='account-menu'><a data-testid='logout-menu-item' href='/auth/logout?scope=all'>Abmelden</a></div>",
            "findLogout", "account", 0);
        await Check("exact current-session form confirmation works with an arbitrary label", "/auth/logout",
            "<form method='post' action='/auth/logout'><button type='submit'>تسجيل الخروج</button></form>",
            "confirm", "confirmed", 1);
        await Check("ambiguous confirmation reports its state without clicking", "/auth/logout",
            "<div role='dialog' data-testid='logout-confirm-dialog'><button data-testid='logout-confirm-button'>Log out</button><button>Other</button></div>",
            "confirm", "unknownConfirmation", 0);
        await Check("unmarked confirmation text cannot authorize logout", "/auth/logout",
            "<div role='dialog'><button>Log out</button></div>", "confirm", "unknownConfirmation", 0);
        await Check("an empty logout page waits for the website redirect", "/auth/logout",
            "<main aria-busy='true'></main>", "confirm", "waiting", 0);
        await Check("the guest composer takes precedence over login and cookie dialogs after sign-out", "/",
            "<form method='post' action='/unauth-mweb/conversation'><textarea></textarea></form>" +
            "<dialog open><form method='post' action='/unauth-mweb/privacy'><button type='submit'>拒否</button></form></dialog>" +
            "<dialog open role='dialog'><form method='get' action='/auth/login_with'><button>Continuar</button></form></dialog>",
            "confirm", "guest", 0);
        await Check("a cross-origin form is not a guest session marker", "/",
            "<form method='post' action='https://example.test/unauth-mweb/conversation'><textarea></textarea></form>",
            "verify", "waiting", 0);
        await Eval("document.onclick=null;");
    }

    internal async Task RunAsync(string group)
    {
        switch (group) {
            case "webview-recovery":
                await RecoveryChecks.RunAsync(root, (name, pass) => results.Check("recovery: " + name, pass));
                return;
            case "webview-transcript":
                await HiddenTranscriptChecks.RunAsync(root, HiddenTranscriptCheck);
                return;
            case "webview-new-chat":
                await NewChatChecks.RunAsync(root, results.Check);
                return;
            case "webview-host":
                await HiddenBrowserCheck();
                return;
            case "webview-idle":
                await IdleLifecycleCheck();
                await SignOutNavigationChecks.RunAsync(root, results.Check);
                return;
        }
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(root,"selftest-profile"));
        await browser.EnsureCoreWebView2Async(env);
        string fixture=Path.Combine(root,"fixture"); Directory.CreateDirectory(fixture); File.WriteAllText(Path.Combine(fixture,"index.html"),"<!doctype html><html><body>Fixture</body></html>");
        browser.CoreWebView2.SetVirtualHostNameToFolderMapping("nova-fixture.test",fixture,CoreWebView2HostResourceAccessKind.DenyCors);
        var nav=new TaskCompletionSource<bool>(); browser.CoreWebView2.NavigationCompleted+=(_,e)=>nav.TrySetResult(e.IsSuccess);
        browser.CoreWebView2.WebMessageReceived+=(_,e)=>{using var d=JsonDocument.Parse(e.WebMessageAsJson); events.Add(d.RootElement.Clone()); if(d.RootElement.GetProperty("kind").GetString()=="complete") completed?.TrySetResult(true);};
        browser.CoreWebView2.Navigate("https://nova-fixture.test/index.html"); if(!await nav.Task) throw new Exception("fixture navigation failed");
        if (group == "webview-exchange") { await ServiceChecks(); await ImageChecks(); return; }
        if (group == "webview-comparison") { await ComparisonChecks(); return; }
        if (group != "webview-dom") throw new ArgumentException("Unknown WebView group: " + group);
#if HOODWIN_SHARED_PROFILE && HOODWIN_LOCALIZATION
        await ManualCommandChecks.RunAsync(root, results.Check);
#endif
        await SetupChecks();
        await SignOutControlChecks();
        await AssertReject("wrong chat is rejected","","wrong_chat","different");
        await AssertReject("existing draft is preserved","document.querySelector('#prompt-textarea').innerText='Keep my draft'","existing_draft");
        await AssertReject("missing upload input cannot send","document.querySelector('input').remove()","file_input_missing");
        await AssertReject("ambiguous equal photo inputs cannot send",
            "document.querySelector('form').append(document.querySelector('input').cloneNode())", "file_input_missing");
        await AssertReject("active generation cannot send","document.body.insertAdjacentHTML('beforeend','<button data-testid=stop-button>Stop</button>')","generation_in_progress");
        await Reset(@"
const photo=document.querySelector('input');photo.accept='image/*';
photo.insertAdjacentHTML('beforebegin','<input type=file accept=""image/*"" capture><input type=file accept=""image/*,video/*"">');
photo.insertAdjacentHTML('afterend','<input type=file>');
photo.onchange=async function(){window.uploaded=Array.from(new Uint8Array(await this.files[0].arrayBuffer())).join(','); const i=document.createElement('img');i.src='data:image/png;base64,iVBORw0KGgo=';document.querySelector('form').append(i);};
document.querySelector('button').onclick=()=>{window.clicks++; const m=document.querySelector('main');m.insertAdjacentHTML('beforeend','<article><div data-message-author-role=user>Describe pixels</div></article><article id=new><div data-message-author-role=assistant></div></article><button data-testid=stop-button>Stop</button>');setTimeout(()=>document.querySelector('#new div').textContent='New',400);setTimeout(()=>document.querySelector('#new div').textContent='New answer',1100);setTimeout(()=>{document.querySelector('[data-testid=stop-button]').remove();document.querySelector('#new').insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>')},1800);};
");
        completed=new(); await Eval("window.__novaWebViewPoc.start("+Payload()+")");
        await Task.Delay(1600);
        string early=await browser.CoreWebView2.ExecuteScriptAsync("window.clicks");
        results.Add(new {name="does not submit before upload control is ready",pass=early=="0"}); if(early!="0")throw new Exception("early submit");
        await Eval("document.querySelector('[data-testid=send-button]').disabled=false");
        if(await Task.WhenAny(completed.Task,Task.Delay(20000))!=completed.Task)throw new Exception("completion timeout");
        string check=await browser.CoreWebView2.ExecuteScriptAsync("({clicks:window.clicks,bytes:window.uploaded})");using var c=JsonDocument.Parse(check);
        var replies=events.Where(e=>e.GetProperty("kind").GetString()=="reply").Select(e=>e.GetProperty("text").GetString()).ToArray();
        bool good=c.RootElement.GetProperty("clicks").GetInt32()==1 && c.RootElement.GetProperty("bytes").GetString()=="137,80,78,71,13,10,26,10" && replies.Length>=2 && replies.Last()=="New answer" && replies.All(x=>!x!.Contains("OLD HISTORY"));
        results.Add(new {name="file bytes, exactly one send, incremental new reply only",pass=good,updates=replies.Length}); if(!good)throw new Exception("roundtrip mismatch");
        // A second operation in the same page, with Windows CRLF and trailing spaces.
        // The rendered message deliberately uses different whitespace from the input.
        await Eval(@"
document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('input').value='';document.querySelector('form img').remove();
document.querySelectorAll('input[type=file]').forEach(input=>{if(input.accept!=='image/*'||input.hasAttribute('capture'))input.remove();else input.value='';});
document.querySelector('[data-testid=send-button]').onclick=()=>{window.clicks++;document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('input').value='';document.querySelector('form img').remove();const m=document.querySelector('main');m.insertAdjacentHTML('beforeend','<div data-turn-key=second><div data-chatgpt-search-unit-key=turn2:user data-chatgpt-search-message-ids=second-user>Describe\u00a0pixels<br>again</div><div data-chatgpt-search-unit-key=turn2:assistant data-chatgpt-search-message-ids=second-assistant><div class=markdown></div></div></div><button data-testid=stop-button>Stop</button>');setTimeout(()=>document.querySelector('[data-turn-key=second] .markdown').textContent='Second',400);setTimeout(()=>document.querySelector('[data-turn-key=second] .markdown').textContent='Second reply only',1100);setTimeout(()=>{document.querySelector('[data-testid=stop-button]').remove();document.querySelector('[data-turn-key=second]').insertAdjacentHTML('beforeend','<div class=turn-action-controls><button aria-label=Copy>Copy</button></div>')},1800);};
");
        events.Clear(); completed=new(); await Eval("window.__novaWebViewPoc.start("+Payload(text:"  Describe pixels\r\nagain  ")+")");
        if(await Task.WhenAny(completed.Task,Task.Delay(20000))!=completed.Task)throw new Exception("second completion timeout");
        var second=events.Where(e=>e.GetProperty("kind").GetString()=="reply").Select(e=>e.GetProperty("text").GetString()).ToArray();
        bool secondGood=second.Length>=2 && second.Last()=="Second reply only" && second.All(t=>!t!.Contains("New answer"));
        results.Add(new {name="second send on same page, CRLF, NBSP, trailing spaces, own turn only",pass=secondGood,updates=second.Length});if(!secondGood)throw new Exception("second reply mismatch");
        events.Clear(); completed=new();
        await Eval("window.__novaWebViewPoc.recover({id:'fixture',target:'test',messageId:'second-user'})");
        if(await Task.WhenAny(completed.Task,Task.Delay(3000))!=completed.Task)throw new Exception("recovery timeout");
        bool recoveryGood=events.Any(e=>e.GetProperty("kind").GetString()=="reply" && e.GetProperty("text").GetString()=="Second reply only") && (await browser.CoreWebView2.ExecuteScriptAsync("window.clicks"))=="2";
        results.Add(new {name="recover exact message reply without another send",pass=recoveryGood});if(!recoveryGood)throw new Exception("recovery mismatch");
        await Eval(@"
document.querySelector('#prompt-textarea').replaceChildren();document.querySelector('input').remove();
document.querySelector('[data-testid=send-button]').onclick=()=>{window.clicks++;document.querySelector('#prompt-textarea').replaceChildren();const m=document.querySelector('main');m.insertAdjacentHTML('beforeend','<div data-turn-key=third><div data-chatgpt-search-unit-key=turn3:user data-chatgpt-search-message-ids=third-user>Text only message</div><div data-chatgpt-search-unit-key=turn3:assistant data-chatgpt-search-message-ids=third-assistant><div class=markdown></div></div></div><button data-testid=stop-button>Stop</button>');setTimeout(()=>document.querySelector('[data-turn-key=third] .markdown').textContent='Text',400);setTimeout(()=>document.querySelector('[data-turn-key=third] .markdown').textContent='Text only reply',1100);setTimeout(()=>{document.querySelector('[data-testid=stop-button]').remove();document.querySelector('[data-turn-key=third]').insertAdjacentHTML('beforeend','<div class=turn-action-controls><button aria-label=Copy>Copy</button></div>')},1800);};
");
        events.Clear();completed=new();
        var textPayload=JsonSerializer.Serialize(new {id="fixture",target="test",text="Text only message",data=(string?)null});
        await Eval("window.__novaWebViewPoc.start("+textPayload+")");
        if(await Task.WhenAny(completed.Task,Task.Delay(20000))!=completed.Task)throw new Exception("text-only completion timeout");
        var textReplies=events.Where(e=>e.GetProperty("kind").GetString()=="reply").Select(e=>e.GetProperty("text").GetString()).ToArray();
        bool textGood=textReplies.Length>=2 && textReplies.Last()=="Text only reply" && (await browser.CoreWebView2.ExecuteScriptAsync("window.clicks"))=="3";
        results.Add(new {name="text-only after images, no file input, incremental reply",pass=textGood,updates=textReplies.Length});if(!textGood)throw new Exception("text-only mismatch");
    }
    void HiddenTranscriptCheck(string name, bool pass) {
        results.Add(new { name = "hidden transcript: " + name, pass });
        if (!pass) throw new Exception(name);
    }

    async Task IdleLifecycleCheck()
    {
        void Check(string name, bool pass) { results.Add(new { name = "idle browser: " + name, pass }); if (!pass) throw new Exception(name); }
        const string signedInPage = """
            <button data-testid="accounts-profile-button" aria-controls="profile-menu" onpointerdown="document.getElementById('profile-menu').hidden=false">Account</button>
            <main><div id="profile-menu" hidden><button data-testid="log-out-menu-item" onclick="location.assign('/confirm')">Abmelden</button></div></main>
            <div id="prompt-textarea" contenteditable="true"></div>
            """;
        const string confirmation = """
            <div role="dialog" data-testid="logout-confirm-dialog"><h2>確認</h2><button data-testid="logout-cancel-button" onclick="history.back()">Cancel</button>
            <button data-testid="logout-confirm-button" onclick="location.assign('/end-current')">تسجيل الخروج</button></div>
            """;
        const string guestPage = "<button data-testid='login-button'>Log in</button>";
        bool serverSignedIn = true, rejectLogout = true, confirmLogout = true;
        bool multipleAccounts = true, missingMenu = false, verification = false, showedLogoutWindow = false;
        int currentLogouts = 0, globalLogouts = 0, homeRequests = 0, directRequests = 0;
        using var host = new SetupBrowser(Path.Combine(root, "idle-selftest-profile"), configure: core => {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => {
                var uri = new Uri(e.Request.Uri);
                var html = "";
                if (uri.Host == "chatgpt.com")
                {
                    switch (uri.AbsolutePath)
                    {
                        case "/":
                            homeRequests++;
                            html = verification ? "<div id='challenge-stage'>يرجى التحقق</div>" : !serverSignedIn ? guestPage :
                                missingMenu ? "<button data-testid='profile-button'>Profile</button>" :
                                confirmLogout ? signedInPage : signedInPage.Replace("/confirm", "/end-current");
                            break;
                        case "/auth/logout":
                            directRequests++;
                            html = "<main>" + confirmation + "</main>";
                            break;
                        case "/confirm":
                            html = multipleAccounts ? confirmation.Replace("Cancel</button>",
                                "Cancel</button><button data-testid=\"logout-all-accounts\" onclick=\"location.assign('/end-all')\">Log out of all accounts</button>") : confirmation;
                            break;
                        case "/end-all": globalLogouts++; break;
                        case "/end-current":
                            currentLogouts++;
                            serverSignedIn = rejectLogout;
                            // Even the rejected attempt renders a guest home until a fresh navigation.
                            html = guestPage + "<script>history.replaceState(null,'','/')</script>";
                            break;
                    }
                }
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
                    html.Length == 0 ? 404 : 200, html.Length == 0 ? "Offline fixture" : "OK",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            };
        });
        int failures = 0; host.Failed += () => failures++;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        for (int cycle = 0; cycle < 2; cycle++) {
            await host.InitializeAsync(timeout.Token);
            await host.NavigateAsync("https://chatgpt.com/", timeout.Token);
            var page = await host.ReadAsync(timeout.Token);
            Check("cycle " + cycle + " initializes hidden host and recognizes site session state",
                !host.Visible && page.State == (serverSignedIn ? "signedIn" : "signIn"));
            var old = host.BrowserControl;
            if (cycle == 0)
            {
                var cookies = old.CoreWebView2.CookieManager;
                var cookie = cookies.CreateCookie("fixture", "present", "chatgpt.com", "/");
                cookie.Expires = DateTime.UtcNow.AddHours(1);
                cookies.AddOrUpdateCookie(cookie);
                await old.CoreWebView2.ExecuteScriptAsync("localStorage.setItem('preference','present')");
                using var peer = host.CreateSibling();
                await peer.InitializeAsync(timeout.Token);
                await peer.NavigateAsync("https://chatgpt.com/", timeout.Token);
                var peerCore = peer.BrowserControl.CoreWebView2;
                Check("picker and connection share the synthetic cookie", (await peerCore.CookieManager.GetCookiesAsync("https://chatgpt.com")).Any(c => c.Name == "fixture"));
                Check("picker and connection share the synthetic local storage", await peerCore.ExecuteScriptAsync("localStorage.getItem('preference')==='present'") == "true");
                await peer.ReleaseAsync(timeout.Token);
            }
            else
            {
                Check("site logout preserves the preference cookie on reopen", (await old.CoreWebView2.CookieManager.GetCookiesAsync("https://chatgpt.com")).Any(c => c.Name == "fixture"));
                Check("site logout preserves local storage on reopen", await old.CoreWebView2.ExecuteScriptAsync("localStorage.getItem('preference')==='present'") == "true");
            }
            var process = System.Diagnostics.Process.GetProcessById((int)old.CoreWebView2.BrowserProcessId);
            _ = process.Handle;
            try {
                await host.ReleaseAsync(timeout.Token);
                Check("cycle " + cycle + " disposes control and browser process", old.IsDisposed && process.HasExited && host.BrowserControl.CoreWebView2 == null);
                Check("cycle " + cycle + " intentional release does not trigger crash recovery", failures == 0 && !host.NeedsRecovery);
            } finally { process.Dispose(); }
            if (cycle == 0)
            {
                SetupBrowser NewLogoutBrowser()
                {
                    var logout = host.CreateSibling();
                    logout.VisibleChanged += (_, _) => showedLogoutWindow |= logout.Visible;
                    return logout;
                }
                var provider = new ChatGptProvider(host, host, NewLogoutBrowser);
                var elapsed = new Dictionary<string, long>();
                async Task ColdSignOutAsync(string? sample = null)
                {
                    using var channel = provider.OpenPicker();
                    var total = System.Diagnostics.Stopwatch.StartNew();
                    try { await channel.SignOutAsync(timeout.Token); }
                    finally
                    {
                        var siteMs = total.ElapsedMilliseconds;
                        await channel.ReleaseAsync(timeout.Token);
                        if (sample != null)
                        {
                            elapsed[sample + "SiteMs"] = siteMs;
                            elapsed[sample + "ReleaseMs"] = total.ElapsedMilliseconds - siteMs;
                            elapsed[sample + "Ms"] = total.ElapsedMilliseconds;
                        }
                    }
                }
                try { await ColdSignOutAsync(); throw new Exception("Account choice reported success."); }
                catch (IOException ex) when (ex.Message.Contains("account choice"))
                { Check("account choice returns to the launcher without showing the site or ending any session",
                    !showedLogoutWindow && serverSignedIn && currentLogouts == 0 && globalLogouts == 0); }

                multipleAccounts = false;
                try { await ColdSignOutAsync(); throw new Exception("A transient guest page reported success."); }
                catch (IOException ex) when (ex.Message.Contains("still shows a signed-in account"))
                { Check("fresh home detects a rejected logout", serverSignedIn && currentLogouts == 1); }

                rejectLogout = false;
                var timer = new System.Diagnostics.Stopwatch();
                using (var warm = NewLogoutBrowser())
                {
                    await warm.InitializeAsync(timeout.Token);
                    await warm.NavigateAsync("https://chatgpt.com/", timeout.Token);
                    var originalControl = warm.BrowserControl;
                    var initialHomes = homeRequests;
                    timer.Restart();
                    await warm.SignOutAsync(timeout.Token);
                    elapsed["warmSiteLogoutMs"] = timer.ElapsedMilliseconds;
                    Check("a warm picker uses the same WebView and only reloads home to verify",
                        warm.BrowserControl == originalControl && homeRequests == initialHomes + 1);
                    timer.Restart();
                    await warm.ReleaseAsync(timeout.Token);
                    elapsed["warmReleaseMs"] = timer.ElapsedMilliseconds;
                }
                await ColdSignOutAsync();
                Check("retry ends only the current session and repeating an expired logout is harmless",
                    !serverSignedIn && currentLogouts == 2 && globalLogouts == 0);

                serverSignedIn = true;
                confirmLogout = false;
                await ColdSignOutAsync("coldLogout");
                Check("a site without a confirmation step signs out through its menu in one request",
                    !serverSignedIn && currentLogouts == 3 && globalLogouts == 0);

                serverSignedIn = true;
                missingMenu = true;
                await ColdSignOutAsync("coldMissingMenu");
                File.WriteAllText(Path.Combine(root, "sign-out-timings.json"),
                    JsonSerializer.Serialize(elapsed, new JsonSerializerOptions { WriteIndented = true }));
                Check("a missing menu reaches the logout page once without exposing the signed-in home",
                    !serverSignedIn && directRequests == 1 && currentLogouts == 4 && !showedLogoutWindow);
                verification = true;
                try { await ColdSignOutAsync(); throw new Exception("Verification reported success."); }
                catch (IOException ex) when (ex.Message.Contains("verification"))
                { Check("verification gives a specific error and never opens a window", !showedLogoutWindow && globalLogouts == 0); }
                verification = false;
            }
        }
    }
}

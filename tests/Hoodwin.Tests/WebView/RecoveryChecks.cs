using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

// Isolated profiles and intercepted local pages; never contacts ChatGPT.
internal static class RecoveryChecks
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    public static async Task RunAsync(string root, Action<string, bool> check)
    {
        var folder = Path.Combine(root, "recovery-selftest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        await ControllerChecks(folder, check);
        await NativeChecks(folder, check);
    }

    static SettingsStore Store(string folder)
    {
        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        // A newly created chat awaiting its title keeps the verified connection host live.
        store.Save(new() { ConversationId = Chat, ConversationTitlePending = true });
        return store;
    }

    static async Task Until(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done()) {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Recovery fixture condition timed out.");
            await Task.Delay(50);
        }
    }

    static async Task ControllerChecks(string folder, Action<string, bool> check)
    {
        var fake = new FakeBrowser();
        var conversation = new UserConversation(fake, TestProfile.Create(folder));
        var services = new ServiceCoordinator(fake, Path.Combine(folder, "service.json"));
        using var controller = ControllerFixture.Create(fake, Store(folder), services: services, conversation: conversation);
        await controller.StartAsync();
        check("startup verifies the saved selection once without an ordinary send", controller.CanContinue && fake.ServiceCalls == 1 && fake.UserSends == 0);
        conversation.Draft = "Retained draft";
        fake.Fail();
        await controller.MonitorAsync();
        check("failure while awaiting the chat title waits for explicit Reconnect", controller.State == ConnectionState.Error && fake.Recreated == 0 && controller.CanReconnect);
        await controller.ReconnectAsync();
        check("explicit reconnect recreates once, verifies the same chat and retains its draft without ordinary sends", controller.CanContinue &&
            fake.Recreated == 1 && controller.Settings.ConversationId == Chat && conversation.Draft == "Retained draft" && fake.ServiceCalls == 2 && fake.UserSends == 0);

        // Crash after the uncertain-send checkpoint but before receiving the message ID.
        fake.InterruptUser = true;
        var send = conversation.SendAsync(Chat, "Same text\nsecond line", CancellationToken.None, new(Game: "fixture-game"));
        await Until(() => conversation.Pending?.MayHaveSent == true);
        var identity = conversation.Pending!.Id;
        fake.Fail();
        try { await send; } catch (BrowserFailureException) { }
        fake.InterruptUser = false;
        await controller.MonitorAsync();
        check("interrupted request is not read or resent by monitoring", controller.State == ConnectionState.Error &&
            conversation.Pending?.Id == identity && !conversation.History.Single().Complete && fake.UserSends == 1);
        await controller.ReconnectAsync();
        check("reconnect retires interrupted local ownership without reading its old response", controller.CanContinue &&
            conversation.Pending == null && controller.LastRecoveryRecord != null && fake.UserSends == 1 && fake.ServiceCalls == 3 && fake.RecoveredService == null);

        fake.Fail();
        await controller.MonitorAsync();
        await controller.MonitorAsync();
        check("repeated monitoring never starts automatic recovery", fake.Recreated == 2 && fake.ServiceCalls == 3 && !controller.Busy && controller.State == ConnectionState.Error);
        fake.FailRecreate = true;
        await controller.ReconnectAsync();
        await controller.MonitorAsync();
        check("failed explicit reconnect stays actionable without an automatic loop", fake.Recreated == 3 && !controller.Busy && controller.State == ConnectionState.Error && controller.CanReconnect);
        fake.FailRecreate = false;
        await controller.ReconnectAsync();
        check("explicit reconnect verifies availability after failed initialization without an ordinary send", fake.Recreated == 4 && controller.CanContinue && fake.ServiceCalls == 4 && fake.UserSends == 1);

        fake.Fail(); controller.Cancel();
        await controller.MonitorAsync();
        check("Cancel prevents automatic recovery", fake.Recreated == 4 && !controller.Busy);
        fake.State = "signIn";
        await controller.ReconnectAsync();
        check("expired authentication requires manual sign-in", controller.State == ConnectionState.SignInRequired && fake.ServiceCalls == 4);
        fake.State = "signedIn";
        await controller.ReconnectAsync();

        fake.InterruptUser = true; fake.BeforeSend = true;
        var unsent = conversation.SendAsync(Chat, "Preserve unsent", CancellationToken.None, new(Game: "fixture-game"));
        await Until(() => conversation.Pending != null);
        fake.Fail();
        try { await unsent; } catch (BrowserFailureException) { }
        fake.InterruptUser = false;
        await controller.ReconnectAsync();
        check("reconnect retires definitely unsent text without dispatch", conversation.Pending == null &&
            controller.CanContinue && fake.UserSends == 1 && !controller.Busy && controller.LastRecoveryRecord != null);
        await controller.ReconnectAsync();
        check("another reconnect cannot dispatch the retired text", conversation.Pending == null && fake.UserSends == 1 && controller.CanContinue);

        fake.InterruptUser = true;
        var image = new ImageSelection([1, 2, 3], "fixture.png", "image/png", "fixture");
        var upload = conversation.SendAsync(Chat, "Preserve screenshot", CancellationToken.None, new(Game: "fixture-game"), image);
        await Until(() => conversation.Pending?.ImageName != null);
        fake.Fail();
        try { await upload; } catch (BrowserFailureException) { }
        fake.InterruptUser = false;
        await controller.ReconnectAsync();
        check("reconnect preserves unsent image evidence locally without upload", conversation.Pending == null &&
            controller.LastRecoveryRecord != null && Directory.GetFiles(Path.GetDirectoryName(controller.LastRecoveryRecord)!, "image-*.bin").Length == 1 &&
            controller.CanContinue && fake.UserSends == 1);

        services.Invalidate();
        int beforeService = fake.ServiceCalls;
        fake.InterruptService = true;
        using var serviceCancellation = new CancellationTokenSource();
        var recover = services.VerifyAsync(Chat, serviceCancellation.Token);
        await Until(() => services.Pending?.MayHaveSent == true);
        var serviceId = services.Pending!.Id;
        fake.Fail(); serviceCancellation.Cancel();
        try { await recover; } catch (OperationCanceledException) { }
        check("interrupted service retains local identity until reconnect", !controller.Busy &&
            controller.State == ConnectionState.Error && services.Pending?.Id == serviceId);
        fake.InterruptService = false;
        await controller.ReconnectAsync();
        check("reconnect drops the interrupted service request and verifies with a fresh ID", controller.CanContinue && services.Pending == null && fake.ServiceCalls == beforeService + 2 && fake.LastService != serviceId && fake.RecoveredService == null);
    }

    static async Task NativeChecks(string folder, Action<string, bool> check)
    {
        string main = "<div data-message-author-role='user' data-message-id='fixture-existing-user'></div>";
        int sends = 0, handshakes = 0, generations = 0, failures = 0;
        bool hold = false;
        const string script = """
            <script>
            document.querySelector('[data-testid=send-button]').onclick=()=>{
              const editor=document.querySelector('#prompt-textarea'), text=editor.innerText;
              editor.innerText='';
              const key='u'+crypto.randomUUID(), turn=document.createElement('div');
              turn.dataset.turnKey=key;
              const user=document.createElement('div');user.dataset.messageAuthorRole='user';user.dataset.messageId=key;user.innerText=text;turn.append(user);
              const answer=document.createElement('div');answer.dataset.messageAuthorRole='assistant';answer.dataset.messageId='a'+key;
              const content=document.createElement('div');content.className='markdown';
              const service=text.match(/\[Hoodwin service ([a-f0-9]+)\]/);
              content.innerText=service?'HOODWIN_OK '+service[1]+'\nHOODWIN_NAME "Fixture"':'Recovered\nanswer';answer.append(content);turn.append(answer);
              const copy=document.createElement('button');copy.dataset.testid='copy-turn-action-button';copy.innerText='Copy';turn.append(copy);
              document.querySelector('main').append(turn);
              if(window.hold&&!service){const stop=document.createElement('button');stop.dataset.testid='stop-button';stop.innerText='Stop';document.body.append(stop);}
              window.chrome.webview.postMessage({html:document.querySelector('main').innerHTML, service:!!service});
            };
            </script>
            """;
        using var host = new SetupBrowser(Path.Combine(folder, "profile"), configure: core => {
            generations++;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => {
                var html = "<!doctype html><button data-testid='accounts-profile-button'>Account</button><main>" + main +
                    "</main><form><div id='prompt-textarea' contenteditable='true'></div><button type='button' data-testid='send-button'>Send</button></form>" +
                    "<script>window.hold=" + (hold ? "true" : "false") + "</script>" + script;
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html");
            };
            core.WebMessageReceived += (_, e) => {
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                main = message.RootElement.GetProperty("html").GetString()!;
                if (message.RootElement.GetProperty("service").GetBoolean()) handshakes++;
                else sends++;
            };
        });
        host.Failed += () => failures++;
        var local = Path.Combine(folder, "native");
        var user = new UserConversation(host, TestProfile.Create(local));
        var services = new ServiceCoordinator(host, Path.Combine(local, "service.json"));
        using var controller = ControllerFixture.Create(host, Store(local), services: services, conversation: user);
        await controller.StartAsync();
        check("native fixture verifies the saved chat in a hidden host without an ordinary send", controller.CanContinue && controller.Settings.ConversationTitlePending && !host.Visible &&
            host.BrowserControl.CoreWebView2 != null && sends == 0 && handshakes == 1);
        CoreWebView2 ActiveCore() => host.BrowserControl.CoreWebView2
            ?? throw new InvalidOperationException("The selected conversation has no active WebView.");
        async Task Crash() {
            // PID is obtained directly from this isolated owned control, never by name.
            using var process = Process.GetProcessById((int)ActiveCore().BrowserProcessId);
            process.Kill();
            await Until(() => host.NeedsRecovery);
        }
        var old = host.BrowserControl;
        await Crash();
        await controller.MonitorAsync();
        check("browser process termination waits for explicit reconnect", controller.State == ConnectionState.Error && generations == 1 && sends == 0);
        await controller.ReconnectAsync();
        check("explicit reconnect replaces the dead control and verifies the chat without an ordinary send", controller.CanContinue &&
            generations == 2 && failures == 1 && old.IsDisposed && host.Controls.Count == 1 && sends == 0 && handshakes == 2);

        hold = true;
        await ActiveCore().ExecuteScriptAsync("window.hold=true");
        var receive = user.SendAsync(Chat, "Same text\nsecond line", CancellationToken.None, new(Game: "fixture-game"));
        await Until(() => user.Pending?.MessageId != null && user.History.Last().Response.Length > 0);
        var request = user.Pending!;
        await Crash();
        try { await receive; } catch (OrdinaryTurnException ex) when (ex.Failure == OrdinaryTurnFailure.ReplyInterrupted) { }
        hold = false;
        await controller.MonitorAsync();
        var interrupted = user.History.Single();
        check("browser crash retains the received text and marks the reply interrupted", controller.State == ConnectionState.Error &&
            user.Pending == null && interrupted.Id == request.Id && interrupted.Complete && interrupted.Failure == OrdinaryTurnFailure.ReplyInterrupted &&
            interrupted.Response == "Recovered\nanswer" && sends == 1 && generations == 2);
        await controller.ReconnectAsync();
        check("native reconnect replaces the browser without resending the interrupted message", controller.CanContinue &&
            user.Pending == null && sends == 1 && generations == 3 && failures == 2 && host.Controls.Count == 1);
        bool oldRefused = false;
        await host.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.oldReads=0;for(const e of document.querySelectorAll('main [data-message-author-role]'))for(const p of ['innerText','textContent'])Object.defineProperty(e,p,{configurable:true,get(){window.oldReads++;throw Error('old_history_read')}})");
        try { await host.SendUserAsync(request, _ => { }, _ => { }, CancellationToken.None); }
        catch (OrdinaryTurnException ex) { oldRefused = ex.Failure == OrdinaryTurnFailure.ReplyInterrupted; }
        check("the old native receipt cannot reopen its answer", oldRefused && sends == 1 &&
            await host.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.oldReads") == "0");
        var turnsBeforeSend = user.History.Count;
        await user.SendAsync(Chat, "Same text\nsecond line", CancellationToken.None, new(Game: "fixture-game"));
        var repeated = user.History.Last();
        check("subsequent explicitly sent repeated text is a fresh operation without old text reads",
            user.History.Count == turnsBeforeSend + 1 && repeated.Id != request.Id &&
            repeated.Complete && repeated.Failure == null && sends == 2 &&
            await host.BrowserControl.CoreWebView2.ExecuteScriptAsync("window.oldReads") == "0");

        var rejectInitialization = true;
        using var failedInitialization = new SetupBrowser(Path.Combine(folder, "initialization-profile"), configure: _ => {
            if (rejectInitialization) throw new IOException("Injected initialization failure");
        });
        try { await failedInitialization.InitializeAsync(CancellationToken.None); } catch (IOException) { }
        var failedControl = failedInitialization.BrowserControl;
        bool marked = failedInitialization.NeedsRecovery;
        rejectInitialization = false;
        await failedInitialization.RecreateAsync(CancellationToken.None);
        check("failed initialization also replaces the unusable control on retry", marked && !failedInitialization.NeedsRecovery && failedControl.IsDisposed);
    }

    sealed class FakeBrowser : ISetupBrowser, IRecoverableBrowser, IServiceBrowser, IUserBrowser
    {
        public bool NeedsRecovery { get; private set; }
        public event Action? Failed;
        public int Recreated, UserSends, ServiceCalls;
        public bool FailRecreate, InterruptUser, BeforeSend, InterruptService;
        public string? RecoveredService, LastService;
        public string State = "signedIn";
        TaskCompletionSource? interrupted;
        public void Fail() { NeedsRecovery = true; Failed?.Invoke(); interrupted?.TrySetResult(); }
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task RecreateAsync(CancellationToken token) {
            Recreated++;
            if (FailRecreate) throw new IOException("Injected initialization failure");
            NeedsRecovery = false; return Task.CompletedTask;
        }
        public Task NavigateAsync(string url, CancellationToken token) => Task.CompletedTask;
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot(State, [], "/c/" + Chat));
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public void Dispose() { }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null) {
            ServiceCalls++;
            LastService = request.Id;
            if (request.MayHaveSent) RecoveredService = request.Id;
            if (InterruptService) {
                checkpoint(request with { MayHaveSent = true });
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(Chat, "service", "Fixture");
        }
        public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token) {
            interrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (InterruptUser && BeforeSend) { await interrupted.Task; throw new BrowserFailureException("Injected pre-send failure"); }
            if (!request.MayHaveSent) { UserSends++; checkpoint(request with { MayHaveSent = true }); }
            if (InterruptUser) { await interrupted.Task; throw new BrowserFailureException("Injected uncertain send"); }
            progress(new("Recovered\nanswer", [], true));
            return new(Chat, "ordinary");
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => Task.CompletedTask;
    }
}

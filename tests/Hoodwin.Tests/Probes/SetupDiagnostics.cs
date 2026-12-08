using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;

// Explicit, bounded diagnostics of our own WebView. Never reads credentials or messages.
internal sealed class SetupDiagnostics : Form
{
    readonly bool validateSelection;
    protected override bool ShowWithoutActivation => true;
    public SetupDiagnostics(bool validateSelection = false)
    {
        this.validateSelection = validateSelection;
        Opacity = 0; ShowInTaskbar = false;
        Shown += async (_, _) => await RunAsync();
    }

    async Task RunAsync()
    {
        var root = Hoodwin.Tests.ManualProbes.ArtifactsRoot;
        var samples = new List<object>();
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var control = new WebView2();
        using var browser = new SetupBrowser(Path.Combine(root, "private", "browser-profile"), control);
        try {
            if (validateSelection) {
                await ValidateAsync(browser, root, samples, token.Token);
                return;
            }
            await browser.InitializeAsync(token.Token);
            await browser.NavigateAsync("https://chatgpt.com/", token.Token);
            for (var i = 0; i < 3; i++) {
                await Task.Delay(i == 0 ? 1000 : 3000, token.Token);
                var page = await browser.ReadAsync(token.Token);
                var structure = await control.CoreWebView2.ExecuteScriptAsync("""
                    (() => ({
                        origin: location.origin,
                        readyState: document.readyState,
                        visibility: document.visibilityState,
                        width: innerWidth, height: innerHeight,
                        bodyPresent: !!document.body,
                        challenge: /just a moment|verify you are human|checking your browser/i.test(document.title) || !!document.querySelector('#challenge-running, #challenge-stage, iframe[src*="challenges.cloudflare.com"]'),
                        editorCount: document.querySelectorAll('#prompt-textarea').length,
                        editors: [...document.querySelectorAll('#prompt-textarea, [contenteditable], textarea, [role="textbox"]')].map(e => ({ tag:e.tagName, id:e.id, role:e.getAttribute('role'), editable:e.getAttribute('contenteditable'), visible:!!e.getClientRects().length, disabled:!!e.disabled, formPlacement:e.closest('form')?.getAttribute('data-composer-placement') })),
                        accountMarkers: [...document.querySelectorAll('[data-testid], button[aria-haspopup], [role="button"][aria-haspopup]')].filter(e => /account|profile|avatar/i.test(e.getAttribute('data-testid') || e.id || '') || /profile|account|профил|аккаунт/i.test(e.getAttribute('aria-label') || '')).map(e => ({tag:e.tagName, id:e.id, testId:e.getAttribute('data-testid'), visible:!!e.getClientRects().length})),
                        conversationLinkContainers: [...document.querySelectorAll('a[href^="/c/"]')].slice(0,2).map(e => { const nodes=[];for(let p=e.parentElement;p && nodes.length<7;p=p.parentElement)nodes.push({tag:p.tagName,id:p.id,role:p.getAttribute('role'),testId:p.getAttribute('data-testid')});return nodes; }),
                        visibleLoginLabels: [...document.querySelectorAll('button,a')].filter(e => e.getClientRects().length && /^(log in|sign in|sign up|войти|зарегистрироваться)$/i.test((e.innerText || '').trim())).map(e => ({tag:e.tagName, label:e.innerText.trim(), testId:e.getAttribute('data-testid')})),
                        selectorHints: [...document.querySelectorAll('[data-testid]')].map(e => e.getAttribute('data-testid')).filter(x => /^(login|signup|sign-in|profile|accounts-profile|composer)[a-z-]*$/i.test(x)).slice(0,20)
                    }))()
                    """);
                samples.Add(new { page.State, chatCount = page.Chats.Length, structure = JsonSerializer.Deserialize<JsonElement>(structure) });
            }
        } catch (Exception ex) { samples.Add(new { error = ex.GetType().Name, ex.Message }); }
        finally {
            Directory.CreateDirectory(Path.Combine(root, "evidence"));
            File.WriteAllText(Path.Combine(root, "evidence", validateSelection ? "setup-validation.json" : "setup-diagnostics.json"), JsonSerializer.Serialize(samples, new JsonSerializerOptions { WriteIndented = true }));
            Close();
        }
    }

    static async Task ValidateAsync(SetupBrowser browser, string root, List<object> results, CancellationToken token)
    {
        // Exercise actual selection without replacing the user's saved selection or sending.
        var temporarySettings = Path.Combine(root, "private", "validation-" + Guid.NewGuid().ToString("N") + ".json");
        using var controller = ControllerFixture.Create(browser, new SettingsStore(temporarySettings));
        using var cancellation = token.Register(controller.Cancel);
        void Record(string name, bool pass) {
            results.Add(new { name, pass, state = controller.State.ToString(), chatCount = controller.Chats.Count, browserHidden = !browser.Visible });
            if (!pass) throw new InvalidOperationException("Live setup validation failed: " + name);
        }
        try {
            await controller.StartAsync();
            Record("saved authentication recognized", controller.State == ConnectionState.ChooseChat && controller.CanSelectChat && !browser.Visible);
            for (var i = 0; i < 10 && controller.Chats.Count == 0; i++) {
                await Task.Delay(500, token);
                await controller.MonitorAsync();
            }
            Record("loaded sidebar reaches setup", controller.Chats.Count > 0);
            var existingId = controller.Chats[0].Id;
            await controller.NewChatAsync();
            Record("new chat preparation without a message", controller.State == ConnectionState.Connected && controller.Settings.NewChatPending && !browser.Visible);
            await controller.SelectAsync(existingId);
            Record("existing conversation selection", controller.State == ConnectionState.Connected && controller.Settings.ConversationId == existingId && !browser.Visible);
        } finally {
            if (File.Exists(temporarySettings)) File.Delete(temporarySettings);
            if (File.Exists(temporarySettings + ".tmp")) File.Delete(temporarySettings + ".tmp");
        }
    }

    internal static async Task ValidateDeletedChatAsync(string root)
    {
        using var singleton = Hoodwin.Tests.ManualProbes.AcquireApplicationMutex(out var exclusive);
        if (!exclusive) throw new IOException("Exit Hoodwin before testing its browser profile.");
        var privateDir = Path.Combine(root, "private");
        var saved = new SettingsStore(Path.Combine(privateDir, "settings.json")).Load();
        if (saved.ConversationId == null) throw new InvalidOperationException("Select an existing conversation first.");
        var work = Path.Combine(privateDir, "deleted-chat-validation", Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(Path.Combine(work, "settings.json"));
        store.Save(new() { ConversationId = saved.ConversationId });
        var browser = new SetupBrowser(Path.Combine(privateDir, "browser-profile"));
        using var guard = new CancellationTokenSource();
        var services = new ServiceCoordinator(new NoSendBrowser(browser, guard), Path.Combine(work, "service.json"));
        using var controller = ControllerFixture.Create(browser, store, services: services, manageLifecycle: true);
        await controller.StartAsync();
        Console.WriteLine($"{controller.State}: {controller.Message} Handshake: {controller.HandshakeStatus}.");
        if (guard.IsCancellationRequested || controller.State != ConnectionState.Unavailable ||
            controller.HandshakeStatus != "Chat not found" || !controller.CanOpenChatPicker || services.Pending != null ||
            !controller.CanConnect || controller.CanDisconnect)
            throw new InvalidOperationException("The selected chat did not reach the expected pre-send recovery state.");
        await controller.OpenChatPickerAsync();
        if (!controller.CanSelectChat) throw new InvalidOperationException("The picker is not ready.");
        await controller.CloseChatPickerAsync();
        Console.WriteLine("Picker opened and cancelled. No Send dispatched.");
    }

    // A synchronous phase callback runs before the transport executes its Send script.
    sealed class NoSendBrowser(SetupBrowser browser, CancellationTokenSource guard) : IServiceBrowser
    {
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint,
            CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, guard.Token);
            return await browser.ExchangeAsync(request, checkpoint, stop.Token, phase => {
                if (phase.Phase == ServicePhase.Sending) guard.Cancel();
                progress?.Invoke(phase);
            }, deadline);
        }
    }
}

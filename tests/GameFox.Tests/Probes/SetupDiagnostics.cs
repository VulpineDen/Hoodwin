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
        var root = GameFox.Tests.ManualProbes.ArtifactsRoot;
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
        using var controller = new SetupController(browser, new SettingsStore(temporarySettings));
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
}

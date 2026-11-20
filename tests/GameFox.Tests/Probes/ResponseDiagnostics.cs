using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;

// Read-only by default. Optional comparison resolution clicks only the observed
// Skip control; it never selects a preference, sends a message or changes a receipt.
internal sealed class ResponseDiagnostics : Form
{
    protected override bool ShowWithoutActivation => true;
    public ResponseDiagnostics()
    {
        Opacity = 0; ShowInTaskbar = false;
        Shown += async (_, _) => await RunAsync();
    }
    async Task RunAsync()
    {
        var root = Path.Combine(GameFox.Tests.ManualProbes.ArtifactsRoot, "private");
        var samples = new List<object>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var control = new WebView2();
        using var browser = new SetupBrowser(Path.Combine(root, "browser-profile"), control);
        try {
            var request = JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(Path.Combine(root, "user-journal.json")))
                ?? throw new IOException("No pending ordinary request.");
            if (request.MessageId == null || GameFoxSettings.ParseConversation(request.ConversationId ?? "") != request.ConversationId)
                throw new IOException("An anchored ordinary request is required.");
            await browser.InitializeAsync(timeout.Token);
            await browser.NavigateAsync("https://chatgpt.com/c/" + request.ConversationId, timeout.Token);
            bool comparisonAttempted = false;
            for (int i = 0; i < 8; i++) {
                await Task.Delay(i == 0 ? 1500 : 3000, timeout.Token);
                var page = await browser.ReadAsync(timeout.Token);
                var script = """
                    (p => {
                      const roles = r => [...document.querySelectorAll(`[data-message-author-role="${r}"], [data-chatgpt-search-unit-key$=":${r}"]`)];
                      const key = e => e.getAttribute('data-chatgpt-search-message-ids') || e.getAttribute('data-message-id');
                      const shape = e => ({tag:e.tagName,role:e.getAttribute('data-message-author-role'),conversationRole:e.getAttribute('data-conversation-role'),turnState:e.getAttribute('data-talvt-turn-state'),unitSuffix:e.getAttribute('data-chatgpt-search-unit-key')?.split(':').slice(1).join(':'),classes:typeof e.className==='string'?e.className.slice(0,160):'',testId:e.getAttribute('data-testid'),hasMessageId:!!key(e),hasTurnKey:e.hasAttribute('data-turn-key')});
                      const chain = e => {const a=[];for(let n=e;n && a.length<14;n=n.parentElement)a.push(shape(n));return a;};
                      const own = roles('user').find(e=>key(e)===p.messageId);
                      const next = own && roles('user').find(e=>e!==own && !own.contains(e) && (own.compareDocumentPosition(e)&Node.DOCUMENT_POSITION_FOLLOWING));
                      const answers = own ? roles('assistant').filter(e=>(own.compareDocumentPosition(e)&Node.DOCUMENT_POSITION_FOLLOWING) && (!next || (e.compareDocumentPosition(next)&Node.DOCUMENT_POSITION_FOLLOWING))) : [];
                      const controls = e => [...e.querySelectorAll('button')].map(b=>({testId:b.getAttribute('data-testid'),label:(b.getAttribute('aria-label')||'').slice(0,80),actionGroup:!!b.closest('.turn-action-controls'),visible:!!b.getClientRects().length}));
                      const following = e => own && (own.compareDocumentPosition(e)&Node.DOCUMENT_POSITION_FOLLOWING) && (!next || (e.compareDocumentPosition(next)&Node.DOCUMENT_POSITION_FOLLOWING));
                      const turn = own?.closest('[data-turn-key]');
                      let nodes = 0;
                      const tree = (e, depth=0) => !e || depth>11 || ++nodes>180 ? null : ({...shape(e),
                        attributes:[...e.attributes].map(a=>a.name).filter(a=>a.startsWith('data-')||a.startsWith('aria-')),
                        textLength:(e.innerText||'').length,children:[...e.children].filter(n=>!['SVG','PATH','IMG','SCRIPT','STYLE'].includes(n.tagName)).map(n=>tree(n,depth+1)).filter(Boolean)});
                      return {matched:!!own,userCount:roles('user').length,assistantCount:roles('assistant').length,userIndex:roles('user').indexOf(own),hasNextUser:!!next,
                        turnStructure:tree(turn),turnControls:turn?controls(turn):[],
                        turnSiblings:turn?[...turn.parentElement.children].slice(-10).map(e=>({shape:shape(e),own:e===turn,textLength:(e.innerText||'').length,roles:[...e.querySelectorAll('[data-conversation-role]')].map(shape),controls:controls(e)})):[],
                        pageRoles:[...document.querySelectorAll('[data-conversation-role]')].slice(-10).map(e=>({shape:shape(e),chain:chain(e)})),
                        dialogShapes:[...document.querySelectorAll('[role="dialog"],[aria-modal="true"],.codex-dialog')].map(e=>({shape:shape(e),label:e.getAttribute('aria-label'),controls:controls(e),headings:[...e.querySelectorAll('h1,h2,h3')].map(n=>(n.innerText||'').slice(0,160)),buttonTexts:[...e.querySelectorAll('button')].map(n=>(n.innerText||'').slice(0,100)),textLength:(e.innerText||'').length})),
                        authorRoles:[...new Set([...document.querySelectorAll('[data-message-author-role]')].map(e=>e.getAttribute('data-message-author-role')))],
                        followingImages:[...document.querySelectorAll('img')].filter(following).slice(0,10).map(e=>({chain:chain(e),width:e.naturalWidth,height:e.naturalHeight,visible:!!e.getClientRects().length,controls:controls(e.closest('[data-turn-key]')||e.closest('article')||e.parentElement.parentElement.parentElement)})),
                        followingMarkers:[...document.querySelectorAll('[data-message-id], [data-chatgpt-search-unit-key], [data-testid]')].filter(following).slice(0,35).map(shape),
                        anchor:own?chain(own):[],stopCount:document.querySelectorAll('[data-testid="stop-button"]').length,
                        answers:answers.map(e=>({chain:chain(e),sameTurn:!own.closest('[data-turn-key]')||e.closest('[data-turn-key]')===own.closest('[data-turn-key]'),
                          textLength:(e.innerText||'').length,markdownCount:e.querySelectorAll('.markdown').length,
                          images:[...e.querySelectorAll('img')].map(m=>({chain:chain(m),complete:m.complete,width:m.naturalWidth,height:m.naturalHeight,visible:!!m.getClientRects().length})),
                          controls:controls(e.closest('[data-turn-key]')||e.closest('article')||e)})),
                        articles:own?[...document.querySelectorAll('article')].filter(e=>(own.compareDocumentPosition(e)&Node.DOCUMENT_POSITION_FOLLOWING)&&(!next||(e.compareDocumentPosition(next)&Node.DOCUMENT_POSITION_FOLLOWING))).slice(0,8).map(e=>({shape:shape(e),roles:e.querySelectorAll('[data-message-author-role]').length,images:e.querySelectorAll('img').length,controls:controls(e)})):[]};
                    })
                    """;
                var json = await control.CoreWebView2.ExecuteScriptAsync(script + "(" + JsonSerializer.Serialize(new { messageId = request.MessageId }) + ")").WaitAsync(timeout.Token);
                samples.Add(new { page.State, chatCount = page.Chats.Length, structure = JsonSerializer.Deserialize<JsonElement>(json) });
                var receiver = BrowserScripts.Service;
                var classification = await control.CoreWebView2.ExecuteScriptAsync(receiver + "(" + JsonSerializer.Serialize(new {
                    action = "inspect", kind = "user", id = request.Id, conversationId = request.ConversationId,
                    messageId = request.MessageId, structureOnly = true
                }) + ")").WaitAsync(timeout.Token);
                var result = JsonSerializer.Deserialize<JsonElement>(classification);
                samples.Add(new { receiverState = result.GetProperty("state").GetString(),
                    imageCount = result.TryGetProperty("images", out var media) ? media.GetArrayLength() : 0 });
                if (!comparisonAttempted && result.GetProperty("state").GetString() == "comparison" && Environment.GetCommandLineArgs().Contains("--resolve-comparison")) {
                    comparisonAttempted = true;
                    var dismiss = await control.CoreWebView2.ExecuteScriptAsync(receiver + "(" + JsonSerializer.Serialize(new {
                        action = "dismiss_comparison", kind = "user", id = request.Id, conversationId = request.ConversationId,
                        messageId = request.MessageId, structureOnly = true
                    }) + ")").WaitAsync(timeout.Token);
                    samples.Add(new { comparisonAction = JsonSerializer.Deserialize<JsonElement>(dismiss) });
                }
                if (i == 2 && Environment.GetCommandLineArgs().Contains("--response-visual")) {
                    browser.Show();
                    await Task.Delay(300, timeout.Token);
                    using var picture = File.Create(Path.Combine(root, "response-view.png"));
                    await control.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, picture).WaitAsync(timeout.Token);
                }
            }
        } catch (Exception ex) { samples.Add(new { error = ex.GetType().Name, ex.Message }); }
        finally {
            File.WriteAllText(Path.Combine(root, "response-diagnostics.json"), JsonSerializer.Serialize(samples, new JsonSerializerOptions { WriteIndented = true }));
            Close();
        }
    }
}

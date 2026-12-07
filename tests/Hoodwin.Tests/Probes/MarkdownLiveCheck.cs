using System.Text.Json;
using W = System.Windows;
using M = System.Windows.Media;

// Explicit opt-in only. One authorized ordinary request in the saved conversation,
// with a separate recoverable receipt. Never part of startup or offline test suites.
internal sealed class MarkdownLiveCheck : Form
{
    protected override bool ShowWithoutActivation => true;
    public MarkdownLiveCheck()
    {
        Opacity = 0; ShowInTaskbar = false;
        Shown += async (_, _) => await RunAsync();
    }
    async Task RunAsync()
    {
        string root = Path.Combine(Hoodwin.Tests.ManualProbes.ArtifactsRoot, "private");
        string receipt = Path.Combine(root, "markdown-live-receipt.json");
        string evidence = Path.Combine(root, "markdown-live-check"); Directory.CreateDirectory(evidence);
        var results = new List<object>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var browser = new SetupBrowser(Path.Combine(root, "browser-profile"));
        ResponseContent? last = null; int updates = 0;
        try {
            var settings = new SettingsStore(Path.Combine(root, "settings.json")).Load();
            if (!settings.HasSelection || settings.ConversationId == null) throw new IOException("No saved conversation is available.");
            var ordinaryJournal = Path.Combine(root, "user-journal.json");
            if (File.Exists(ordinaryJournal) && JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(ordinaryJournal)) != null)
                throw new IOException("Recover the existing ordinary request before the live formatting check.");
            var request = File.Exists(receipt) ? JsonSerializer.Deserialize<ServiceRequest>(File.ReadAllText(receipt)) : null;
            if (request != null && request.ConversationId != settings.ConversationId) throw new IOException("The formatting receipt belongs to another chat; preserve it for recovery.");
            await browser.InitializeAsync(timeout.Token); await browser.NavigateAsync("https://chatgpt.com/c/" + settings.ConversationId, timeout.Token);
            PageSnapshot page = await browser.ReadAsync(timeout.Token);
            for (int i = 0; i < 40 && page.State == "loading"; i++) { await Task.Delay(250, timeout.Token); page = await browser.ReadAsync(timeout.Token); }
            if (page.State != "signedIn") throw new IOException("Saved session needs manual attention: " + page.State);
            if (Environment.GetCommandLineArgs().Contains("--markdown-inspect")) {
                await Task.Delay(3000, timeout.Token);
                var structure = await browser.BrowserControl.CoreWebView2.ExecuteScriptAsync("""
                    (() => {
                      const users=[...document.querySelectorAll('[data-message-author-role="user"], [data-chatgpt-search-unit-key$=":user"]')];
                      const own=users.findLast(e=>(e.innerText||'').startsWith('Hoodwin formatting check (no game actions).'));
                      if(!own) return {found:false};
                      const turn=own.closest('[data-turn-key]');
                      const answer=turn?.querySelector('[data-message-author-role="assistant"], [data-chatgpt-search-unit-key$=":assistant"]');
                      return {found:!!answer, id:own.getAttribute('data-message-id')||own.getAttribute('data-chatgpt-search-message-ids'),
                        text:own.innerText, html:answer?.innerHTML};
                    })()
                    """);
                File.WriteAllText(Path.Combine(evidence, "dom.json"), structure); results.Add(new { inspected = true }); return;
            }
            if (request == null && page.Draft) throw new IOException("The saved conversation has a draft; it was not changed.");
            request ??= new(Guid.NewGuid().ToString("N"), "user", "user",
                "Hoodwin formatting check (no game actions). Please reply in Russian with a short level-2 heading, one sentence using bold and italic, a numbered list with two items and a nested bullet, a Markdown table comparing three fictional weapons with columns Weapon, Damage, Range, and a labeled link to https://example.com. Include one inline code example a * b. Keep it short and use actual Markdown, not a fenced block around the answer.", settings.ConversationId);
            File.WriteAllText(receipt, JsonSerializer.Serialize(request));
            var completed = await browser.SendUserAsync(request, next => File.WriteAllText(receipt, JsonSerializer.Serialize(next)), content => { last = content; updates++; }, timeout.Token);
            if (last == null) throw new IOException("No response content was observed.");
            File.WriteAllText(Path.Combine(evidence, "response.json"), JsonSerializer.Serialize(last));
            File.Copy(receipt, Path.Combine(evidence, "completed-receipt.json"), true);
            var model = MarkdownPresentation.Parse(last.Text, last.Markdown);
            results.Add(new { complete = true, formatted = last.Markdown, updates, tables = model.Blocks.Count(b => b.Kind == "table"),
                bold = model.Blocks.Any(b => b.Spans.Any(s => s.Bold)), italic = model.Blocks.Any(b => b.Spans.Any(s => s.Italic)),
                inertUrl = model.Blocks.Any(b => b.Text.Contains("https://example.com")), receiptMatched = completed.MessageId != null });
            File.Delete(receipt);
            var text = new RichResponseText();
            var window = new W.Window { Content = new System.Windows.Controls.ScrollViewer { Content = text }, Width = 620, Height = 700,
                Left = -2000, ShowActivated = false, ShowInTaskbar = false, Background = new M.SolidColorBrush(M.Color.FromRgb(17, 23, 34)) };
            try {
                window.Show(); text.UpdateText(last.Text, last.Markdown); await MarkdownSelfTest.Ready(text); window.UpdateLayout();
                var bitmap = new M.Imaging.RenderTargetBitmap(620, 700, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
                var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(evidence, "render.png")); encoder.Save(file);
            } finally { text.ReleaseText(); window.Close(); }
        } catch (Exception ex) { results.Add(new { error = ex.Message, receiptPreserved = File.Exists(receipt) }); }
        finally {
            File.WriteAllText(Path.Combine(evidence, "result.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            Close();
        }
    }
}
